namespace Majik.Client.Session.Decks;

/// <summary>
/// The deck builder's edits (CR 903.5a: the commander is one of the deck's cards). Each returns a
/// new deck value, or the deck itself when nothing changes. None says anything of what is legal:
/// that is the engine's check (<see cref="DeckVerdict"/>).
/// </summary>
public static class DeckEdit
{
    public static SavedDeck Add(SavedDeck deck, string name) => SetCount(deck, name, Copies(deck, name) + 1);

    public static SavedDeck RemoveOne(SavedDeck deck, string name) => SetCount(deck, name, Copies(deck, name) - 1);

    /// <summary>One copy fewer in the sideboard, which the builder only takes from.</summary>
    public static SavedDeck RemoveOneFromSideboard(SavedDeck deck, string name)
    {
        ArgumentNullException.ThrowIfNull(deck);
        var side = deck.Sideboard.ToList();
        var at = side.FindIndex(l => Same(l.Name, name));
        if (at < 0) return deck;
        if (side[at].Count > 1) side[at] = side[at] with { Count = side[at].Count - 1 };
        else side.RemoveAt(at);
        return deck with { Sideboard = side };
    }

    /// <summary>The copies of the card in the main deck.</summary>
    public static int Copies(SavedDeck deck, string name)
    {
        ArgumentNullException.ThrowIfNull(deck);
        return deck.Main.Where(l => Same(l.Name, name)).Sum(l => l.Count);
    }

    /// <summary>That many copies in the main deck; 0 or less removes the line, and with it the
    /// card's commander mark. Never more cards than a saved file holds.</summary>
    public static SavedDeck SetCount(SavedDeck deck, string name, int count)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var copies = Copies(deck, name);
        var room = DeckListParser.MaxCards - (deck.Main.Sum(l => l.Count) - copies);
        count = Math.Max(0, Math.Min(count, room));
        if (count == copies) return deck;

        var main = deck.Main.ToList();
        var at = main.FindIndex(l => Same(l.Name, name));
        if (at >= 0) name = main[at].Name;
        main.RemoveAll(l => Same(l.Name, name));
        if (count > 0) main.Insert(at < 0 ? main.Count : at, new DeckListLine(count, name));
        var commanders = count > 0 ? deck.Commanders : deck.Commanders.Where(c => !Same(c, name)).ToList();
        return deck with { Main = main, Commanders = commanders };
    }

    /// <summary>Make the card the deck's one commander. It is added to the deck when not in it
    /// (from the sideboard when it is there); the old commander stays as a card.</summary>
    public static SavedDeck SetCommander(SavedDeck deck, string name)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (deck.Commanders is [var only] && Same(only, name) && Copies(deck, name) > 0) return deck;

        var side = deck.Sideboard.Where(l => !Same(l.Name, name)).ToList();
        var outside = deck.Sideboard.Where(l => Same(l.Name, name)).Sum(l => l.Count);
        var with = outside > 0 ? deck with { Sideboard = side } : deck;
        with = SetCount(with, name, Math.Max(1, Copies(deck, name) + outside));
        var line = with.Main.FirstOrDefault(l => Same(l.Name, name));
        // A full deck takes no further card, so no mark either.
        return line == null ? deck : with with { Commanders = [line.Name] };
    }

    /// <summary>No commander; the card stays in the deck.</summary>
    public static SavedDeck ClearCommander(SavedDeck deck)
    {
        ArgumentNullException.ThrowIfNull(deck);
        return deck.Commanders.Count == 0 ? deck : deck with { Commanders = [] };
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
