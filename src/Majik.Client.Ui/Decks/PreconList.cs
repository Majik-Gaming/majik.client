using System.Globalization;
using Majik.Client.Session.Decks;
using Majik.Client.Session.Precons;

namespace Majik.Client.Ui.Decks;

/// <summary>A deck known to be ready, by the name and set code MTGJSON's index gives it.</summary>
public sealed record ReadyPrecon(string Name, string Code);

/// <summary>One row of the precon list.</summary>
/// <param name="Ready">The deck is on the list of decks known to be ready
/// (<see cref="PreconList.KnownReady"/>); the check after adding it is what counts.</param>
public sealed record PreconRow(PreconEntry Entry, bool Ready)
{
    /// <summary>"SET · year", with whichever of the two the index gives.</summary>
    public string Set => string.Join(" · ", new[]
    {
        Entry.Code, Entry.ReleaseDate?.Year.ToString(CultureInfo.InvariantCulture) ?? "",
    }.Where(part => part.Length > 0));

    /// <summary>What tells the row from another of the same name.</summary>
    public string Label => Entry.Code.Length == 0 ? Entry.Name : $"{Entry.Name} ({Entry.Code})";

    /// <summary>Every word of the search is in the name, the set code or the year.</summary>
    public bool Matches(string search)
    {
        ArgumentNullException.ThrowIfNull(search);
        var text = $"{Entry.Name} {Set}";
        return search.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Which precon decks are listed, and in what order.</summary>
public static class PreconList
{
    private const string CollectorsEdition = " Collector's Edition";

    /// <summary>The decks of <c>ReadyPrecons.tsv</c>.</summary>
    public static IReadOnlyList<ReadyPrecon> KnownReady { get; } = ReadReady();

    /// <summary>The decks to list: the ready ones first, then the rest, each newest first. A
    /// "Collector's Edition" holds its base deck's cards, so it is left out where that deck is.</summary>
    public static IReadOnlyList<PreconRow> Rows(PreconIndex index, IReadOnlyList<ReadyPrecon> ready)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(ready);
        var names = index.Decks.Select(d => (d.Name, d.Code)).ToHashSet();
        var known = ready.Select(r => (r.Name, r.Code)).ToHashSet();
        return index.Decks
            .Where(d => !d.Name.Contains(CollectorsEdition, StringComparison.Ordinal)
                || !names.Contains((d.Name.Replace(CollectorsEdition, "", StringComparison.Ordinal), d.Code)))
            .Select(d => new PreconRow(d, known.Contains((d.Name, d.Code))))
            .OrderByDescending(r => r.Ready)
            .ThenByDescending(r => r.Entry.ReleaseDate ?? DateOnly.MinValue)
            .ThenBy(r => r.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The player has this precon: the deck added from it is still there, or a deck goes by
    /// its name as a saved deck would hold it, unless it was added from another edition of that name.</summary>
    /// <param name="added">The id of the deck last added from each precon (<c>AddedPrecons.All</c>).</param>
    public static bool InLibrary(PreconEntry entry, IReadOnlyList<SavedDeck> decks, IReadOnlyDictionary<string, string> added)
    {
        ArgumentNullException.ThrowIfNull(added);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(decks);
        var name = DeckName.Shorten(entry.Name);
        var mine = added.GetValueOrDefault(entry.FileName);
        return decks.Any(d => d.Id == mine
            || (string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase) && !added.Values.Contains(d.Id)));
    }

    private static List<ReadyPrecon> ReadReady()
    {
        using var stream = typeof(PreconList).Assembly.GetManifestResourceStream("ReadyPrecons.tsv")
            ?? throw new InvalidOperationException("ReadyPrecons.tsv is not in the assembly.");
        using var reader = new StreamReader(stream);
        var ready = new List<ReadyPrecon>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split('\t');
            if (parts.Length != 2) throw new InvalidOperationException($"ReadyPrecons.tsv: not a name, a tab and a set code: {line}");
            ready.Add(new ReadyPrecon(parts[0], parts[1]));
        }
        return ready;
    }
}
