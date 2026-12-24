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

    /// <summary>Add these lines to the main deck and the sideboard, as far as each holds them
    /// (<see cref="DeckListParser.MaxCards"/>); <c>Left</c> is what did not go in.</summary>
    public static (SavedDeck Deck, IReadOnlyList<DeckListLine> Left) AddList(SavedDeck deck,
        IReadOnlyList<DeckListLine> main, IReadOnlyList<DeckListLine> sideboard)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(sideboard);
        var left = new List<DeckListLine>();
        IReadOnlyList<DeckListLine> Into(IReadOnlyList<DeckListLine> held, IReadOnlyList<DeckListLine> added)
        {
            if (added.Count == 0) return held;
            var lines = held.ToList();
            var room = DeckListParser.MaxCards - lines.Sum(l => l.Count);
            foreach (var line in added)
            {
                var count = Math.Clamp(line.Count, 0, Math.Max(0, room));
                room -= count;
                if (count < line.Count) left.Add(line with { Count = line.Count - count });
                if (count == 0) continue;
                var at = lines.FindIndex(l => Same(l.Name, line.Name));
                if (at < 0) lines.Add(line with { Count = count });
                else lines[at] = lines[at] with { Count = lines[at].Count + count };
            }
            return lines.SequenceEqual(held) ? held : lines;
        }
        var (into, outside) = (Into(deck.Main, main), Into(deck.Sideboard, sideboard));
        return (ReferenceEquals(into, deck.Main) && ReferenceEquals(outside, deck.Sideboard)
            ? deck : deck with { Main = into, Sideboard = outside }, left);
    }

    /// <summary>Every copy of these cards out of the main deck and of those out of the sideboard;
    /// a commander among them is no longer marked.</summary>
    public static SavedDeck Remove(SavedDeck deck, IReadOnlyList<string> main, IReadOnlyList<string> sideboard)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(sideboard);
        bool Out(IReadOnlyList<string> names, string name) => names.Any(n => Same(n, name));
        var held = deck.Main.Where(l => !Out(main, l.Name)).ToList();
        var outside = deck.Sideboard.Where(l => !Out(sideboard, l.Name)).ToList();
        if (held.Count == deck.Main.Count && outside.Count == deck.Sideboard.Count) return deck;
        return deck with
        {
            Main = held,
            Sideboard = outside,
            Commanders = deck.Commanders.Where(c => held.Any(l => Same(l.Name, c))).ToList(),
        };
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

    /// <summary>Make the card one of two commanders (CR 702.124): beside the one the deck has, or in
    /// place of <paramref name="replacing"/>, which stays in the deck as a card. Added to the deck as
    /// <see cref="SetCommander"/> adds one. Whether the two may be a pair is the engine's check.</summary>
    public static SavedDeck SetSecondCommander(SavedDeck deck, string name, string? replacing = null)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (deck.Commanders.Any(c => Same(c, name)) && Copies(deck, name) > 0) return deck;
        var kept = deck.Commanders.Where(c => replacing == null || !Same(c, replacing)).ToList();
        // Never more than two (CR 702.124g).
        if (kept.Count != 1) return deck;
        var with = SetCommander(deck with { Commanders = [] }, name);
        if (with.Commanders is not [var line]) return deck;
        var at = replacing == null ? -1 : deck.Commanders.ToList().FindIndex(c => Same(c, replacing));
        return with with { Commanders = at == 0 ? [line, kept[0]] : [kept[0], line] };
    }

    /// <summary>The one card outside the deck (CR 702.139, 903.11a): put there, or in place of the
    /// one card there. A sideboard holding more than one card (a pasted list) is not dropped: the
    /// deck stays as it is.</summary>
    public static SavedDeck SetCompanion(SavedDeck deck, string name)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (deck.Sideboard.Count > 1 || deck.Sideboard is [{ Count: > 1 }]) return deck;
        if (deck.Sideboard is [var only] && Same(only.Name, name)) return deck;
        return deck with { Sideboard = [new DeckListLine(1, name)] };
    }

    /// <summary>No commander; the card stays in the deck.</summary>
    public static SavedDeck ClearCommander(SavedDeck deck)
    {
        ArgumentNullException.ThrowIfNull(deck);
        return deck.Commanders.Count == 0 ? deck : deck with { Commanders = [] };
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
