using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>
/// Immutable view of the match for one viewer, rebuilt wholesale from a <see cref="GameStateDto"/>
/// snapshot plus the current prompt (<see cref="MatchViewBuilder"/>). Nothing here is computed by
/// rules logic: zones, P/T, tapped state and counters are the snapshot's; highlights are the ids
/// the current prompt offered.
/// </summary>
/// <param name="GameId">Engine game id (empty before the first snapshot).</param>
/// <param name="ViewerId">The seat this view is for (never assumed to be the Alice seat).</param>
/// <param name="TurnNumber">CR 500 turn counter; 0 during the mulligan.</param>
/// <param name="Phase">Engine phase/step label (e.g. <c>PreCombatMain</c>, <c>DeclareAttackers</c>); null before the game starts.</param>
/// <param name="ActivePlayerId">Whose turn it is.</param>
/// <param name="PriorityPlayerId">The player whose priority decision (CR 117) the engine is
/// waiting for right now: the viewer whenever a priority prompt is pending for them, else the
/// snapshot's <c>GameStateDto.PriorityPlayerId</c>. Null at every other time (state-based
/// actions, triggers going on the stack, resolution, a non-priority prompt). Never use it to hide
/// or disable a prompt: a prompt for the viewer is authoritative.</param>
/// <param name="Players">Every player of the game in seat order (the engine's turn order, CR 101.4),
/// the viewer among them (<see cref="You"/>). A two-player game is a list of two; nothing in the
/// view holds "the other player".</param>
/// <param name="Stack">The stack, top first (CR 405).</param>
/// <param name="Seq">Seq of the last event folded into the snapshot.</param>
public sealed record MatchView(
    Guid GameId,
    Guid ViewerId,
    int TurnNumber,
    string? Phase,
    Guid ActivePlayerId,
    Guid? PriorityPlayerId,
    IReadOnlyList<PlayerView> Players,
    IReadOnlyList<StackItemView> Stack,
    long Seq)
{
    /// <summary>CR 903.10a — the combat damage from one commander that loses the game, as the
    /// snapshot says it; null in a game without commanders.</summary>
    public int? LethalCommanderDamage { get; init; }

    /// <summary>CR 708.8: the face-down permanents turned face up so far, from the public
    /// <c>PermanentTurnedFaceUp</c> events: the id the viewer knew the object by while it was face down (for
    /// anyone who could not look at it, its alias) to the id it has now. The engine re-keys the object in every
    /// snapshot, so a screen that holds an id across snapshots (a card node, a hover) follows it here instead of
    /// seeing a permanent leave and another enter. Empty until one is turned up.</summary>
    public IReadOnlyDictionary<Guid, Guid> TurnedUp { get; init; } = EmptyTurnedUp;

    private static readonly IReadOnlyDictionary<Guid, Guid> EmptyTurnedUp = new Dictionary<Guid, Guid>();

    /// <summary>The id the viewer knows <paramref name="id"/> by now: the revealed id when it is a face-down
    /// alias that was turned up (followed through every turn-up), else <paramref name="id"/> itself.</summary>
    public Guid Current(Guid id)
    {
        for (var steps = 0; steps < TurnedUp.Count && TurnedUp.TryGetValue(id, out var now) && now != id; steps++) id = now;
        return id;
    }

    /// <summary>The view before the first snapshot arrives: the viewer alone at the table.</summary>
    public static MatchView Empty(Guid viewerId) => new(Guid.Empty, viewerId, 0, null, Guid.Empty, null,
        [PlayerView.Empty(viewerId)], [], 0);

    /// <summary>The viewer's own seat (an empty player while the snapshot does not list the viewer).</summary>
    public PlayerView You => Player(ViewerId) ?? PlayerView.Empty(ViewerId);

    /// <summary>Every player but the viewer, in turn order starting with the one who plays after
    /// the viewer (CR 101.4: the seat order, read round the table from the viewer's seat).</summary>
    public IReadOnlyList<PlayerView> Others
    {
        get
        {
            var seat = Seat(ViewerId);
            if (seat < 0) return Players;
            return Players.Skip(seat + 1).Concat(Players.Take(seat)).ToList();
        }
    }

    /// <summary>The player with this id, or null when no such player is at the table.</summary>
    public PlayerView? Player(Guid playerId)
    {
        foreach (var p in Players)
            if (p.Id == playerId) return p;
        return null;
    }

    /// <summary>The player's place in seat order, or -1.</summary>
    public int Seat(Guid playerId)
    {
        for (var i = 0; i < Players.Count; i++)
            if (Players[i].Id == playerId) return i;
        return -1;
    }

    /// <summary>The name a sentence uses for a player other than the viewer
    /// (<see cref="PlayerView.ShortName"/>), or null when the id is the viewer's or no player's.</summary>
    public string? OtherName(Guid? playerId) =>
        playerId is Guid id && id != ViewerId && Player(id) is { } p ? p.ShortName : null;

    /// <summary>The player who owns the card (it is in one of their visible zones), or null.</summary>
    public PlayerView? HolderOf(Guid instanceId) => instanceId == Guid.Empty ? null
        : Players.FirstOrDefault(p => p.AllCards.Any(c => c.InstanceId == instanceId));

    /// <summary>A copy with one player changed (scripted boards, tests).</summary>
    public MatchView WithPlayer(Guid playerId, Func<PlayerView, PlayerView> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return this with { Players = Players.Select(p => p.Id == playerId ? change(p) : p).ToList() };
    }

    /// <summary>It is the viewer's turn.</summary>
    public bool IsYourTurn => ActivePlayerId == ViewerId && ViewerId != Guid.Empty;

    /// <summary>Find a phased-out permanent by its viewer-specific id (CR 702.26).</summary>
    public PhasedPermanentView? PhasedOut(Guid id) => id == Guid.Empty ? null
        : Players.SelectMany(player => player.PhasedOut).FirstOrDefault(card => card.Id == id);

    /// <summary>Find a card in any visible zone of any player, or null.</summary>
    public CardView? FindCard(Guid instanceId) => instanceId == Guid.Empty ? null
        : Players.SelectMany(p => p.AllCards).FirstOrDefault(c => c.InstanceId == instanceId);
}

/// <summary>One player as the viewer sees them.</summary>
/// <param name="Hand">Hand cards; another player's are hidden placeholders (<see cref="CardView.IsHidden"/>), one per card.</param>
/// <param name="Lands">Battlefield permanents that are lands and not creatures (the back row).</param>
/// <param name="NonLands">Every other battlefield permanent, creatures (animated lands too) first
/// (<see cref="Creatures"/> then <see cref="Others"/>).</param>
/// <param name="IsSelectable">The player is a candidate of the current prompt (a target or choice option).</param>
public sealed record PlayerView(
    Guid Id,
    string Name,
    int Life,
    bool HasLost,
    ManaPoolDto Mana,
    bool IsActive,
    IReadOnlyList<CardView> Hand,
    IReadOnlyList<CardView> Lands,
    IReadOnlyList<CardView> NonLands,
    IReadOnlyList<CardView> Graveyard,
    IReadOnlyList<CardView> Exile,
    int LibraryCount,
    bool IsSelectable)
{
    public int HandCount => Hand.Count;

    /// <summary>CR 702.26b–d: retained by this battlefield but absent from the live board.</summary>
    public IReadOnlyList<PhasedPermanentView> PhasedOut { get; init; } = [];

    /// <summary>CR 903.6 — the command zone, public to every viewer; empty outside Commander.</summary>
    public IReadOnlyList<CardView> Command { get; init; } = [];

    /// <summary>CR 903.3 — the commanders this player began with, wherever the cards are now.</summary>
    public IReadOnlyList<CommanderView> Commanders { get; init; } = [];

    /// <summary>CR 903.10a — the combat damage each commander of the game has dealt to this player.</summary>
    public IReadOnlyList<CommanderDamageView> CommanderDamage { get; init; } = [];

    /// <summary>The front rank: battlefield creatures (animated lands and artifacts too).</summary>
    public IReadOnlyList<CardView> Creatures => NonLands.Where(c => BattlefieldRank.Of(c) == Rank.Creatures).ToList();

    /// <summary>Planeswalkers and battles that are not creatures: their own spot in the front rank (#34).</summary>
    public IReadOnlyList<CardView> Attackables => NonLands.Where(c => BattlefieldRank.Of(c) == Rank.Attackable).ToList();

    /// <summary>The half row (#34): every other permanent that is neither a creature nor a land
    /// (artifacts, enchantments, tokens such as Clue), battlefield order.</summary>
    public IReadOnlyList<CardView> Others => NonLands.Where(c => BattlefieldRank.Of(c) == Rank.Others).ToList();

    /// <summary>One flag per hand card, in hand order: revealed (<see cref="CardView.IsRevealed"/>).</summary>
    public IReadOnlyList<bool> HandRevealed => Hand.Select(c => c.IsRevealed).ToList();

    /// <summary>The name for sentences and status text: the engine names the bot seat
    /// "Bot — Burn" (name, dash, deck), so the part before " — " ("Bot"). The plate shows
    /// <see cref="Name"/> in full.</summary>
    public string ShortName => Short(Name);

    /// <summary>"Bot — Burn" → "Bot"; a name without the separator is returned as is.</summary>
    public static string Short(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var cut = name.IndexOf(" — ", StringComparison.Ordinal);
        return cut > 0 ? name[..cut] : name;
    }
    public int GraveyardCount => Graveyard.Count;
    public int ExileCount => Exile.Count;

    /// <summary>Battlefield permanents, lands last.</summary>
    public IEnumerable<CardView> Battlefield => NonLands.Concat(Lands);

    public IEnumerable<CardView> AllCards => Hand.Concat(NonLands).Concat(Lands).Concat(Graveyard).Concat(Exile).Concat(Command);

    public static PlayerView Empty(Guid id) => new(id, "", 0, false, ManaPoolDto.Empty, false, [], [], [], [], [], 0, false);
}

/// <summary>The viewer's projection of a phased-out permanent (CR 702.26, 708.5).</summary>
public sealed record PhasedPermanentView(Guid Id, string CardName, bool IsFaceDown, Guid ReturnSeatId,
    bool IsIndirect, Guid? RootId, bool IsToken)
{
    public const string FaceDownName = "Face-down permanent";
    public bool NameIsConcealed => IsFaceDown && CardName == FaceDownName;
    public string DisplayName => NameIsConcealed ? "A face-down permanent"
        : IsToken && !CardName.EndsWith(" token", StringComparison.OrdinalIgnoreCase) ? $"{CardName} token" : CardName;
}

/// <summary>One of a player's commanders (CR 903.3), as the snapshot lists it.</summary>
/// <param name="CardId">The card's instance id, the same in every zone.</param>
/// <param name="Tax">CR 903.8 — the additional cost of its next cast from the command zone, in the
/// engine's brace form ("{0}", "{2}", ...). The client adds nothing to any cost itself.</param>
public sealed record CommanderView(Guid CardId, string Name, string Tax);

/// <summary>The combat damage one commander has dealt to the player who lists it (CR 903.10a).</summary>
/// <param name="CommanderName">The commander's name ("" when the snapshot lists no such commander).</param>
public sealed record CommanderDamageView(Guid CommanderId, string CommanderName, int Damage);

/// <summary>Why a card glows (spec art direction: gold = playable now, cyan = selectable/targeted).</summary>
public enum CardHighlight
{
    /// <summary>Nothing to do with this card right now.</summary>
    None,

    /// <summary>Priority: the engine lists it as a land to play, a card to cast or a permanent
    /// with an activatable ability (gold).</summary>
    Playable,

    /// <summary>The current pick prompt offers it: a target, an eligible attacker or blocker, a
    /// choice option, a card to put on the bottom (cyan).</summary>
    Selectable,

    /// <summary>Declare-blockers: an attacking creature the viewer may block.</summary>
    Attacking,
}

/// <summary>One card in a zone.</summary>
/// <param name="InstanceId">Engine instance id; <see cref="Guid.Empty"/> for a hidden card.</param>
/// <param name="Name">Card name; "(hidden)" for a hidden card.</param>
/// <param name="Power">Current power from the snapshot (layers applied), null for non-creatures.</param>
/// <param name="Toughness">Current toughness from the snapshot.</param>
/// <param name="Counters">Counter type → count.</param>
/// <param name="Abilities">The card's abilities as the snapshot describes them (match
/// <see cref="AbilityDto.Id"/> against <see cref="Activatable"/> for menu labels).</param>
/// <param name="Activatable">Abilities of this permanent the current priority prompt lists as activatable.</param>
/// <param name="Attached">Cards exiled with / imprinted on this permanent (CR 702.49).</param>
/// <param name="ProducedManaColors">Colours its mana abilities can make, WUBRG then C (the snapshot's
/// <see cref="CardSnapshotDto.ProducedManaColors"/>); the colour argument of a mana activation.</param>
/// <param name="IsFaceDown">A face-down permanent (CR 708.2). Unless <paramref name="FaceDownCard"/>
/// is set, the name and text are only what the rules let the viewer see ("Face-down permanent", a
/// 2/2 creature): never show anything else.</param>
/// <param name="FaceDownCard">The real card, given only to its controller (CR 708.6), for a peek.</param>
/// <param name="IsRevealed">A hand card known to a player other than its owner (CR 701.20,
/// <see cref="HandReveal"/>): in another player's hand, one the viewer may see now; in the
/// viewer's own hand, one another player can see now.</param>
/// <param name="KeywordDetails">Every keyword of <paramref name="Keywords"/> (then the unproven ones) once more, with
/// whether it is native or added by an effect and by which card (engine #5351, <see cref="KeywordDto"/>);
/// null from an engine that predates it.</param>
/// <param name="NotPlayable">Set when the engine refuses the card (#52: it does not implement it in
/// full, so it can't be cast or played): what is missing, in the engine's plain words ("Dash is not
/// supported yet.", <see cref="CardSnapshotDto.NotPlayableSummary"/>). Null for every other card. The
/// engine judges the front face of a two-faced card; the prompt may still offer its back face.</param>
public sealed record CardView(
    Guid InstanceId,
    string Name,
    string ManaCost,
    IReadOnlyList<string> Types,
    int? Power,
    int? Toughness,
    bool Tapped,
    bool SummoningSick,
    IReadOnlyDictionary<string, int> Counters,
    IReadOnlyList<AbilityDto> Abilities,
    IReadOnlyList<AbilityRefDto> Activatable,
    IReadOnlyList<CardView> Attached,
    CardHighlight Highlight,
    string ProducedManaColors = "",
    bool IsFaceDown = false,
    CardView? FaceDownCard = null,
    bool IsRevealed = false,
    IReadOnlyList<string>? Keywords = null,
    IReadOnlyList<string>? Colors = null,
    string? NotPlayable = null,
    bool IsCommander = false,
    IReadOnlyList<KeywordDto>? KeywordDetails = null)
{
    /// <summary>What else the snapshot says about this permanent that sets it apart from another of
    /// the same name (owner, chosen creature type, super- and subtypes): identical
    /// permanents only pile when it matches.</summary>
    public string Facts { get; init; } = "";

    /// <summary>The name chosen by this permanent, if the engine shows one.</summary>
    public string? ChosenCardName { get; init; }

    /// <summary>The engine refuses this card (#52): it is never offered to cast or play, whatever
    /// the mana or the timing. Not the same as a card that can't be cast right now.</summary>
    public bool IsRefused => NotPlayable != null;

    /// <summary>Shown when the engine refuses a card and says nothing about why.</summary>
    public const string RefusedWithoutReason = "This card is not supported yet.";

    /// <summary>A permanent: the card is on the battlefield, not in a hand, a pile or a zone list.</summary>
    public bool OnBattlefield { get; init; }

    /// <summary>Token identity projected by the engine for this viewer.</summary>
    public bool IsToken { get; init; }

    /// <summary>A face-down / hidden card (another player's hand, a masked move).</summary>
    public bool IsHidden => InstanceId == Guid.Empty;

    /// <summary>The current prompt involves this card (plan: <c>IsHighlighted</c>).</summary>
    public bool IsHighlighted => Highlight != CardHighlight.None;

    public bool IsCreature => Types.Contains("Creature");

    public bool IsLand => Types.Contains("Land");
}

/// <summary>One object on the stack.</summary>
/// <param name="Kind">Engine kind (spell, triggered or activated ability).</param>
/// <param name="Description">Engine description (card name for a spell).</param>
/// <param name="IsSelectable">The current targets prompt offers this spell as a target.</param>
/// <param name="Targets">Its chosen targets in announcement order (CR 601.2c); empty when it has
/// none. While it is being cast these are the targets chosen so far.</param>
/// <param name="IsBeingCast">A spell still being cast (CR 601.2a-h): it moved to the stack as the
/// first step and its caster is choosing modes, X, targets or paying. Always the top item; it
/// keeps its id once cast, and disappears if the cast is cancelled.</param>
/// <param name="SourceCardId">The card it comes from (the spell's card, an ability's source),
/// the instance id the viewer saw in a hand or on the battlefield; null when there is none or
/// it is in a zone hidden from the viewer.</param>
/// <param name="RulesText">An ability's text (CR 113.1); null for spells and when hidden.</param>
/// <param name="AbilityId">The ability it comes from; <c>TriggeredAbilityTriggeredPayload.AbilityId</c>
/// names the same id.</param>
public sealed record StackItemView(Guid Id, string Kind, Guid? ControllerId, string Description, bool IsSelectable,
    IReadOnlyList<StackTargetView> Targets, bool IsBeingCast = false, Guid? SourceCardId = null,
    string? RulesText = null, Guid? AbilityId = null)
{
    public StackItemView(Guid id, string kind, Guid? controllerId, string description, bool isSelectable)
        : this(id, kind, controllerId, description, isSelectable, []) { }

    /// <summary>This spell's card is a commander (CR 903.3; a copy is not).</summary>
    public bool IsCommander { get; init; }
}

/// <summary>One chosen target of a stack object.</summary>
/// <param name="Id">Card instance id, player id or stack object id; <see cref="Guid.Empty"/> when
/// the viewer may not identify it (a hidden card).</param>
/// <param name="Kind">"Card", "Player" or "Spell".</param>
public sealed record StackTargetView(Guid Id, string Kind)
{
    /// <summary>The viewer cannot tell what it is (no arrow can be drawn to it).</summary>
    public bool IsHidden => Id == Guid.Empty;

    public bool IsPlayer => Kind == "Player";

    public bool IsSpell => Kind == "Spell";
}
