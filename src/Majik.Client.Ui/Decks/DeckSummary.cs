using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Decks;

namespace Majik.Client.Ui.Decks;

/// <summary>One line of a deck list: a card name and how many copies.</summary>
public sealed record DeckEntry(int Count, string Name, string TypeLine, string ManaCost)
{
    /// <summary>Printed colour identity letters ("RW"); empty when unknown or colourless.</summary>
    public string ColorIdentity { get; init; } = "";

    /// <summary>The card data's mana value (CR 202.3).</summary>
    public int ManaValue { get; init; }

    // Out of play only the front face counts (CR 712.6a): a spell with a land on its back is no land.
    private string FrontType => TypeLine.Split(" // ")[0];

    public bool IsLand => FrontType.Contains("Land", StringComparison.Ordinal);
    public bool IsCreature => FrontType.Contains("Creature", StringComparison.Ordinal);
}

/// <summary>What the deck-select screen reads from a built-in deck's list and the printed card
/// text: counts, colours and mana curve (the archetype and description are
/// <see cref="DeckProfiles"/>, written by hand).</summary>
/// <param name="Colours">The colours of mana its spells ask for (WUBRG order): the tile's pips.</param>
/// <param name="Curve">Nonland cards by mana value: 0, 1, 2, 3, 4, 5, 6 and more.</param>
public sealed record DeckSummary(string Name, int CardCount, int Lands, int Creatures, int Others,
    string Colours, IReadOnlyList<DeckEntry> Entries)
{
    /// <summary>Buckets of <see cref="Curve"/>: mana value 0 to 5, then 6 and more.</summary>
    public const int CurveBuckets = 7;

    public IReadOnlyList<int> Curve { get; init; } = new int[CurveBuckets];

    /// <summary>The curve's bucket for a mana value.</summary>
    public static int Bucket(int manaValue) => Math.Clamp(manaValue, 0, CurveBuckets - 1);

    /// <summary>"60 cards · 20 lands · 16 creatures · 24 other".</summary>
    public string CountsLine => $"{CardCount} cards · {Lands} lands · {Creatures} creatures · {Others} other";

    /// <summary>Summarise <paramref name="cardNames"/> (one entry per copy). Unknown names count
    /// as "other" with an empty type line.</summary>
    public static DeckSummary From(string deckName, IReadOnlyList<string> cardNames, ICardInfoService cards)
    {
        ArgumentNullException.ThrowIfNull(cardNames);
        ArgumentNullException.ThrowIfNull(cards);
        var entries = cardNames
            .GroupBy(n => n, StringComparer.Ordinal)
            .Select(g =>
            {
                var info = cards.Get(g.Key);
                return new DeckEntry(g.Count(), g.Key, info?.TypeLine ?? "", info?.ManaCost ?? "")
                {
                    ColorIdentity = info?.ColorIdentity ?? "",
                    ManaValue = info?.ManaValue ?? 0,
                };
            })
            // Creatures, then other spells, then lands; most copies first, then by name.
            .OrderBy(e => e.IsLand ? 2 : e.IsCreature ? 0 : 1)
            .ThenByDescending(e => e.Count)
            .ThenBy(e => e.Name, StringComparer.Ordinal)
            .ToList();
        var lands = entries.Where(e => e.IsLand).Sum(e => e.Count);
        var creatures = entries.Where(e => !e.IsLand && e.IsCreature).Sum(e => e.Count);
        var curve = new int[CurveBuckets];
        foreach (var e in entries.Where(e => !e.IsLand && e.TypeLine.Length > 0))
            curve[Bucket(e.ManaValue)] += e.Count;
        // The colours of mana its spells ask for. Lands are left out (a dual land is not a colour
        // the deck plays) and so are hybrid and Phyrexian symbols, which can be paid another way
        // (Mutagenic Growth in a red deck), unless they are all the deck has.
        var costs = entries.Where(e => !e.IsLand).Select(e => e.ManaCost).ToList();
        var plain = PlainColoursOf(costs);
        var colours = plain.Length > 0 ? plain : ColoursOf(costs);
        return new DeckSummary(deckName, cardNames.Count, lands, creatures, cardNames.Count - lands - creatures,
            colours, entries) { Curve = curve };
    }

    /// <summary>The colours named by plain one-colour symbols ({R}, not {R/G} or {G/P}), WUBRG order.</summary>
    public static string PlainColoursOf(IEnumerable<string> costs)
    {
        var seen = new HashSet<char>();
        foreach (var cost in costs)
            foreach (var symbol in cost.Split('{', StringSplitOptions.RemoveEmptyEntries))
                if (symbol.TrimEnd('}', ' ', '/') is { Length: 1 } one && "WUBRG".Contains(one[0])) seen.Add(one[0]);
        return new string("WUBRG".Where(seen.Contains).ToArray());
    }

    /// <summary>The colours named by mana symbols in <paramref name="costs"/>, in WUBRG order
    /// (hybrid and Phyrexian symbols count for each colour they name).</summary>
    public static string ColoursOf(IEnumerable<string> costs)
    {
        var seen = new HashSet<char>();
        foreach (var cost in costs)
        {
            var inSymbol = false;
            foreach (var ch in cost)
            {
                if (ch == '{') inSymbol = true;
                else if (ch == '}') inSymbol = false;
                else if (inSymbol && "WUBRG".Contains(ch)) seen.Add(ch);
            }
        }
        return new string("WUBRG".Where(seen.Contains).ToArray());
    }
}

/// <summary>Which deck tiles the deck-select screen shows for a filter chip and a search.</summary>
public static class DeckFilter
{
    /// <summary>A deck shows when it has the chip's archetype (any, for "All" = null) and the
    /// search text is in its name, its description or a key card's name.</summary>
    public static bool Matches(string label, DeckProfile? profile, DeckArchetype? chip, string search)
    {
        if (chip is { } a && profile?.Archetype != a) return false;
        var text = search.Trim();
        if (text.Length == 0) return true;
        bool Has(string s) => s.Contains(text, StringComparison.OrdinalIgnoreCase);
        return Has(label) || (profile != null && (Has(profile.Deck) || Has(profile.Description) || profile.KeyCards.Any(Has)));
    }
}
