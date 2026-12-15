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
/// </summary>
public sealed class RevealNotices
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

    private readonly List<RevealNotice> _queue = new();
    private readonly List<EndReveal> _endReveals = new();

    /// <summary>The face-down cards shown at the end of the game, in event order, each once.</summary>
    public IReadOnlyList<EndReveal> EndReveals => _endReveals;

    /// <summary>The notice to show now, or null.</summary>
    public RevealNotice? Current => _queue.Count > 0 ? _queue[0] : null;

    /// <summary>Notices waiting, the one shown included.</summary>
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
        if (_queue.Count > 0 && _queue[^1] is var tail && tail.Kind == kind && tail.PlayerId == owner && tail.From == from && tail.Reason == reason)
        {
            if (tail.Cards.All(c => c.CardId != card)) _queue[^1] = tail with { Cards = [.. tail.Cards, shown] };
            return true;
        }
        _queue.Add(new RevealNotice(kind, owner, from, reason, [shown]));
        return true;
    }

    /// <summary>The viewer pressed OK, Enter, Space or Esc: the notice goes, the next one comes up.</summary>
    public void Acknowledge()
    {
        if (_queue.Count == 0) return;
        _queue.RemoveAt(0);
        Version++;
    }
}
