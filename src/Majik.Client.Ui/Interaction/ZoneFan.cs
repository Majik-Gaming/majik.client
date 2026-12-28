using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>One player's graveyard or exile (<paramref name="Zone"/>: <see cref="PickHomes.Graveyard"/>
/// or <see cref="PickHomes.Exile"/>).</summary>
public sealed record PileRef(Guid OwnerId, string Zone);

/// <summary>One card of a zone fan.</summary>
/// <param name="Key">Its instance id, or a stand-in for a hidden card (the engine sends none).</param>
/// <param name="View">The card as the view has it.</param>
/// <param name="Snapshot">The prompt's candidate, for one the view's pile does not hold.</param>
public sealed record ZoneFanCard(Guid Key, CardView? View, CardSnapshotDto? Snapshot, PhasedPermanentView? Phased = null)
{
    public CardFace Face(ICardInfoService info) => Phased is { } phased ? PhasedFace(phased, info) : View != null
        ? CardFace.From(View, info)
        : CardFace.FromName(Snapshot!.Name, info, Snapshot.Power, Snapshot.Toughness) with { IsCommander = Snapshot.IsCommander };

    public static CardFace PhasedFace(PhasedPermanentView card, ICardInfoService info)
    {
        var printed = card.IsToken
            ? new CardFace(card.CardName, "", "", "", null, null, null, false)
            : CardFace.FromName(card.CardName, info);
        if (!card.IsFaceDown) return printed;
        return CardFace.Hidden with { IsFaceDown = true, Peek = card.NameIsConcealed ? null : printed };
    }
}

/// <summary>A pile's cards in zone order (the newest last, so it is on the right).</summary>
public sealed record ZoneFanGroup(PileRef Pile, string Label, IReadOnlyList<ZoneFanCard> Cards);

/// <summary>What a graveyard / exile fan holds.</summary>
public sealed record ZoneFanModel(IReadOnlyList<ZoneFanGroup> Groups, IReadOnlySet<Guid> Choosable, string Eyebrow)
{
    public IReadOnlyList<ZoneFanCard> Cards => Groups.SelectMany(g => g.Cards).ToList();

    public IReadOnlySet<PileRef> Piles => Groups.Select(g => g.Pile).ToHashSet();

    /// <summary>The cards of this fan that can be chosen.</summary>
    public int ChoosableCount => Groups.SelectMany(g => g.Cards).Count(c => Choosable.Contains(c.Key));
}

/// <summary>
/// Graveyards and exile in the zone fan (#153, design 2026-12-06): which prompts open it by
/// themselves, and which cards it holds. A candidate's pile is its snapshot's <c>Zone</c> and
/// <c>OwnerId</c> (engine #4398); no legality is decided here.
/// </summary>
public static class ZoneFan
{
    public const string PhasedOutZone = "PhasedOut";

    public static string PhasingTooltip(MatchView view, PlayerView player)
    {
        const int limit = 6;
        var lines = player.PhasedOut.Take(limit)
            .Select(card => $"{card.DisplayName} · {ReturnLine(view, card)}").ToList();
        if (player.PhasedOut.Count > limit) lines.Add($"and {player.PhasedOut.Count - limit} more");
        return string.Join('\n', lines);
    }

    private static string ReturnLine(MatchView view, PhasedPermanentView card)
    {
        // CR 702.26g: an indirect attachment's root determines its return, even across seats.
        if (card.IsIndirect)
        {
            if (card.RootId is not Guid root || view.PhasedOut(root) is not { IsIndirect: false } host)
                return "Returns with the permanent it is attached to";
            card = host;
        }

        // CR 702.26n: the next actual untap after the departed seat's turn would begin.
        return view.Player(card.ReturnSeatId) switch
        {
            { HasLost: true } seat => "Returns in the next untap step after "
                + $"{(seat.Id == view.ViewerId ? "your" : $"{seat.ShortName}'s")} turn would have begun",
            { Id: var id } when id == view.ViewerId => "Returns when you untap",
            { } seat => $"Returns when {seat.ShortName} untaps",
            null => "Returns in a later untap step",
        };
    }

    private static ZoneFanModel? BrowsePhased(MatchView view, PileRef pile)
    {
        var player = view.Player(pile.OwnerId);
        var entries = view.Players.SelectMany(seat => seat.PhasedOut);
        var local = pile.OwnerId == Guid.Empty ? entries : player?.PhasedOut ?? [];
        var orderedKeys = local.Select(GroupKey).ToHashSet();
        if (orderedKeys.Count == 0) return null;
        static Guid GroupKey(PhasedPermanentView card) => card.IsIndirect ? card.RootId ?? card.Id : card.Id;

        // The chip counts this seat's permanents. The fan also shows companions held by other seats.
        // Everything that returns at the same time is one run under one line, each host followed by its
        // attachments: a whole board is one run of thirty, not thirty runs with the same line.
        var groups = entries.Where(card => orderedKeys.Contains(GroupKey(card)))
            .GroupBy(GroupKey).Select(hosted => hosted.OrderBy(card => card.IsIndirect).ToList())
            .GroupBy(hosted => ReturnLine(view, hosted[0]))
            .Select(run => new ZoneFanGroup(pile, run.Key,
                run.SelectMany(hosted => hosted).Select(card => new ZoneFanCard(card.Id, null, null, card)).ToList()))
            .ToList();
        var title = player == null ? "Phased-out permanents"
            : player.Id == view.ViewerId ? "Your phased-out permanents" : $"{player.ShortName}'s phased-out permanents";
        return new ZoneFanModel(groups, new HashSet<Guid>(), title);
    }

    private static readonly string[] Zones = [PickHomes.Graveyard, PickHomes.Exile];

    public static bool IsPileZone(string? zone) => zone is PickHomes.Graveyard or PickHomes.Exile;

    /// <summary>The prompt opens the fan: a targets prompt, or a plain card pick, with a candidate
    /// in a graveyard or exile. Orders, piles, modes and values keep their own surface, and so does
    /// a pick that reaches a zone the fan does not show yet (library, sideboard: #168).</summary>
    public static bool Opens(PromptModel prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        switch (prompt)
        {
            case TargetsPrompt t:
                return t.Cards.Any(c => IsPileZone(c.Zone));

            case ChoicePrompt c:
                if (!(string.Equals(c.Kind, "PickOne", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.Kind, "PickN", StringComparison.OrdinalIgnoreCase)) || c.IsModes) return false;
                var any = false;
                foreach (var o in c.Options)
                {
                    if (o.Kind is "Player" or "Spell") continue;
                    var card = c.Cards.FirstOrDefault(x => x.InstanceId == o.Id);
                    if (card == null) return false;
                    if (IsPileZone(card.Zone)) any = true;
                    else if (card.Zone is not ("Battlefield" or "Stack" or "Hand")) return false;
                }
                return any;

            default:
                return false;
        }
    }

    /// <summary>The prompt's card candidates that are in a pile.</summary>
    public static IReadOnlyList<CardSnapshotDto> PileCandidates(PromptModel prompt) => !Opens(prompt) ? [] : prompt switch
    {
        TargetsPrompt t => t.Cards.Where(c => IsPileZone(c.Zone)).ToList(),
        ChoicePrompt c => c.Cards.Where(x => IsPileZone(x.Zone) && c.Options.Any(o => o.Id == x.InstanceId)).ToList(),
        _ => [],
    };

    /// <summary>The fan a prompt opens: every pile holding a candidate, whole and in its order,
    /// graveyards first, yours before the other players' (in turn order). Null when the prompt opens none.</summary>
    public static ZoneFanModel? For(PromptModel prompt, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var candidates = PileCandidates(prompt);
        var groups = new List<ZoneFanGroup>();
        foreach (var zone in Zones)
            foreach (var player in view.Others.Prepend(view.You))
            {
                var here = candidates.Where(c => c.Zone == zone && c.OwnerId == player.Id).ToList();
                if (here.Count > 0) groups.Add(Group(view, new PileRef(player.Id, zone), here));
            }
        if (groups.Count == 0) return null;
        return new ZoneFanModel(groups, candidates.Select(c => c.InstanceId).ToHashSet(), Eyebrow(groups));
    }

    /// <summary>One pile opened to look at; at priority the cards you can act on there are lit.
    /// Null when the pile is empty.</summary>
    public static ZoneFanModel? Browse(MatchView view, PileRef pile, PromptModel? prompt)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(pile);
        if (pile.Zone == PhasedOutZone) return BrowsePhased(view, pile);
        var group = Group(view, pile, []);
        if (group.Cards.Count == 0) return null;
        var lit = prompt is PriorityPrompt ? PickHomes.InPile(prompt, view, pile.OwnerId, pile.Zone) : [];
        return new ZoneFanModel([group], lit.ToHashSet(), group.Label);
    }

    /// <summary>"Your graveyard", "Bot's exile".</summary>
    public static string Label(MatchView view, PileRef pile)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(pile);
        var owner = pile.OwnerId == view.You.Id ? "Your" : view.OtherName(pile.OwnerId) + "'s";
        return owner + (pile.Zone == PickHomes.Graveyard ? " graveyard" : " exile");
    }

    private static string Eyebrow(IReadOnlyList<ZoneFanGroup> groups)
    {
        if (groups.Count == 1) return groups[0].Label;
        var graves = groups.Count(g => g.Pile.Zone == PickHomes.Graveyard);
        if (graves == groups.Count) return "Graveyards";
        if (graves == 0) return "Exile";
        return graves == 1 ? "Graveyard and exile" : "Graveyards and exile";
    }

    private static ZoneFanGroup Group(MatchView view, PileRef pile, IReadOnlyList<CardSnapshotDto> candidates)
    {
        var player = view.Player(pile.OwnerId) ?? PlayerView.Empty(pile.OwnerId);
        var held = pile.Zone == PickHomes.Graveyard ? player.Graveyard : player.Exile;
        var cards = held.Select((c, i) => new ZoneFanCard(c.InstanceId != Guid.Empty ? c.InstanceId : StandIn(view, pile, i), c, null)).ToList();
        foreach (var c in candidates)
            if (cards.All(x => x.Key != c.InstanceId)) cards.Add(new ZoneFanCard(c.InstanceId, null, c));
        return new ZoneFanGroup(pile, Label(view, pile), cards);
    }

    // A key for the i-th card of a pile when it is hidden (face down in exile): stable, and no
    // engine id looks like it.
    private static Guid StandIn(MatchView view, PileRef pile, int index) =>
        new(index + 1, (short)(pile.OwnerId == view.You.Id ? 1 : 2), (short)(pile.Zone == PickHomes.Graveyard ? 1 : 2),
            0xFA, 0x11, 0, 0, 0, 0, 0, 0);
}
