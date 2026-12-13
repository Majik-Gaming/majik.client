using Majik.Client.Presentation.Prompts;
using Majik.Client.Session;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

public enum CardMotionKind { Attack, ToGraveyard, Exile, Shuffle, Turn, Attention, Result }
public enum CardCueOnset { FirstStroke, FirstDrop, FirstFold, FirstEdgeSeparates, BoardUpdate, AccentAppears }
public enum CueOrigin { Event, LocalTransition }

public readonly record struct CueIdentity(CueOrigin Origin, long Number);
public sealed record CardMotionMember(long Sequence, Guid? Card, Guid? Player, string From);
public sealed record CardMotionCue(CueIdentity Identity, CardMotionKind Kind, CardCueOnset Onset,
    IReadOnlyList<CardMotionMember> Members, CardCueSound? Sound = null);

/// <summary>One instance per match view. Consume projected events even when they have no cue.</summary>
public sealed class CardMotionCues
{
    private long _lastSequence;
    private long _localTransition;
    private bool _inInteraction, _continuing, _resultShown;

    public void AdvanceTo(long sequence)
    {
        _lastSequence = Math.Max(_lastSequence, sequence);
        _inInteraction = _continuing = false;
    }

    // A submitted choice can clear the prompt before its next step arrives. Keep that
    // interaction through the gap, unless it ends here: a pass hands control away, and a
    // prompt that was never shown opened nothing.
    public void Answered(bool rearm)
    {
        _continuing = !rearm;
        if (rearm) _inInteraction = false;
    }

    public IReadOnlyList<CardMotionCue> Consume(IReadOnlyList<EventDto> events) => Consume(events, out _);

    // Legacy feedback (damage numbers and trigger pulses) shares this live sequence boundary.
    public IReadOnlyList<CardMotionCue> Consume(IReadOnlyList<EventDto> events, out IReadOnlyList<EventDto> fresh)
        => Consume(events, Guid.Empty, null, null, out fresh);

    public IReadOnlyList<CardMotionCue> Consume(IReadOnlyList<EventDto> events, Guid viewer,
        PromptModel? prompt, GameOutcome? outcome, out IReadOnlyList<EventDto> fresh)
    {
        var groups = new List<CardMotionCue>();
        var departures = new Dictionary<CardMotionKind, List<CardMotionMember>>();
        List<CardMotionMember>? shuffles = null;
        fresh = events.Where(e => e.Seq > _lastSequence).DistinctBy(e => e.Seq).OrderBy(e => e.Seq).ToArray();
        var lastMove = new Dictionary<Guid, long>();
        foreach (var e in fresh)
            if (e.Type == "CardMovedEvent" && !GameLog.Bool(e.Payload, "hidden")
                && GameLog.Id(e.Payload, "cardId") is Guid card)
                lastMove[card] = e.Seq;

        foreach (var e in fresh)
        {
            _lastSequence = e.Seq;
            var identity = new CueIdentity(CueOrigin.Event, e.Seq);
            var p = e.Payload;
            switch (e.Type)
            {
                case "PriorityReceivedEvent" when GameLog.Id(p, "playerId") is Guid holder && holder != viewer:
                case "AllPlayersPassedEvent":
                    _inInteraction = _continuing = false;
                    break;
                case "TurnStartedEvent" when GameLog.Id(p, "playerId") == viewer && !GameLog.Bool(p, "hidden"):
                    groups.Add(new(identity, CardMotionKind.Turn, CardCueOnset.AccentAppears, [], CardCueSound.Turn));
                    break;
                case "AttackersDeclaredEvent":
                    var player = GameLog.Id(p, "attackingPlayerId");
                    var members = GameLog.Items(p, "attackers")
                        .Select(a => GameLog.Id(a, "attackerId"))
                        .OfType<Guid>()
                        .Distinct()
                        .Select(id => new CardMotionMember(e.Seq, id, player, "Battlefield"))
                        .ToArray();
                    if (members.Length > 0)
                        groups.Add(new(identity, CardMotionKind.Attack, CardCueOnset.FirstStroke, members));
                    break;
                case "CardMovedEvent" when GameLog.Str(p, "from") is { } from:
                    var to = GameLog.Str(p, "to");
                    if (from == to || !(to == "Exile" || (from == "Battlefield" && to == "Graveyard"))
                        || GameLog.IsTokenDeparture(p)) break;
                    var card = GameLog.Bool(p, "hidden") ? null : GameLog.Id(p, "cardId");
                    if (card is Guid id && lastMove[id] != e.Seq) break;
                    var owner = GameLog.Id(p, "ownerId");
                    if (card == null && owner == null) break;
                    var exile = to == "Exile";
                    var kind = exile ? CardMotionKind.Exile : CardMotionKind.ToGraveyard;
                    if (!departures.TryGetValue(kind, out var leaving))
                    {
                        departures.Add(kind, leaving = []);
                        groups.Add(new(identity, kind, exile ? CardCueOnset.FirstFold : CardCueOnset.FirstDrop, leaving));
                    }
                    leaving.Add(new(e.Seq, card, owner, from));
                    break;
                case "LibraryShuffledEvent" when !GameLog.Bool(p, "hidden") && GameLog.Id(p, "playerId") is Guid shuffler:
                    if (shuffles == null)
                    {
                        shuffles = [];
                        groups.Add(new(identity, CardMotionKind.Shuffle, CardCueOnset.FirstEdgeSeparates,
                            shuffles, CardCueSound.Riffle));
                    }
                    shuffles.Add(new(e.Seq, null, shuffler, "Library"));
                    break;
            }
        }

        if (outcome != null)
        {
            // Board motion can still explain the last blow. The terminal group replaces
            // other UI groups and takes the entire audio batch.
            groups.RemoveAll(cue => cue.Kind == CardMotionKind.Turn);
            if (!_resultShown && outcome is GameOutcome.Won or GameOutcome.Lost or GameOutcome.Draw)
                groups.Add(LocalCue(CardMotionKind.Result, CardCueSound.Result));
            _resultShown = true;
        }
        else if (prompt == null || prompt.PlayerId != viewer)
        {
            if (!_continuing) _inInteraction = false;
        }
        else
        {
            _continuing = false;
            if (!_inInteraction && NeedsAttention(prompt))
            {
                _inInteraction = true;
                groups.Add(LocalCue(CardMotionKind.Attention, CardCueSound.Attention));
            }
        }
        return groups;
    }

    private CardMotionCue LocalCue(CardMotionKind kind, CardCueSound sound) =>
        new(new(CueOrigin.LocalTransition, ++_localTransition), kind, CardCueOnset.AccentAppears, [], sound);

    private static bool NeedsAttention(PromptModel prompt) => prompt switch
    {
        PriorityPrompt p => p.PlayableLandIds.Count > 0 || p.CastableCardIds.Count > 0
            || p.Abilities.Any(ability => ability.Kind != "Mana"),
        UnknownPrompt or { IsEmptyRequired: true } => false,
        _ => true,
    };
}
