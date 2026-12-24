using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>A reveal (CR 701.20, shown to every player) or a look (shown to its viewers only).</summary>
public enum RevealKind { Reveal, Look }

/// <summary>One card a notice shows.</summary>
public sealed record RevealedCard(Guid CardId, string Name);

/// <summary>A face-down card the engine turned up for everyone when the game ended (CR 708.9,
/// <c>CardRevealedEvent</c> with reason "GameEnd", engine Majik-Gaming/majik#6020): its owner, the id the viewer
/// knew it by and the card's name.</summary>
public sealed record EndReveal(Guid PlayerId, Guid CardId, string Name);

/// <summary>What the viewer is shown: cards revealed or looked at, from one player's <paramref name="From"/> zone.</summary>
public sealed record RevealNotice(RevealKind Kind, Guid PlayerId, string From, string Reason, IReadOnlyList<RevealedCard> Cards);

/// <summary>
/// #164: every reveal or look the engine shows the viewer (<c>CardRevealedEvent</c>) is a notice that stays
/// until the viewer acknowledges it; it never closes on a timer. Notices queue in event order and show one at
/// a time. The engine does not wait on one (no prompt is involved), so nothing here holds up the game or the
/// other player. Cards of one reveal (a revealed hand is one event per card) join the notice for the same
/// player, zone, reason and kind while it is still the newest in the queue.
/// Events the viewer may not see (<c>hidden</c>, no card id) make no notice.
/// <para>The reveals at the end of the game (reason <see cref="GameEndReason"/>: every face-down permanent or
/// spell is shown, CR 708.9) are no notice: the game is over, no prompt waits and nothing is left to
/// acknowledge, and a modal in front of the result would only hide it. They are kept in <see cref="EndReveals"/>
/// for the game-over screen to list.</para>
/// <para>A look is often followed by a question that shows the same cards (surveil, scry, choosing from a hand
/// looked at): then only the question is shown. A look is therefore held, not shown, until the viewer's next
/// prompt decides it (<see cref="Ask"/>) or, with none, <see cref="QuestionGrace"/> has passed
/// (<see cref="Release"/>). The match is by card id alone. A public reveal is never held or dropped.</para>
/// </summary>
public sealed class RevealNotices(TimeProvider? time = null)
{
    /// <summary><c>CardRevealedPayload.Reason</c> of a reveal made because the game ended.</summary>
    public const string GameEndReason = "GameEnd";

    // Only a public CR 708.9 reveal has this shape. A private look with a coincidentally matching
    // reason is not an end reveal, even when it has a name.
    internal static bool InvalidEndReveal(EventDto e) => e.Type == "CardRevealedEvent"
        && GameLog.Str(e.Payload, "reason") == GameEndReason
        && (GameLog.Bool(e.Payload, "hidden") || GameLog.Prop(e.Payload, "viewerIds") != null
            || GameLog.Str(e.Payload, "from") is not ("Battlefield" or "Stack")
            || GameLog.Id(e.Payload, "revealedCardId") == null || GameLog.Id(e.Payload, "cardId") == null);

    /// <summary>How long a look waits for the question that may follow it. The engine asks it at once, so this
    /// only has to cover the delivery; a notice with no question is delayed by no more than this.</summary>
    public static readonly TimeSpan QuestionGrace = TimeSpan.FromMilliseconds(250);

    // Unjudged: a look no prompt has decided yet. Held: unjudged and not shown yet.
    private sealed record Entry(RevealNotice Notice, bool Unjudged, bool Held, long Since);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly List<Entry> _queue = new();
    private readonly List<EndReveal> _endReveals = new();

    /// <summary>The face-down cards shown at the end of the game, in event order, each once.</summary>
    public IReadOnlyList<EndReveal> EndReveals => _endReveals;

    /// <summary>The notice to show now, or null. Notices keep their order, so one behind a held look waits.</summary>
    public RevealNotice? Current => _queue.Count > 0 && !_queue[0].Held ? _queue[0].Notice : null;

    /// <summary>Notices waiting, the one shown and a held one included.</summary>
    public int Count => _queue.Count;

    /// <summary>Changes whenever what <see cref="Current"/> shows may have (a card joined it, the next came up).</summary>
    public int Version { get; private set; }

    /// <summary>Take an event in; true when it made or grew a notice.</summary>
    public bool Add(EventDto e, Guid? viewerId = null)
    {
        if (e.Type != "CardRevealedEvent" || InvalidEndReveal(e)) return false;
        var p = e.Payload;
        if (GameLog.Bool(p, "hidden") || GameLog.Id(p, "cardId") is not { } card) return false;
        var owner = GameLog.Id(p, "playerId") ?? Guid.Empty;
        var from = GameLog.Str(p, "from") ?? "";
        var reason = GameLog.Str(p, "reason") ?? "";
        var name = GameLog.Str(p, "cardName") is { Length: > 0 } n ? n : "a card";
        if (reason == GameEndReason)
        {
            if (_endReveals.All(r => r.CardId != card)) _endReveals.Add(new EndReveal(owner, card, name));
            return false;
        }
        var viewers = GameLog.Prop(p, "viewerIds") is { ValueKind: System.Text.Json.JsonValueKind.Array } ids ? ids : (System.Text.Json.JsonElement?)null;
        // A look is its viewers' alone: one the viewer is not among is never shown, even if sent unmasked.
        if (viewers is { } list && viewerId is { } me && !list.EnumerateArray().Any(v => Guid.TryParse(v.GetString(), out var g) && g == me)) return false;
        var kind = viewers != null ? RevealKind.Look : RevealKind.Reveal;
        var shown = new RevealedCard(card, name);
        Version++;
        var look = kind == RevealKind.Look;
        // A look already decided stays as it is: a later one is its own notice, for its own question.
        if (_queue.Count > 0 && _queue[^1] is var tail && tail.Unjudged == look
            && tail.Notice is var last && last.Kind == kind && last.PlayerId == owner && last.From == from && last.Reason == reason)
        {
            if (last.Cards.All(c => c.CardId != card)) _queue[^1] = tail with { Notice = last with { Cards = [.. last.Cards, shown] } };
            return true;
        }
        _queue.Add(new Entry(new RevealNotice(kind, owner, from, reason, [shown]), look, look, _time.GetTimestamp()));
        return true;
    }

    /// <summary>The viewer is asked <paramref name="question"/> (null: nothing more will be asked): every
    /// undecided look is decided. One whose every card the question shows is dropped, and returned; the
    /// rest are shown and no later prompt takes them down.</summary>
    public RevealNotice? Ask(PromptModel? question)
    {
        if (_queue.All(e => !e.Unjudged)) return null;
        var shown = CardsShownBy(question);
        var before = Current;
        RevealNotice? folded = null;
        for (var i = _queue.Count - 1; i >= 0; i--)
        {
            if (!_queue[i].Unjudged) continue;
            if (_queue[i].Notice.Cards.All(c => shown.Contains(c.CardId)))
            {
                folded ??= _queue[i].Notice;
                _queue.RemoveAt(i);
            }
            else _queue[i] = _queue[i] with { Unjudged = false, Held = false };
        }
        Redrawn(before);
        return folded;
    }

    /// <summary>Show the looks that have waited <see cref="QuestionGrace"/> with no question; true when one
    /// came up. A question arriving later still takes one down (<see cref="Ask"/>).</summary>
    public bool Release()
    {
        var released = false;
        var before = Current;
        for (var i = 0; i < _queue.Count; i++)
        {
            if (!_queue[i].Held || _time.GetElapsedTime(_queue[i].Since) < QuestionGrace) continue;
            _queue[i] = _queue[i] with { Held = false };
            released = true;
        }
        Redrawn(before);
        return released;
    }

    // Only a different notice on screen is redrawn: one already up stays as it is (no close and reopen).
    private void Redrawn(RevealNotice? before)
    {
        if (!ReferenceEquals(before, Current)) Version++;
    }

    // The cards each question puts on screen, face up (ModalControllers).
    private static HashSet<Guid> CardsShownBy(PromptModel? question) => question switch
    {
        ScryPrompt p => Ids(p.Cards),
        SurveilPrompt p => Ids(p.Cards),
        RevealPrompt p => Ids(p.Revealed),
        LibraryPickPrompt p => Ids(p.Library.Count > 0 ? p.Library : p.Candidates),
        ChoicePrompt p => Ids(p.Cards.Where(c => p.Options.Any(o => o.Id == c.InstanceId))),
        _ => [],
    };

    private static HashSet<Guid> Ids(IEnumerable<CardSnapshotDto> cards) => cards.Select(c => c.InstanceId).ToHashSet();

    /// <summary>The viewer pressed OK, Enter, Space or Esc: the notice goes, the next one comes up.</summary>
    public void Acknowledge()
    {
        if (Current == null) return;
        _queue.RemoveAt(0);
        Version++;
    }
}
