namespace Majik.Client.Ui.Board;

/// <summary>
/// The cards a pull request's preview sweep shows, chosen by shape from the whole pool so that new
/// cards with a new extreme are in it without a list to keep: the longest names, rules texts and type
/// lines, the most cost symbols, two-faced cards, a sample of every name length (where a name starts
/// to wrap), and some of them as tokens.
/// </summary>
public static class PreviewSweepSet
{
    private const int PerShape = 60;
    private const int PerNameLength = 6;
    private const int Tokens = 40;

    public static IReadOnlyList<CardFace> Choose(IReadOnlyList<CardFace> pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        var byName = pool.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        // OrderByDescending keeps the name order within a tie.
        IEnumerable<CardFace> Most(IEnumerable<CardFace> cards, Func<CardFace, int> of) => cards.OrderByDescending(of).Take(PerShape);
        var chosen = Most(byName, c => c.Name.Length)
            .Concat(Most(byName, c => c.RulesText.Length))
            .Concat(Most(byName, c => c.TypeLine.Length))
            .Concat(Most(byName, c => c.ManaCost.Count(x => x == '{')))
            .Concat(Most(byName.Where(c => c.Name.Contains(" // ", StringComparison.Ordinal)), c => c.RulesText.Length))
            // Of each length, the longest rules texts: the tallest frames, which are drawn smallest.
            .Concat(byName.GroupBy(c => c.Name.Length).SelectMany(g => g.OrderByDescending(c => c.RulesText.Length).Take(PerNameLength)))
            .DistinctBy(c => c.Name)
            .ToList();
        var tokens = byName.Where(c => c.IsCreature).OrderByDescending(c => c.Name.Length).Take(Tokens)
            .Select(c => c with { IsToken = true });
        return [.. chosen, .. tokens];
    }
}
