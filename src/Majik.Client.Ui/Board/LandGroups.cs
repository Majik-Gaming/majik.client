using Majik.Client.Presentation.Match;

namespace Majik.Client.Ui.Board;

/// <summary>A pile of identical lands shown as one card with a count (or a single land).</summary>
/// <param name="Members">The lands in the pile, in battlefield order; the first is drawn on top.</param>
public sealed record LandGroup(IReadOnlyList<CardView> Members)
{
    public CardView Top => Members[0];
    public int Count => Members.Count;
}

/// <summary>Groups a row: identical permanents (same name, token status, highlight and tapped state, no
/// counters, nothing attached) stack into one pile, tapped and untapped ones in separate piles;
/// otherwise distinct ones stand alone. Lands group before a row shrinks (#34, round 8).
/// Display only: every land keeps its own instance id.</summary>
public static class LandGroups
{
    public static IReadOnlyList<LandGroup> Group(IEnumerable<CardView> lands)
    {
        ArgumentNullException.ThrowIfNull(lands);
        var groups = new List<List<CardView>>();
        var byKey = new Dictionary<(string Name, bool IsToken, CardHighlight Highlight, bool Tapped), List<CardView>>();
        foreach (var land in lands)
        {
            if (land.Counters.Count > 0 || land.Attached.Count > 0 || land.IsHidden)
            {
                groups.Add([land]);
                continue;
            }
            var key = (land.Name, land.IsToken, land.Highlight, land.Tapped);
            if (byKey.TryGetValue(key, out var pile))
            {
                pile.Add(land);
                continue;
            }
            pile = [land];
            byKey[key] = pile;
            groups.Add(pile);
        }
        return groups.Select(g => new LandGroup(g)).ToList();
    }
}
