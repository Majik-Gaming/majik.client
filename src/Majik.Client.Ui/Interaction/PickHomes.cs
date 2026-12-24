using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>Where a legal pick of a prompt can be clicked.</summary>
public enum PickHomeKind
{
    /// <summary>Nowhere: the player cannot pick it (a defect; <see cref="PickHomes.Unhomed"/>).</summary>
    None,

    /// <summary>On the board: a permanent, a card in your hand (or a revealed one in another player's),
    /// a stack object, or a player's life sphere.</summary>
    Board,

    /// <summary>In a graveyard or exile pile (either player's): the pile is lit and the fan it opens
    /// into holds the card, clickable (#92, #153). A target or card pick opens the fan itself.</summary>
    Pile,

    /// <summary>In the prompt's own modal (a card row, a list, a sheet).</summary>
    Modal,

    /// <summary>In the zone fan the prompt opens (#166): a card of the arc.</summary>
    Fan,
}

/// <summary>The clickable home of one legal pick: for <see cref="PickHomeKind.Pile"/>, whose pile
/// (<paramref name="OwnerId"/>) and which (<paramref name="Zone"/>: <c>"Graveyard"</c> / <c>"Exile"</c>).</summary>
public sealed record PickHome(Guid Id, PickHomeKind Kind, Guid? OwnerId = null, string? Zone = null);

/// <summary>
/// #92 (class): every legal candidate of a prompt must have a clickable home on screen. The board
/// draws battlefields, your hand, the stack and the players card by card, but graveyards and exiles
/// only as piles ("Grave 3"): a target or card choice whose candidate lives there (Agatha's Soul
/// Cauldron, "exile target card from a graveyard", with the card in another player's graveyard) lights
/// that pile, and its fan holds the candidate to click (cyan for a pick, gold for a cast).
/// This is the one place that says where a candidate is clicked; the pile lights, the zone fan
/// and the guard tests all read it. A candidate's pile is its snapshot's zone and owner (engine
/// #4398). No legality is decided here: the ids are the prompt's.
/// </summary>
public static class PickHomes
{
    public const string Graveyard = "Graveyard";
    public const string Exile = "Exile";

    /// <summary>The ids the prompt lets the viewer pick or act on: targets (cards, players, stack
    /// objects), card and other choice options, revealed or searched cards, cards to put on the
    /// bottom, and the priority prompt's lands, casts and ability sources. Empty for prompts that
    /// pick no object (X, yes/no, modes, mana, combat: its creatures are on the board by rule).</summary>
    public static IReadOnlyList<Guid> Candidates(PromptModel prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return prompt switch
        {
            TargetsPrompt t => t.CandidateIds,
            ChoicePrompt c when !c.IsYesNo => c.Options.Where(o => o.Kind != "Value").Select(o => o.Id).ToList(),
            RevealPrompt r => r.EligibleIds.ToList(),
            LibraryPickPrompt l => l.Candidates.Select(c => c.InstanceId).ToList(),
            PriorityPrompt p => p.PlayableLandIds.Concat(p.CastableCardIds)
                .Concat(p.Abilities.Select(a => a.PermanentInstanceId))
                .Concat((p.TurnUpOptions ?? []).Select(o => o.PermanentInstanceId)).Distinct().ToList(),
            _ => [],
        };
    }

    /// <summary>Where <paramref name="id"/>, a candidate of <paramref name="prompt"/>, is clicked
    /// in <paramref name="view"/>.</summary>
    public static PickHome HomeOf(Guid id, PromptModel prompt, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(view);
        var none = new PickHome(id, PickHomeKind.None);
        if (id == Guid.Empty) return none;
        switch (prompt)
        {
            case TargetsPrompt t:
                return PileOf(id, t.Cards, view) ?? (OnBoard(id, view) ? new PickHome(id, PickHomeKind.Board) : none);

            case PriorityPrompt p:
                if (OnBoard(id, view)) return new PickHome(id, PickHomeKind.Board);
                // Cast or used from your own graveyard / exile: the gold pile and its fan.
                foreach (var zone in new[] { Graveyard, Exile })
                    if (PriorityPile(p, view, zone).Contains(id)) return new PickHome(id, PickHomeKind.Pile, view.You.Id, zone);
                return none;

            case ChoicePrompt c:
                if (HandPick.Applies(c, view.You.Hand.Select(h => h.InstanceId)))
                    return view.You.Hand.Any(h => h.InstanceId == id) ? new PickHome(id, PickHomeKind.Board) : none;
                return PromptSurfaces.For(c) switch
                {
                    // A card row draws each option from its snapshot.
                    PromptSurface.ModalRow => c.Cards.Any(card => card.InstanceId == id) ? new PickHome(id, PickHomeKind.Modal) : none,
                    PromptSurface.ModalList or PromptSurface.ModalPiles => c.Options.Any(o => o.Id == id) ? new PickHome(id, PickHomeKind.Modal) : none,
                    // The zone fan: a pile's card, else what stays clickable on the board beside it.
                    PromptSurface.Fan when c.Options.Any(o => o.Id == id) =>
                        PileOf(id, c.Cards, view) ?? (OnBoard(id, view) ? new PickHome(id, PickHomeKind.Board) : none),
                    _ => none,
                };

            case RevealPrompt r:
                return r.Revealed.Any(c => c.InstanceId == id) ? new PickHome(id, PickHomeKind.Modal) : none;

            case LibraryPickPrompt l:
                return (l.Library.Count > 0 ? l.Library : l.Candidates).Any(c => c.InstanceId == id) ? new PickHome(id, PickHomeKind.Fan) : none;

            default:
                return none;
        }
    }

    /// <summary>The candidates this model homes on the board (a card node, a stack node or a player's
    /// life sphere). The click-driven autoplay (#94) checks each against the real <c>BoardView</c>, so
    /// the board's own drawing and this model cannot drift apart (#102).</summary>
    public static IReadOnlyList<Guid> OnBoardCandidates(PromptModel prompt, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(view);
        return Candidates(prompt).Where(id => HomeOf(id, prompt, view).Kind == PickHomeKind.Board).Distinct().ToList();
    }

    /// <summary>Whether <paramref name="prompt"/> picks cards in the viewer's hand, on the board (a
    /// discard, a choice, a target). Priority is normal play, not a pick.</summary>
    public static bool PicksInHand(PromptModel? prompt, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (prompt is null or PriorityPrompt) return false;
        var hand = view.You.Hand.Select(c => c.InstanceId).ToHashSet();
        return OnBoardCandidates(prompt, view).Any(hand.Contains);
    }

    /// <summary>The candidates with no clickable home: must always be empty (the guard).</summary>
    public static IReadOnlyList<PickHome> Unhomed(PromptModel prompt, MatchView view) =>
        Candidates(prompt).Select(id => HomeOf(id, prompt, view)).Where(h => h.Kind == PickHomeKind.None).ToList();

    /// <summary>The candidates of <paramref name="prompt"/> in <paramref name="ownerId"/>'s
    /// <paramref name="zone"/> pile, in the pile's order: the count on the lit pile and the cards its
    /// fan lights.</summary>
    public static IReadOnlyList<Guid> InPile(PromptModel? prompt, MatchView view, Guid ownerId, string zone)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (prompt == null) return [];
        if (prompt is PriorityPrompt p) return ownerId == view.You.Id ? PriorityPile(p, view, zone) : [];
        var pile = PileCards(view, ownerId, zone);
        var candidates = Candidates(prompt).ToHashSet();
        return pile.Where(c => candidates.Contains(c.InstanceId)
                && HomeOf(c.InstanceId, prompt, view) is { Kind: PickHomeKind.Pile } h && h.OwnerId == ownerId && h.Zone == zone)
            .Select(c => c.InstanceId).ToList();
    }

    /// <summary>The pick prompt has a candidate in some pile (the hint names the lit piles).</summary>
    public static IReadOnlyList<(Guid OwnerId, string Zone, int Count)> LitPiles(PromptModel? prompt, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var lit = new List<(Guid, string, int)>();
        // Yours first, then every other player's in turn order.
        foreach (var owner in view.Others.Prepend(view.You))
            foreach (var zone in new[] { Graveyard, Exile })
                if (InPile(prompt, view, owner.Id, zone).Count is > 0 and var n) lit.Add((owner.Id, zone, n));
        return lit;
    }

    /// <summary>The targets prompt's hint: blue outlines on the board, and the lit piles that hold
    /// more legal targets ("Bot's lit Grave pile"), or the fan showing them now.</summary>
    public static string TargetHint(TargetsPrompt prompt, MatchView view, bool fanOpen = false)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(view);
        var piles = LitPiles(prompt, view);
        if (piles.Count == 0) return "Everything outlined in blue is a legal target.";
        if (fanOpen) return "Everything outlined in blue is a legal target, on the table and in the cards below. The lit pile puts the cards away.";
        var where = PileNames(piles, view);
        var onBoard = Candidates(prompt).Any(id => HomeOf(id, prompt, view).Kind == PickHomeKind.Board);
        return onBoard
            ? $"Everything outlined in blue is a legal target; open the lit {where} for more."
            : $"The legal targets are in the lit {where}: open it to choose.";
    }

    /// <summary>"Bot's Grave pile", "your Grave and Bot's Exile piles".</summary>
    public static string PileNames(IReadOnlyList<(Guid OwnerId, string Zone, int Count)> piles, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(piles);
        ArgumentNullException.ThrowIfNull(view);
        var names = piles.Select(p => (p.OwnerId == view.You.Id ? "your " : $"{view.OtherName(p.OwnerId)}'s ") + (p.Zone == Graveyard ? "Grave" : "Exile")).ToList();
        return names.Count == 1 ? names[0] + " pile" : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] + " piles";
    }

    /// <summary>A card of the board: any player's battlefield or command zone, your hand, a revealed card in another
    /// player's hand (drawn face up), a stack object or a player.</summary>
    private static bool OnBoard(Guid id, MatchView view) =>
        view.Player(id) != null
        || view.Stack.Any(s => s.Id == id)
        || view.Players.Any(p => p.Battlefield.Any(c => c.InstanceId == id))
        || view.Players.Any(p => p.Command.Any(c => c.InstanceId == id))
        || view.Players.Any(p => p.Hand.Any(c => c.InstanceId == id && (p.Id == view.ViewerId || !c.IsHidden)));

    // The pile a candidate's snapshot says it is in (engine #4398: Zone and OwnerId).
    private static PickHome? PileOf(Guid id, IReadOnlyList<CardSnapshotDto> cards, MatchView view) =>
        cards.FirstOrDefault(c => c.InstanceId == id) is { OwnerId: Guid owner } card && ZoneFan.IsPileZone(card.Zone)
            && view.Player(owner) != null
            ? new PickHome(id, PickHomeKind.Pile, owner, card.Zone)
            : null;

    private static IReadOnlyList<CardView> PileCards(MatchView view, Guid ownerId, string zone)
    {
        var player = view.Player(ownerId);
        return player == null ? [] : zone == Graveyard ? player.Graveyard : zone == Exile ? player.Exile : [];
    }

    /// <summary>Cards in your <paramref name="zone"/> the priority prompt lets you do something
    /// with: cast (flashback, from exile, CR 601.2b), play as a land, or use a listed non-mana
    /// ability (engine #3716).</summary>
    private static IReadOnlyList<Guid> PriorityPile(PriorityPrompt prompt, MatchView view, string zone)
    {
        var cards = PileCards(view, view.You.Id, zone);
        return prompt.CastableFrom(zone)
            .Concat(cards.Where(c => prompt.CastableCardIds.Contains(c.InstanceId)
                || prompt.PlayableLandIds.Contains(c.InstanceId)
                || prompt.AbilitiesOf(c.InstanceId).Any(a => a.Kind != "Mana")).Select(c => c.InstanceId))
            .Distinct().ToList();
    }
}
