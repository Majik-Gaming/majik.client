using System.Text;
using Majik.Client.Session.Decks;

namespace Majik.Client.Session;

/// <summary>
/// A saved deck as text to paste elsewhere: the <c>Commander</c>, <c>Deck</c> and <c>Sideboard</c>
/// sections <see cref="DeckListParser"/> reads back, plain card names, no set codes. It judges
/// nothing: an unfinished or refused deck is written as it is.
/// </summary>
public static class DeckListWriter
{
    public static string Write(SavedDeck deck)
    {
        ArgumentNullException.ThrowIfNull(deck);
        var commanders = deck.Commanders.ToList();
        var text = new StringBuilder();
        // CR 903.3 — a commander deck says so even with none marked, so the import keeps its kind.
        if (deck.Format.HasCommander)
        {
            text.Append("Commander\n");
            foreach (var name in commanders) Line(text, 1, name);
            text.Append('\n');
        }
        text.Append("Deck\n");
        foreach (var line in deck.Main)
        {
            var marked = commanders.Count(c => string.Equals(c, line.Name, StringComparison.OrdinalIgnoreCase));
            Line(text, line.Count - marked, line.Name);
        }
        if (deck.Sideboard.Count > 0)
        {
            text.Append("\nSideboard\n");
            foreach (var line in deck.Sideboard) Line(text, line.Count, line.Name);
        }
        return text.ToString();
    }

    // The parser takes no more than so many copies on a line.
    private static void Line(StringBuilder text, int count, string name)
    {
        for (; count > 0; count -= DeckListParser.MaxCopiesPerLine)
            text.Append(Math.Min(count, DeckListParser.MaxCopiesPerLine)).Append(' ').Append(name).Append('\n');
    }
}
