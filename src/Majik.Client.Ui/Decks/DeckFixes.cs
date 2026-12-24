namespace Majik.Client.Ui.Decks;

/// <summary>
/// The cards of the deck the engine refuses, does not allow in it or does not know, in groups of
/// the engine's own reason. Nothing here judges a card: a row has a problem or it has none.
/// </summary>
public static class DeckFixes
{
    public const string Title = "To fix";

    /// <summary>The groups, the one of most cards first.</summary>
    public static IReadOnlyList<DeckSection> From(IEnumerable<DeckRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.Where(r => r.Problem != null)
            .GroupBy(r => Why(r.Name, r.Problem!), StringComparer.Ordinal)
            .Select(g => new DeckSection(Title, g.Sum(r => r.Count), g.ToList()) { Why = g.Key })
            .OrderByDescending(s => s.Count).ThenBy(s => s.Why, StringComparer.Ordinal)
            .ToList();
    }

    // A reason that begins with its card's name is the same reason for every card it is said of.
    private static string Why(string name, string problem) =>
        problem.StartsWith(name + ": ", StringComparison.Ordinal) ? problem[(name.Length + 2)..] : problem;
}
