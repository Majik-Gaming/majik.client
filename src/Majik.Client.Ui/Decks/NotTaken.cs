using Majik.Client.Session;

namespace Majik.Client.Ui.Decks;

/// <summary>
/// What of a pasted list does not go into the deck, every line and card of it by name: said before
/// the deck is opened or added to, so nothing is lost without the player being told.
/// </summary>
public static class NotTaken
{
    /// <param name="noRoom">The cards the deck has no room for.</param>
    public static IReadOnlyList<ImportSection> From(DeckImportResult result, IReadOnlyList<DeckListLine>? noRoom = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sections = new List<ImportSection>();
        var unread = result.Unreadable.Count;
        if (unread > 0)
            sections.Add(new(unread == 1 ? "1 line was not read" : $"{unread} lines were not read",
                string.Join('\n', result.Unreadable)));
        Cards("Not part of a deck (maybeboard or tokens)", result.LeftOut);
        Cards($"No room, a deck holds {DeckListParser.MaxCards} cards", noRoom ?? []);
        return sections;

        void Cards(string what, IReadOnlyList<DeckListLine> lines)
        {
            var count = lines.Sum(l => l.Count);
            if (count == 0) return;
            sections.Add(new($"{what}: {count} {(count == 1 ? "card" : "cards")}",
                string.Join('\n', lines.Select(l => $"{l.Count} {l.Name}"))));
        }
    }
}
