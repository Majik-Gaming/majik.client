using Majik.Client.Presentation.Match;

namespace Majik.Client.Ui.Board;

/// <summary>A pile of identical permanents shown as one card with a count (or a single permanent).</summary>
/// <param name="Members">The permanents in the pile, in battlefield order; the first is drawn on top.</param>
/// <param name="Chosen">The pile of the members a prompt has picked.</param>
/// <param name="Total">The members of this pile and of its picked (or unpicked) other half.</param>
/// <param name="Key">What makes the members identical; both halves have it.</param>
public sealed record LandGroup(IReadOnlyList<CardView> Members, bool Chosen = false, int Total = 0, string Key = "")
{
    public CardView Top => Members[0];
    public int Count => Members.Count;

    /// <summary>The count drawn on the pile: "×4" for the rest, "3 of 7" for the picked ones.</summary>
    public string Label => Chosen && Total > 1 ? $"{Count} of {Total}" : Count > 1 ? $"×{Count}" : "";

    /// <summary>The members the board draws as cards: the top one and the sliver behind it. The
    /// others have no control of their own until the ones above them leave the pile.</summary>
    public IEnumerable<CardView> Drawn => Members.Take(2);
}

/// <summary>One place in a piled row.</summary>
/// <param name="Pile">The pile drawn there; for an empty place, its other half (which says how wide it is).</param>
/// <param name="Empty">Nothing is drawn: the place is held for the other half of a pile being picked from.</param>
/// <param name="Layers">The cards the place has room for (two or more draws one peeking out).</param>
public sealed record PilePlace(LandGroup Pile, bool Empty, int Layers);

/// <summary>Groups a row: identical permanents stack into one pile; anything that tells two apart
/// (tapped, highlight, what it is now, counters, attachments, what points at it) keeps them apart.
/// A prompt's picks leave the pile for a pile of their own, right of the rest, so the pile's top is
/// always the next member not yet picked and a click on the picked pile gives one back. Lands group
/// before a row shrinks (#34, round 8). Display only: every permanent keeps its own instance id.</summary>
public static class LandGroups
{
    /// <param name="lands">The row's permanents, in battlefield order.</param>
    /// <param name="chosen">Whether the active prompt has picked a permanent.</param>
    /// <param name="mark">What else tells a permanent apart on screen (the stack objects targeting it).</param>
    public static IReadOnlyList<LandGroup> Group(IEnumerable<CardView> lands, Func<Guid, bool>? chosen = null,
        Func<Guid, string?>? mark = null)
    {
        ArgumentNullException.ThrowIfNull(lands);
        var groups = new List<(string Key, List<CardView> Others, List<CardView> Picked)>();
        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var card in lands)
        {
            var alone = card.Counters.Count > 0 || card.Attached.Count > 0 || card.IsHidden;
            var key = alone ? card.InstanceId.ToString() + groups.Count : Key(card, mark?.Invoke(card.InstanceId));
            if (!byKey.TryGetValue(key, out var at))
            {
                byKey[key] = at = groups.Count;
                groups.Add((key, [], []));
            }
            (chosen?.Invoke(card.InstanceId) == true ? groups[at].Picked : groups[at].Others).Add(card);
        }
        var result = new List<LandGroup>();
        foreach (var (key, rest, picked) in groups)
        {
            var total = rest.Count + picked.Count;
            if (rest.Count > 0) result.Add(new LandGroup(rest, false, total, key));
            if (picked.Count > 0) result.Add(new LandGroup(picked, true, total, key));
        }
        return result;
    }

    /// <summary>The places a row's piles take, left to right. A pile <paramref name="holds"/> says is being
    /// picked from takes two, its unpicked half then its picked half, whether or not either is there
    /// yet, each as wide as a pile: picking and giving back move no place.</summary>
    public static IReadOnlyList<PilePlace> Places(IReadOnlyList<LandGroup> piles, Func<LandGroup, bool> holds)
    {
        ArgumentNullException.ThrowIfNull(piles);
        ArgumentNullException.ThrowIfNull(holds);
        var places = new List<PilePlace>();
        for (var i = 0; i < piles.Count; i++)
        {
            var pile = piles[i];
            if (!holds(pile))
            {
                places.Add(new PilePlace(pile, false, pile.Count));
                continue;
            }
            var other = i + 1 < piles.Count && piles[i + 1].Key == pile.Key ? piles[++i] : null;
            var rest = pile.Chosen ? null : pile;
            var picked = pile.Chosen ? pile : other;
            places.Add(new PilePlace(rest ?? pile, rest == null, 2));
            places.Add(new PilePlace(picked ?? pile, picked == null, 2));
        }
        return places;
    }

    /// <summary>The rows of a player's side that pile up: the lands and the half row (#34).
    /// Creatures, planeswalkers and battles are drawn one by one.</summary>
    public static IReadOnlyList<IReadOnlyList<CardView>> PiledRows(PlayerView player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return [player.Lands, player.Others];
    }

    /// <summary>The stack objects targeting each permanent, so a targeted one is not lost in a pile.</summary>
    public static Func<Guid, string?> Targeted(MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var by = view.Stack.SelectMany(s => s.Targets.Select(t => (t.Id, Stack: s.Id)))
            .ToLookup(x => x.Id, x => x.Stack);
        return id => by.Contains(id) ? string.Join(',', by[id]) : null;
    }

    private static string Key(CardView c, string? mark) => string.Join('\u001f',
        c.Name, c.IsToken, c.Highlight, c.Tapped, c.IsCreature && c.SummoningSick, c.Power, c.Toughness,
        c.ProducedManaColors, c.IsCommander, c.IsRevealed, c.NotPlayable, c.Facts, c.ChosenCardName, mark,
        string.Join(',', c.Types), string.Join(',', c.Keywords ?? []), string.Join(',', c.Colors ?? []),
        string.Join(',', c.Abilities.Select(a => $"{a.Kind}:{a.Description}:{a.Text}:{a.Cost}")),
        string.Join(',', c.Activatable.Select(a => a.Kind).Order(StringComparer.Ordinal)));
}
