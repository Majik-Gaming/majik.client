using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Client.Session.Decks;

/// <summary>The card types a search can ask for.</summary>
[Flags]
public enum CardTypes
{
    None = 0, Creature = 1, Instant = 2, Sorcery = 4, Artifact = 8, Enchantment = 16, Planeswalker = 32, Land = 64, Battle = 128,
}

/// <summary>What the filters leave. Several of one kind mean any of them; the kinds combine.</summary>
/// <param name="Colours">The colour identity (CR 903.4) must be within these: letters of "WUBRG",
/// and "C", which alone leaves only colourless cards. Empty: any.</param>
/// <param name="ManaValues">Bit n for mana value n (CR 202.3), bit 7 for 7 and more. 0: any.</param>
public sealed record CardFilter(CardTypes Types = CardTypes.None, string Colours = "", int ManaValues = 0, bool Legendary = false)
{
    public const int ManaValueBuckets = 8;

    public bool Any => Types != CardTypes.None || Colours.Length > 0 || ManaValues != 0 || Legendary;

    public bool Takes(IndexedCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (Types != CardTypes.None && (card.Types & Types) == 0) return false;
        if (Legendary && !card.Legendary) return false;
        if (ManaValues != 0 && (ManaValues & (1 << Math.Clamp(card.ManaValue, 0, ManaValueBuckets - 1))) == 0) return false;
        if (Colours.Length == 0) return true;
        foreach (var colour in card.ColorIdentity)
            if (!Colours.Contains(colour, StringComparison.Ordinal)) return false;
        return true;
    }
}

/// <summary>One search of the card pool.</summary>
/// <param name="Text">What was typed: every word must be in the card's name, type line or rules
/// text; words in quotes are one phrase.</param>
/// <param name="Among">Only these names; null for every card.</param>
/// <param name="Except">Without these names (the values are not read).</param>
/// <param name="CommandersOnly">Only cards the engine says may be a commander.</param>
/// <param name="Filter">The filters; null for none.</param>
public sealed record CardQuery(string Text = "", IReadOnlySet<string>? Among = null,
    IReadOnlyDictionary<string, string>? Except = null, bool CommandersOnly = false, CardFilter? Filter = null);

/// <summary>What the index keeps of a card besides its words.</summary>
/// <param name="ColorIdentity">CR 903.4, letters in WUBRG order.</param>
/// <param name="TypeLine">The type line of its first face.</param>
/// <param name="ManaCost">The mana cost of its first face; empty when it has none.</param>
/// <param name="Types">The card types of every face.</param>
/// <param name="Legendary">A face of it is legendary.</param>
public sealed record IndexedCard(string Name, int ManaValue, string ColorIdentity, bool CanBeCommander,
    string TypeLine = "", string ManaCost = "", CardTypes Types = CardTypes.None, bool Legendary = false);

/// <summary>
/// The deck builder's search over the card pool: names, type lines and the rules text of every
/// face, folded as names are looked up (<see cref="CardNames.Fold"/>). Built once, off the main
/// thread; a search reads only this index, so it may run on any thread.
/// </summary>
public sealed partial class CardBrowser
{
    // Text is "name\ntype\nrules text", folded; the name is its first NameLength characters. A
    // phrase holds no line break, so it never runs from one part into the next.
    private sealed record Entry(IndexedCard Card, string Text, int NameLength);

    private static readonly Lazy<Task<CardBrowser>> Index = new(() => Task.Run(() =>
        new CardBrowser(CardPool.Value.Search(null, implementedOnly: false, int.MaxValue))));

    /// <summary>The index over the whole pool; the first call starts building it.</summary>
    public static Task<CardBrowser> Shared => Index.Value;

    private readonly Entry[] _byName;
    private readonly Dictionary<string, IndexedCard> _cards;

    internal CardBrowser(IReadOnlyList<CardEntity> rows)
    {
        _byName = rows.Select(Read)
            .OrderBy(e => e.Text[..e.NameLength], StringComparer.Ordinal)
            .ThenBy(e => e.Card.Name, StringComparer.Ordinal)
            .ToArray();
        _cards = _byName.ToDictionary(e => e.Card.Name, e => e.Card, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The card of this name, or null.</summary>
    public IndexedCard? Find(string name) => _cards.GetValueOrDefault(name);

    /// <summary>The names of the cards that match: first those whose name starts with what was
    /// typed, then those with a word of the name that does, then those whose name holds it or every
    /// word of it, then the rest; by name within each.</summary>
    /// <exception cref="OperationCanceledException">A newer search replaces this one.</exception>
    public IReadOnlyList<string> Search(CardQuery query, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancel.ThrowIfCancellationRequested();
        var words = Words().Matches(CardNames.Fold(query.Text ?? ""))
            .Select(m => m.Groups["phrase"].Success ? m.Groups["phrase"].Value.Trim() : m.Value)
            .Where(w => w.Length > 0)
            .ToArray();
        var typed = string.Join(' ', words);
        // A word typed twice is looked for once: a long paste stays as quick as a short one.
        words = words.Distinct(StringComparer.Ordinal).ToArray();

        var ranks = new List<string>[4];
        for (var i = 0; i < ranks.Length; i++) ranks[i] = new List<string>();
        for (var i = 0; i < _byName.Length; i++)
        {
            if ((i & 1023) == 0) cancel.ThrowIfCancellationRequested();
            var entry = _byName[i];
            var card = entry.Card;
            if (query.CommandersOnly && !card.CanBeCommander) continue;
            if (query.Among != null && !query.Among.Contains(card.Name)) continue;
            if (query.Except != null && query.Except.ContainsKey(card.Name)) continue;
            if (query.Filter != null && !query.Filter.Takes(card)) continue;
            if (!HasAll(entry.Text, words)) continue;
            ranks[Rank(entry.Text.AsSpan(0, entry.NameLength), typed, words)].Add(card.Name);
        }
        return ranks.SelectMany(r => r).ToList();
    }

    private static bool HasAll(ReadOnlySpan<char> text, string[] words)
    {
        foreach (var word in words)
            if (!text.Contains(word, StringComparison.Ordinal)) return false;
        return true;
    }

    private static int Rank(ReadOnlySpan<char> name, string typed, string[] words)
    {
        var at = name.IndexOf(typed, StringComparison.Ordinal);
        if (at == 0) return 0;
        // "fire ice" is the name of Fire // Ice, though not letter for letter.
        if (at < 0) return HasAll(name, words) ? 2 : 3;
        while (at > 0)
        {
            if (!char.IsLetterOrDigit(name[at - 1])) return 1;
            var next = name[(at + 1)..].IndexOf(typed, StringComparison.Ordinal);
            at = next < 0 ? -1 : at + 1 + next;
        }
        return 2;
    }

    private static Entry Read(CardEntity row)
    {
        // A card of several faces keeps its rules text in them only.
        var text = row.Faces.Count > 0 ? string.Join('\n', row.Faces.Select(f => f.OracleText)) : row.OracleText;
        var name = CardNames.Fold(row.Name);
        var identity = new string("WUBRG".Where(c => row.ColorIdentity.Contains(c, StringComparison.Ordinal)).ToArray());
        var typeLine = (row.TypeLine ?? "").Split(" // ")[0];
        var cost = row.ManaCost is { Length: > 0 } whole ? whole.Split(" // ")[0]
            : row.Faces.Count > 0 ? row.Faces[0].ManaCost ?? "" : "";
        var (types, legendary) = TypesOf(row);
        return new Entry(new IndexedCard(row.Name, row.Cmc ?? 0, identity, DeckValidator.CanBeCommander(row), typeLine, cost, types, legendary),
            $"{name}\n{CardNames.Fold($"{row.TypeLine}\n{text}")}", name.Length);
    }

    // The words before the dash of each face's type line (CR 205.1a), never its rules text.
    private static (CardTypes, bool) TypesOf(CardEntity row)
    {
        var types = CardTypes.None;
        var legendary = false;
        foreach (var line in row.Faces.Select(f => f.TypeLine ?? "").Append(row.TypeLine ?? "").SelectMany(l => l.Split(" // ")))
        {
            foreach (var word in line.Split('—')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word == "Legendary") legendary = true;
                else if (Enum.TryParse<CardTypes>(word, out var type)) types |= type;
            }
        }
        return (types, legendary);
    }

    // A quoted run, closed or not, else a run without spaces or quotes.
    [GeneratedRegex("""
        "(?<phrase>[^"]*)"?|[^\s"]+
        """)]
    private static partial Regex Words();
}
