using System.Text.Json;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>One line of the game log.</summary>
/// <param name="Seq">The event's <see cref="EventDto.Seq"/> (for a prompt defect: the seq of the last event seen).</param>
/// <param name="EventType">Engine event type name (e.g. <c>SpellCastEvent</c>), or <see cref="GameLog.PromptDefect"/>.</param>
/// <param name="Text">Human-readable line.</param>
/// <param name="IsMinor">A line a UI may hide by default: bookkeeping (steps, phases, priority,
/// costs, layer effects), events whose payload carries nothing to say, and lines another line
/// already says (a tap folded into its mana ability or attack, targets folded into the cast).</param>
/// <param name="Link">A triggered ability's id (<see cref="StackItemView.AbilityId"/>): the line
/// stands for that stack entry.</param>
public sealed record LogEntry(long Seq, string EventType, string Text, bool IsMinor, Guid? Link = null);

/// <summary>
/// Events become log lines, formatted only from the event payloads plus names seen in earlier
/// snapshots and events. Chosen card names come from the public battlefield snapshot. The viewer is "You" (second
/// person: "You pay 2 life", "Goblin Guide attacks you"); the other player goes by their name.
/// A name the payload withholds (CR 706 masking) or we never saw reads "a card" / "a permanent",
/// never an id or an empty string.
/// <para>Stateful only to fold lines: a <c>PermanentTappedEvent</c> that turns out to be part of
/// a mana ability, an attack or an activated ability's cost becomes minor, and a
/// <c>TargetsChosenEvent</c> for a spell is appended to its cast line ("... targeting X"); a
/// sacrifice's move to the graveyard, an ability's "resolves" after its own effect lines, and a
/// land's sacrifice-and-life cost folded into its activation ("Bot cracks Arid Mesa for Steam Vents
/// (pays 1 life)") become minor.</para>
/// </summary>
internal sealed class GameLog(Guid viewerId, Func<Guid, string?> nameOf, Func<Guid, CommanderLoss?>? commanderLoss = null)
{
    /// <summary><see cref="LogEntry.EventType"/> of a line reporting an unknown or empty-required prompt.</summary>
    public const string PromptDefect = "PromptDefect";

    /// <summary><see cref="LogEntry.EventType"/> of a line the client adds about the game (no engine event).</summary>
    public const string ClientNote = "ClientNote";

    private static readonly HashSet<string> Minor = new(StringComparer.Ordinal)
    {
        "StepStartedEvent", "PhaseStateChangedEvent", "GameStateChangedEvent", "TurnEndedEvent",
        "ContinuousEffectAddedEvent", "ContinuousEffectRemovedEvent",
        "StackObjectAddedEvent", "GameStartedEvent", "ExtraPhaseAddedEvent",
        // Priority bookkeeping (CR 117): every step produces several of these.
        "PriorityReceivedEvent", "PriorityPassedEvent", "AllPlayersPassedEvent", "OpeningHandCheckEvent",
        // Said better by other lines: per-creature attack / block lines, the cast line.
        "AttackersDeclaredEvent", "BlockersDeclaredEvent", "CostsPaidEvent", "TargetsChosenEvent",
        "CombatStartedEvent", "CombatEndedEvent",
    };

    private readonly List<LogEntry> _entries = new();
    private readonly Dictionary<Guid, int> _unnamedTurnUps = new();

    // A turn-up event carries ids only. If the snapshot lagged that event, fill in the same line
    // when the public face arrives, so live play and replay agree.
    public void NameTurnUp(CardSnapshotDto card)
    {
        if (!card.IsFaceDown && _unnamedTurnUps.Remove(card.InstanceId, out var index))
            _entries[index] = _entries[index] with { Text = $"{card.Name} is turned face up" };
    }
    // Tap lines not yet explained, by permanent id; cast lines by stack id (for targets).
    private readonly Dictionary<Guid, int> _openTaps = new();
    private readonly Dictionary<Guid, int> _casts = new();

    public IReadOnlyList<LogEntry> Entries => _entries;

    /// <summary>Remember names an event reveals: a spell's card and stack id (a spell on the
    /// stack is in no zone of the snapshot) and stack objects' descriptions.</summary>
    public static void Learn(EventDto e, IDictionary<Guid, string> names)
    {
        var p = e.Payload;
        if (Id(p, "cardId") is Guid id && Str(p, "cardName") is { Length: > 0 } name) names[id] = name;
        if (Id(p, "stackId") is Guid stack && (Str(p, "cardName") ?? Str(p, "description")) is { Length: > 0 } what)
            names[stack] = what;
    }

    // CR 704.6c: a loss to commander damage says so (the event gives no reason; the snapshot's
    // totals do). Never for a concession. The snapshot with the last hit can arrive after the
    // event (it is published as the game ends), so a loss with no reason yet is asked about again.
    private readonly List<(int Index, Guid Player)> _lossesToExplain = new();

    /// <summary>Give a loss line its reason once the view shows it. True when a line changed.</summary>
    public bool ExplainLosses()
    {
        var changed = false;
        for (var i = _lossesToExplain.Count - 1; i >= 0; i--)
        {
            var (index, player) = _lossesToExplain[i];
            if (commanderLoss?.Invoke(player) is not { } by) continue;
            _entries[index] = _entries[index] with { Text = $"{_entries[index].Text}: {by.Damage} commander damage from {by.CommanderName}" };
            _lossesToExplain.RemoveAt(i);
            changed = true;
        }
        return changed;
    }

    // The engine exposes a permanent's chosen name in snapshots (CR 201.3), with no event of its own.
    private readonly Dictionary<Guid, string> _chosenNames = new();

    public void NoteChosenNames(GameStateDto state, long seq)
    {
        var seen = new HashSet<Guid>();
        foreach (var card in state.Players.SelectMany(player => player.Battlefield.Cards))
        {
            seen.Add(card.InstanceId);
            if (card.InstanceId == Guid.Empty || card.IsFaceDown || card.ChosenCardName is not { } chosen) continue;
            if (_chosenNames.GetValueOrDefault(card.InstanceId) == chosen) continue;
            _chosenNames[card.InstanceId] = chosen;
            AddNote(seq, $"{card.Name} — Chosen name: {chosen}");
        }
        foreach (var gone in _chosenNames.Keys.Where(id => !seen.Contains(id)).ToArray())
            _chosenNames.Remove(gone);
    }

    public void AddDefect(long seq, string text) => Push(new LogEntry(seq, PromptDefect, text, IsMinor: false), default);

    public void AddNote(long seq, string text) => Push(new LogEntry(seq, ClientNote, text, IsMinor: false), default);

    // CR 701.20 / 701.25a: a look (viewerIds set) is not a reveal; its subject is the player looking, not
    // the card's owner.
    private string Revealed(JsonElement p)
    {
        var card = Bool(p, "hidden") || Id(p, "cardId") is null ? "a card" : Card(p, "cardId", "cardName");
        var viewers = Strings(p, "viewerIds").Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().ToList();
        if (viewers.Count == 0) return $"{Subject(p, "playerId")} {Verb(p, "playerId", "reveal")} {card}";
        return viewers.Any(v => IsYou(v)) ? $"You look at {card}" : $"{PlayerName(viewers[0])} looks at {card}";
    }

    public void Add(EventDto e, string? phasingLine = null)
    {
        var p = e.Payload;
        // Damage of every kind (combat, spell, ability) shares one payload shape (CR 120).
        var type = e.Type.EndsWith("DamageDealtEvent", StringComparison.Ordinal) ? "DamageDealtEvent" : e.Type;
        if (type is "TurnStartedEvent" or "StepStartedEvent") _openTaps.Clear();

        var text = type switch
        {
            "TurnStartedEvent" => $"Turn {Int(p, "turn")} · {Possessive(Id(p, "playerId"))} turn",
            "TurnEndedEvent" => $"{Possessive(Id(p, "playerId"))} turn ends",
            "StepStartedEvent" => Humanize(Str(p, "step") ?? "step"),
            "PhaseStateChangedEvent" => Humanize(Str(p, "to") ?? "phase"),
            "GameStateChangedEvent" => $"Game: {Str(p, "to")}",
            "CardDrawnEvent" => Bool(p, "hidden")
                ? $"{Subject(p, "playerId")} {Verb(p, "playerId", "draw")} a card"
                : $"{Subject(p, "playerId")} {Verb(p, "playerId", "draw")} {Card(p, "cardId", "cardName")}",
            "CardMovedEvent" => Moved(p),
            PhasingEvents.Out or PhasingEvents.In => phasingLine ?? "A permanent " + (type == PhasingEvents.Out ? "phases out" : "phases in"),
            // CR 116.2b, 708.7-8: the special action's result, public once done (both ids, never the price).
            // The payload names no player and no card; the name is the one the snapshot now gives this id.
            "PermanentTurnedFaceUp" => $"{Card(p, "cardId", null, "A permanent")} is turned face up",
            // CR 701.20: a card another player only looked at comes masked (hidden: true): never named.
            "CardRevealedEvent" => Revealed(p),
            "LifeChangedEvent" => $"{Possessive(Id(p, "playerId"))} life: {Int(p, "previous")} → {Int(p, "current")}",
            "PlayerLostEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "lose")} the game",
            "SpellCastEvent" => $"{Subject(p, "controllerId")} {Verb(p, "controllerId", "cast")} {Str(p, "cardName") ?? Str(p, "description") ?? "a spell"}",
            "StackObjectAddedEvent" => $"{Str(p, "description") ?? "An ability"} goes on the stack",
            "StackObjectResolvedEvent" => Resolved(p),
            "AbilityActivatedEvent" => $"{Subject(p, "controllerId")} {Verb(p, "controllerId", "activate")} {(Str(p, "sourceName") is { Length: > 0 } s ? s : "an ability")}",
            // The source can be a player id (the engine names the controller for some spells).
            "DamageDealtEvent" => $"{(IsYou(Id(p, "sourceInstanceId")) ? "You deal" : Card(p, "sourceInstanceId", "sourceName", "A source") + " deals")} {Int(p, "amount")} damage to {Target(p, "targetInstanceId", Bool(p, "targetIsPlayer"))}",
            "CounterAddedEvent" => $"{Card(p, "targetInstanceId", null, "A permanent")} gets {Int(p, "amount")} {Str(p, "counterType")} counter{(Int(p, "amount") == 1 ? "" : "s")}",
            "ContinuousEffectAddedEvent" => $"{Str(p, "sourceName")}: {Str(p, "description")}",
            "ContinuousEffectRemovedEvent" => $"{Str(p, "sourceName")}: {Str(p, "description")} ends",
            "PermanentTappedEvent" => Tapped(p),
            "ManaAbilityActivatedEvent" => ManaAbility(p),
            "TriggeredAbilityTriggeredEvent" => Bool(p, "hidden")
                ? "An ability of a hidden card triggers"
                : $"{Card(p, "sourceId", "sourceName", "A permanent")} triggers",
            "AttackersDeclaredEvent" => $"{Subject(p, "attackingPlayerId")} {Verb(p, "attackingPlayerId", "declare")} attackers",
            "BlockersDeclaredEvent" => $"{Subject(p, "defendingPlayerId")} {Verb(p, "defendingPlayerId", "declare")} blockers",
            "CreatureAttacksEvent" => $"{Card(p, "attackerId", "attackerName", "A creature")} attacks {Defender(p)}",
            "CreatureBlocksEvent" => $"{Card(p, "blockerId", "blockerName", "A creature")} blocks {Card(p, "attackerId", "attackerName", "a creature")}",
            "DiscardedEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "discard")} {Card(p, "cardId", "cardName")}",
            "PermanentSacrificedEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "sacrifice")} {Card(p, "cardId", "cardName", "a permanent")}",
            "SpellCounteredEvent" => Countered(p),
            "LoopSafetyNetTrippedEvent" => "The game was stopped as a draw: it stopped making progress (an engine fault)",
            "TriggeredAbilityCounteredEvent" => $"{Card(p, "sourceId", "sourceName", "A permanent")}'s triggered ability is removed from the stack",
            "LifePaidEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "pay")} {Int(p, "amount")} life",
            "CostsPaidEvent" => $"Costs paid: {string.Join(", ", Strings(p, "costs"))}",
            "TargetsChosenEvent" => $"Targets: {Targets(p)}",
            "PriorityReceivedEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "receive")} priority",
            "PriorityPassedEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "pass", "passes")} priority",
            "CombatStartedEvent" => "Combat begins",
            "CombatEndedEvent" => "Combat ends",
            "LibraryShuffledEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "shuffle")} {(IsYou(Id(p, "playerId")) ? "your" : "their")} library",
            "SurveilEvent" => Surveil(p),
            "CardCycledEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "cycle")} {Card(p, "cardId", "cardName")}",
            "ExtraTurnAddedEvent" => $"{Subject(p, "playerId")} {Verb(p, "playerId", "take")} an extra turn",
            _ => Humanize(e.Type.EndsWith("Event", StringComparison.Ordinal) ? e.Type[..^"Event".Length] : e.Type),
        };
        // Hidden by default: bookkeeping; an event whose payload is empty (it would say nothing
        // useful); a spell moving from hand or the command zone to the stack (the cast line says it).
        var minor = Minor.Contains(type)
            || IsEmpty(p)
            || (type == "CardMovedEvent" && StartsCast(p));
        var index = _entries.Count;
        if (type == "PermanentTurnedFaceUp" && Id(p, "cardId") is Guid up && string.IsNullOrEmpty(nameOf(up)))
            _unnamedTurnUps[up] = index;
        if (type == "ManaAbilityActivatedEvent" && !AddedNoMana(p) && MergeMana(p, e))
        {
            Fold(type, p, _entries.Count - 1);
            return;
        }
        // A cancelled cast (CR 601.2 / 734): the card went to the stack, and comes back with no
        // SpellCast in between. Nothing happened; the lines of that attempt become minor.
        if (type == "CardMovedEvent" && Str(p, "from") == "Stack" && Str(p, "to") is "Hand" or "Command"
            && TakeOpenCast(p, out var started))
        {
            for (var i = started; i < _entries.Count; i++)
                if (_entries[i].EventType is "ManaAbilityActivatedEvent" or "PermanentTappedEvent" or "CardMovedEvent")
                    _entries[i] = _entries[i] with { IsMinor = true };
            Push(new LogEntry(e.Seq, e.Type, $"{text} (a cancelled cast)", IsMinor: true), p);
            _mana = null;
            return;
        }
        if (type == "CardMovedEvent" && StartsCast(p) && Id(p, "cardId") is Guid casting)
            _castStarts[casting] = index;
        if (type == "SpellCastEvent" && Id(p, "cardId") is Guid cast) _castStarts.Remove(cast);
        // A permanent spell resolving then entering: one line, "Goblin Guide enters the battlefield".
        if (type == "CardMovedEvent" && Str(p, "from") == "Stack" && Str(p, "to") == "Battlefield"
            && _resolved is { } rs && Str(p, "cardName") is { Length: > 0 } entering && rs.Name == entering
            && Enumerable.Range(rs.Index + 1, _entries.Count - rs.Index - 1).All(i => _entries[i].IsMinor))
        {
            _entries[rs.Index] = _entries[rs.Index] with { Text = text };
            Push(new LogEntry(e.Seq, e.Type, text, IsMinor: true), p);
            _resolved = null;
            return;
        }
        // The engine may move the card before reporting the resolution: the enters line already says it.
        if (type == "StackObjectResolvedEvent" && Str(p, "kind") == "Spell" && _fromStack is { } fs
            && Str(p, "description") == fs.Name
            && Enumerable.Range(fs.Index + 1, _entries.Count - fs.Index - 1).All(i => _entries[i].IsMinor))
        {
            Push(new LogEntry(e.Seq, e.Type, text, IsMinor: true), p);
            _fromStack = null;
            return;
        }
        if (!minor) _fromStack = type == "CardMovedEvent" && Str(p, "from") == "Stack" && Str(p, "to") == "Battlefield"
            && Str(p, "cardName") is { Length: > 0 } moved ? (index, moved) : null;
        // A spell cast right after its payment: the mana goes on the cast line,
        // "Bot casts Goblin Guide for {R}" (CR 601.2g-h: mana is paid while casting); no
        // parentheses, which would hug the pip chip.
        if (type == "SpellCastEvent" && _mana is { } paid && paid.Player == Id(p, "controllerId")
            && Enumerable.Range(paid.Index + 1, _entries.Count - paid.Index - 1)
                .All(i => _entries[i].IsMinor && !_entries[i].EventType.StartsWith("Priority", StringComparison.Ordinal)))
        {
            _entries[paid.Index] = _entries[paid.Index] with { IsMinor = true };
            text = $"{text} for {string.Concat(paid.Mana)}";
        }
        // Fold the move into the sacrifice line in either event order, keeping the token's destination.
        if (type == "PermanentSacrificedEvent" && LastLine() is int move && _entries[move].EventType == "CardMovedEvent"
            && Id(_payloads[move], "cardId") is Guid gone && gone == Id(p, "cardId"))
        {
            var tokenDeparture = IsTokenDeparture(_payloads[move]);
            if (tokenDeparture) text += TokenSacrificeSuffix(_payloads[move]);
            if (tokenDeparture || IsToGraveyard(_payloads[move])) FoldAway(move);
        }
        if (type == "CardMovedEvent" && (IsToGraveyard(p) || IsTokenDeparture(p)) && LastLine() is int sac
            && _entries[sac].EventType == "PermanentSacrificedEvent" && Id(_payloads[sac], "cardId") is Guid sacked && sacked == Id(p, "cardId"))
        {
            if (IsTokenDeparture(p)) _entries[sac] = _entries[sac] with { Text = _entries[sac].Text + TokenSacrificeSuffix(p) };
            minor = true;
        }
        if (type == "AbilityActivatedEvent" && Crack(p, index) is { } crack) text = crack;
        if (type == "CostsPaidEvent" && _crack is { } c && Id(p, "stackId") is Guid paidFor
            && Enumerable.Range(c.Index + 1, _entries.Count - c.Index - 1).All(i => _entries[i].IsMinor))
            _crackStacks[paidFor] = c;
        if (type == "StackObjectResolvedEvent" && Str(p, "kind") != "Spell")
        {
            if (Id(p, "stackId") is Guid resolving && _crackStacks.Remove(resolving, out var cracked)) Fetched(cracked);
            // Its effects' lines (since the last pass) already say what happened.
            if (ResolutionLines().Any(i => !_entries[i].IsMinor || _folded.Contains(i))) minor = true;
        }
        if (type != "CostsPaidEvent" && type != "AbilityActivatedEvent" && !minor) _crack = null;
        _resolved = !minor ? (type == "StackObjectResolvedEvent" && Str(p, "kind") == "Spell" && Str(p, "description") is { Length: > 0 } d
            ? (index, d) : null) : _resolved;
        if (!minor && type != "PermanentTappedEvent") _mana = null;
        Push(new LogEntry(e.Seq, e.Type, text, minor,
            type == "TriggeredAbilityTriggeredEvent" ? Id(p, "abilityId") : null), p);
        if (type == "ManaAbilityActivatedEvent" && !AddedNoMana(p)) _mana = new ManaLine(index, Id(p, "playerId"), [ManaSource(p)], [ManaOf(p)], ManaVerb(p));
        Fold(type, p, index);
    }

    // Consecutive mana abilities of one player (one payment) read as one line:
    // "You tap Steam Vents and Mountain for {U}{R}". Only bookkeeping lines may sit between.
    private sealed record ManaLine(int Index, Guid? Player, List<string> Sources, List<string> Mana, string Verb);

    private ManaLine? _mana;

    private bool MergeMana(JsonElement p, EventDto e)
    {
        if (_mana is not { } line || line.Player != Id(p, "playerId")) return false;
        var tapOfThis = Id(p, "sourceId") is Guid s && _openTaps.TryGetValue(s, out var t) ? t : -1;
        for (var i = line.Index + 1; i < _entries.Count; i++)
            if (!_entries[i].IsMinor && i != tapOfThis) return false;
        line.Sources.Add(ManaSource(p));
        line.Mana.Add(ManaOf(p));
        var verb = line.Verb == ManaVerb(p) ? line.Verb : "use";
        _mana = line with { Verb = verb };
        var who = Subject(p, "playerId");
        var v = IsYou(Id(p, "playerId")) ? verb : verb + "s";
        _entries[line.Index] = _entries[line.Index] with
        {
            Text = $"{who} {v} {JoinAnd(line.Sources)} for {string.Concat(line.Mana)}",
        };
        Push(new LogEntry(e.Seq, e.Type, "(folded into the mana line above)", IsMinor: true), p);
        return true;
    }

    private string ManaSource(JsonElement p) => Card(p, "sourceId", "sourceName", "a permanent");

    // Cards moved hand -> stack whose SpellCast has not come yet: where that attempt's lines start.
    private readonly Dictionary<Guid, int> _castStarts = new();
    private (int Index, string Name)? _resolved;
    private (int Index, string Name)? _fromStack;

    // Each entry's payload (same index as _entries), for folds that look back.
    private readonly List<JsonElement> _payloads = new();
    // Lines made minor because another line now says them (they still count as having happened).
    private readonly HashSet<int> _folded = new();

    private void Push(LogEntry entry, JsonElement payload)
    {
        _entries.Add(entry);
        if (entry.EventType == "PlayerLostEvent" && Str(payload, "reason") != "Conceded" && Id(payload, "playerId") is Guid lost)
            _lossesToExplain.Add((_entries.Count - 1, lost));
        _payloads.Add(payload);
    }

    private void FoldAway(int index)
    {
        _entries[index] = _entries[index] with { IsMinor = true };
        _folded.Add(index);
    }

    /// <summary>The latest line a reader sees, or null.</summary>
    private int? LastLine()
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
            if (!_entries[i].IsMinor) return i;
        return null;
    }

    private static bool IsToGraveyard(JsonElement p) => Str(p, "from") == "Battlefield" && Str(p, "to") == "Graveyard";

    // CardMovedPayload.IsToken is optional on the wire. A masked move carries no token identity.
    internal static bool IsTokenDeparture(JsonElement p) => Bool(p, "isToken") && !Bool(p, "hidden")
        && Str(p, "from") == "Battlefield" && Str(p, "to") is not (null or "Battlefield");

    private static bool HasType(JsonElement p, string type) =>
        Items(p, "types").Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == type);

    // Where a priority window ends: what comes after the last of these, up to a
    // StackObjectResolved, is that object's resolution (CR 608.2: the engine runs the effects,
    // then reports the object resolved).
    private static readonly HashSet<string> Boundaries = new(StringComparer.Ordinal)
    {
        "AllPlayersPassedEvent", "PriorityPassedEvent", "PriorityReceivedEvent", "StackObjectResolvedEvent",
        "TurnStartedEvent", "StepStartedEvent",
    };

    private int LastBoundary()
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
            if (Boundaries.Contains(_entries[i].EventType)) return i;
        return -1;
    }

    /// <summary>Indices of the lines since every player passed (CR 117.4: the top object then
    /// resolves): a resolving object's effects. None when the last boundary is anything else.</summary>
    private IEnumerable<int> ResolutionLines()
    {
        var boundary = LastBoundary();
        if (boundary < 0 || _entries[boundary].EventType != "AllPlayersPassedEvent") return [];
        return Enumerable.Range(boundary + 1, _entries.Count - boundary - 1);
    }

    // A land sacrificed to its own ability (CR 701.21: a fetch land's "Pay 1 life, Sacrifice"):
    // "Bot cracks Arid Mesa (pays 1 life)", and on resolution "... for Steam Vents (pays 1 life)".
    private sealed record CrackLine(int Index, string Head, string Life);

    private CrackLine? _crack;
    private readonly Dictionary<Guid, CrackLine> _crackStacks = new();

    /// <summary>The crack line for an activation whose costs (the lines just before it, back
    /// to the last priority boundary) sacrificed its own land source; null otherwise. Folds the
    /// sacrifice and life lines into it.</summary>
    private string? Crack(JsonElement p, int index)
    {
        if (Id(p, "sourceInstanceId") is not Guid source || Id(p, "controllerId") is not Guid player) return null;
        int? sacrifice = null, life = null;
        var land = false;
        for (var i = _entries.Count - 1; i >= 0 && !Boundaries.Contains(_entries[i].EventType); i--)
        {
            var q = _payloads[i];
            var type = _entries[i].EventType;
            if (type == "CardMovedEvent" && Id(q, "cardId") == source && IsToGraveyard(q))
            {
                if (IsTokenDeparture(q)) return null; // Keep the explanation on the sacrifice line.
                land |= HasType(q, "Land");
            }
            if (_entries[i].IsMinor) continue;
            if (sacrifice == null && type == "PermanentSacrificedEvent" && Id(q, "cardId") == source && Id(q, "playerId") == player) sacrifice = i;
            else if (life == null && type == "LifePaidEvent" && Id(q, "playerId") == player && Bool(q, "wasCost")) life = i;
            else break;
        }
        if (sacrifice is not int sacIndex || !land) return null;
        FoldAway(sacIndex);
        var paid = "";
        if (life is int lifeIndex && Int(_payloads[lifeIndex], "amount") is int amount)
        {
            FoldAway(lifeIndex);
            paid = $" ({Verb(p, "controllerId", "pay")} {amount} life)";
        }
        var name = Str(p, "sourceName") is { Length: > 0 } s ? s : Card(_payloads[sacIndex], "cardId", "cardName", "a land");
        var head = $"{Subject(p, "controllerId")} {Verb(p, "controllerId", "crack")} {name}";
        _crack = new CrackLine(index, head, paid);
        return head + paid;
    }

    /// <summary>A crack's ability resolving: the land its search put onto the battlefield goes
    /// on the crack line, if nothing a reader sees came in between and it entered untapped.</summary>
    private void Fetched(CrackLine crack)
    {
        var boundary = LastBoundary();
        if (Enumerable.Range(crack.Index + 1, Math.Max(0, boundary - crack.Index)).Any(i => !_entries[i].IsMinor)) return;
        var player = Id(_payloads[crack.Index], "controllerId");
        foreach (var i in ResolutionLines())
        {
            var q = _payloads[i];
            if (_entries[i].IsMinor || _entries[i].EventType != "CardMovedEvent" || Str(q, "from") != "Library"
                || Str(q, "to") != "Battlefield" || Id(q, "ownerId") != player) continue;
            if (Bool(q, "tapped")) return;
            var found = Str(q, "cardName") is { Length: > 0 } n ? n : HasType(q, "Land") ? "a land" : null;
            if (found == null) return;
            FoldAway(i);
            _entries[crack.Index] = _entries[crack.Index] with { Text = $"{crack.Head} for {found}{crack.Life}" };
            return;
        }
    }

    // CR 106.5 (#344): a tap that added nothing comes as {0}. It is no payment (CR 106.12a), so it
    // keeps its own line and joins no other mana or cast line.
    private static bool AddedNoMana(JsonElement p) => Str(p, "mana") == "{0}";

    // Mana in cost notation; every mana string on the wire is braced (CR 107.4).
    private static string ManaOf(JsonElement p) =>
        AddedNoMana(p) ? "no mana" : Str(p, "mana") is { Length: > 0 } m ? m : "mana";

    private string ManaVerb(JsonElement p) => Id(p, "sourceId") is Guid s && _openTaps.ContainsKey(s) ? "tap" : "activate";

    // Lines another line explains.
    private void Fold(string type, JsonElement p, int index)
    {
        switch (type)
        {
            case "PermanentTappedEvent" when Id(p, "permanentId") is Guid tapped:
                _openTaps[tapped] = index;
                break;
            case "ManaAbilityActivatedEvent" when Id(p, "sourceId") is Guid source:
                Explain(source);
                break;
            case "AbilityActivatedEvent" when Id(p, "sourceInstanceId") is Guid source:
                Explain(source);
                break;
            case "CreatureAttacksEvent" when Id(p, "attackerId") is Guid attacker:
                Explain(attacker);
                break;
            case "AttackersDeclaredEvent":
                foreach (var a in Items(p, "attackers"))
                    if (Id(a, "attackerId") is Guid id) Explain(id);
                break;
            case "SpellCastEvent" when Id(p, "stackId") is Guid stack:
                _casts[stack] = index;
                break;
            case "TargetsChosenEvent" when Id(p, "stackId") is Guid stack && _casts.Remove(stack, out var cast):
                var line = _entries[cast];
                _entries[cast] = line with { Text = $"{line.Text} targeting {Targets(p)}" };
                break;
        }
    }

    private void Explain(Guid permanent)
    {
        if (!_openTaps.Remove(permanent, out var tap)) return;
        _entries[tap] = _entries[tap] with { IsMinor = true };
    }

    // ── Pieces ────────────────────────────────────────────────────────────

    private bool IsYou(Guid? id) => id is Guid g && g == viewerId;

    private string PlayerName(Guid? id) =>
        id is Guid g && nameOf(g) is { Length: > 0 } n ? n : UnknownPlayer;

    // A player the client has no name for yet (an event before the first snapshot).
    private const string UnknownPlayer = "Another player";

    /// <summary>"You" or the player's name, as a sentence subject.</summary>
    private string Subject(JsonElement p, string idProp) => IsYou(Id(p, idProp)) ? "You" : PlayerName(Id(p, idProp));

    /// <summary>"you" or the player's name, as an object.</summary>
    private string Object(Guid? id) => IsYou(id) ? "you" : PlayerName(id) is var n && n == UnknownPlayer ? "another player" : n;

    private string Possessive(Guid? id) => IsYou(id) ? "Your" : $"{PlayerName(id)}'s";

    /// <summary>"your" / "Bot's" / "its owner's" for the card's owner, mid-sentence.</summary>
    private string Owner(JsonElement p) => Id(p, "ownerId") is Guid o ? (IsYou(o) ? "your" : $"{PlayerName(o)}'s") : "its owner's";

    /// <summary>Second-person agreement: "You draw" / "Bot draws".</summary>
    private string Verb(JsonElement p, string idProp, string bare, string? third = null) =>
        IsYou(Id(p, idProp)) ? bare : third ?? bare + "s";

    /// <summary>A card's name from the payload, else from what we have seen, else <paramref name="fallback"/>.</summary>
    private string Card(JsonElement p, string idProp, string? nameProp, string fallback = "a card")
    {
        if (nameProp != null && Str(p, nameProp) is { Length: > 0 } n) return n;
        if (Id(p, idProp) is Guid id && nameOf(id) is { Length: > 0 } seen) return seen;
        return fallback;
    }

    private string Target(JsonElement p, string idProp, bool isPlayer) =>
        isPlayer ? Object(Id(p, idProp)) : Card(p, idProp, null, "a permanent");

    private string Defender(JsonElement p) =>
        Id(p, "defendingPermanentId") is Guid perm ? nameOf(perm) ?? "a permanent" : Object(Id(p, "defendingPlayerId"));

    private string Targets(JsonElement p)
    {
        var names = Items(p, "targets").Select(t =>
        {
            var id = Id(t, "id");
            return Str(t, "kind") switch
            {
                "Player" => Object(id),
                "Spell" => id is Guid s && nameOf(s) is { Length: > 0 } n ? n : "a spell",
                _ => id is Guid c && nameOf(c) is { Length: > 0 } n ? n : "a card",
            };
        }).ToList();
        return names.Count == 0 ? "nothing" : JoinAnd(names);
    }

    private string Tapped(JsonElement p)
    {
        var who = Id(p, "causedById") ?? Id(p, "controllerId");
        var name = Card(p, "permanentId", "permanentName", "a permanent");
        if (who == null) return $"{name} becomes tapped";
        return $"{(IsYou(who) ? "You" : PlayerName(who))} {(IsYou(who) ? "tap" : "taps")} {name}";
    }

    private string ManaAbility(JsonElement p)
    {
        var source = Card(p, "sourceId", "sourceName", "a permanent");
        var mana = ManaOf(p);
        // Tapped for it (the usual case: the tap line just before is folded into this one).
        var tapped = Id(p, "sourceId") is Guid s && _openTaps.ContainsKey(s);
        var verb = tapped ? "tap" : "activate";
        return $"{Subject(p, "playerId")} {Verb(p, "playerId", verb)} {source} for {mana}";
    }

    private string Countered(JsonElement p)
    {
        var spell = Card(p, "cardId", "cardName", "a spell");
        // CR 608.2b: every target was illegal on resolution.
        if (Str(p, "reason") == "AllTargetsIllegal") return $"{spell} is countered: its targets are gone";
        if (Str(p, "counteringName") is { Length: > 0 } by0) return $"{by0} counters {spell}";
        return Id(p, "counteringControllerId") is Guid by
            ? $"{(IsYou(by) ? "You" : PlayerName(by))} {(IsYou(by) ? "counter" : "counters")} {spell}"
            : $"{spell} is countered";
    }

    private string Surveil(JsonElement p)
    {
        var n = Int(p, "n") ?? 0;
        var toGrave = Items(p, "toGraveyard").Select(c => Str(c, "cardName") is { Length: > 0 } s ? s : "a card").ToList();
        var toTop = Int(p, "toTopCount") ?? 0;
        var parts = new List<string>();
        if (toGrave.Count > 0) parts.Add($"{JoinAnd(toGrave)} to the graveyard");
        if (toTop > 0) parts.Add($"{toTop} on top");
        return $"{Subject(p, "playerId")} {Verb(p, "playerId", "surveil")} {n}" + (parts.Count > 0 ? ": " + string.Join(", ", parts) : "");
    }

    // CR 601.2a, 903.8: a spell is cast from a hand, or a commander from the command zone.
    private static bool StartsCast(JsonElement p) => Str(p, "from") is "Hand" or "Command" && Str(p, "to") == "Stack";

    // The cast a move from the stack back to a hand ends. The caster, and anyone who could look at the card, get
    // its id. A face-down cast taken back reaches everyone else as {from, to, ownerId, hidden} with no card id
    // (Majik-Gaming/majik#6020): it ends the latest open cast of that owner, and says nothing more.
    private bool TakeOpenCast(JsonElement p, out int started)
    {
        if (Id(p, "cardId") is Guid back) return _castStarts.Remove(back, out started);
        started = -1;
        if (!Bool(p, "hidden") || Id(p, "ownerId") is not Guid owner) return false;
        Guid? latest = null;
        foreach (var (card, index) in _castStarts)
            if (Id(_payloads[index], "ownerId") == owner && (latest is null || index > _castStarts[latest.Value]))
                latest = card;
        return latest is Guid found && _castStarts.Remove(found, out started);
    }

    private string Moved(JsonElement p)
    {
        var from = Str(p, "from") ?? "?";
        var to = Str(p, "to") ?? "?";
        if (Bool(p, "hidden"))
            return $"{Subject(p, "ownerId")} {Verb(p, "ownerId", "move")} a card from {Zone(from)} to {Zone(to)}";
        var card = Card(p, "cardId", "cardName");
        // CR 111.7–8 and 704.5d: the zone change happens, then the token ceases to exist.
        if (IsTokenDeparture(p))
            return $"{card} (token) moves from the battlefield to {TokenDestination(p)}, then ceases to exist";
        return to switch
        {
            "Battlefield" => Bool(p, "tapped") ? $"{card} enters the battlefield tapped" : $"{card} enters the battlefield",
            "Graveyard" when from == "Stack" => $"{card} goes to {Owner(p)} graveyard",
            // CR 700.4: a creature put into a graveyard from the battlefield dies.
            "Graveyard" when from == "Battlefield" && Items(p, "types").Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "Creature") => $"{card} dies",
            "Graveyard" => $"{card} is put into {Owner(p)} graveyard from {Zone(from)}",
            "Exile" => $"{card} is exiled from {Zone(from)}",
            // CR 903.9: its owner chose it.
            "Command" => $"{card} goes to the command zone",
            // A spell leaving the stack for the hand: its cast was cancelled or it was bounced.
            "Hand" when from == "Stack" => $"{card} returns to {Owner(p)} hand",
            "Hand" => $"{card} is put into {Owner(p)} hand from {Zone(from)}",
            _ => $"{card} moves from {Zone(from)} to {Zone(to)}",
        };
    }

    private string TokenSacrificeSuffix(JsonElement p) => $" (token, goes to {TokenDestination(p)} and ceases to exist)";

    private string TokenDestination(JsonElement p) => Str(p, "to") switch
    {
        "Graveyard" => $"{Owner(p)} graveyard",
        "Hand" => $"{Owner(p)} hand",
        "Library" => $"{Owner(p)} library",
        "Command" => "the command zone",
        var to => Zone(to ?? "?"),
    };

    private static string JoinAnd(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}",
    };

    private static bool IsEmpty(JsonElement p) =>
        p.ValueKind != JsonValueKind.Object || !p.EnumerateObject().Any(x => x.Value.ValueKind != JsonValueKind.Null);

    /// <summary>"Goblin Guide trigger" becomes "Goblin Guide's triggered ability resolves".</summary>
    private static string Resolved(JsonElement p)
    {
        var description = Str(p, "description") ?? "An ability";
        const string trigger = " trigger";
        if (Str(p, "kind") == "TriggeredAbility" && description.EndsWith(trigger, StringComparison.Ordinal))
        {
            var name = description[..^trigger.Length];
            return $"{name}{(name.EndsWith('s') ? "'" : "'s")} trigger resolves";
        }
        return $"{description} resolves";
    }

    private static string Zone(string zone) => zone.ToLowerInvariant() switch
    {
        "battlefield" => "the battlefield",
        "stack" => "the stack",
        "exile" => "exile",
        var z => z,
    };

    /// <summary>"PreCombatMain" → "Pre combat main".</summary>
    internal static string Humanize(string pascal)
    {
        if (string.IsNullOrEmpty(pascal)) return pascal;
        var sb = new System.Text.StringBuilder(pascal.Length + 8);
        for (var i = 0; i < pascal.Length; i++)
        {
            var c = pascal[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(pascal[i - 1])) sb.Append(' ').Append(char.ToLowerInvariant(c));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // ── JSON access (property names are matched case-insensitively) ─────

    internal static JsonElement? Prop(JsonElement payload, string name)
    {
        if (payload.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in payload.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind != JsonValueKind.Null)
                return p.Value;
        return null;
    }

    internal static string? Str(JsonElement p, string name) =>
        Prop(p, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : Prop(p, name)?.ToString();

    internal static int? Int(JsonElement p, string name) =>
        Prop(p, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;

    internal static Guid? Id(JsonElement p, string name) =>
        Prop(p, name) is { ValueKind: JsonValueKind.String } v && v.TryGetGuid(out var g) && g != Guid.Empty ? g : null;

    internal static bool Bool(JsonElement p, string name) =>
        Prop(p, name) is { ValueKind: JsonValueKind.True };

    internal static IEnumerable<JsonElement> Items(JsonElement p, string name) =>
        Prop(p, name) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];

    private static IEnumerable<string> Strings(JsonElement p, string name) =>
        Items(p, name).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "");
}
