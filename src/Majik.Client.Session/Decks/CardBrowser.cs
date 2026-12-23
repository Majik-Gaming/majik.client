using System.Text;
using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Client.Session.Decks;

/// <summary>One search of the card pool.</summary>
/// <param name="Text">What was typed: every word must be in the card's name, type line or rules
/// text; words in quotes are one phrase.</param>
/// <param name="Among">Only these names; null for every card.</param>
/// <param name="Except">Without these names (the values are not read).</param>
/// <param name="CommandersOnly">Only cards the engine says may be a commander.</param>
public sealed record CardQuery(string Text = "", IReadOnlySet<string>? Among = null,
    IReadOnlyDictionary<string, string>? Except = null, bool CommandersOnly = false);

/// <summary>What the index keeps of a card besides its words.</summary>
/// <param name="ColorIdentity">CR 903.4, letters in WUBRG order.</param>
public sealed record IndexedCard(string Name, int ManaValue, string ColorIdentity, bool CanBeCommander);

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
    /// typed, then those with a word of the name that does, then those whose name holds it, then
    /// the rest; by name within each.</summary>
    /// <exception cref="OperationCanceledException">A newer search replaces this one.</exception>
    public IReadOnlyList<string> Search(CardQuery query, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancel.ThrowIfCancellationRequested();
        var words = Words().Matches(CardNames.Fold(Sound(query.Text ?? "")))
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
            if (!HasAll(entry.Text, words)) continue;
            ranks[Rank(entry.Text.AsSpan(0, entry.NameLength), typed)].Add(card.Name);
        }
        return ranks.SelectMany(r => r).ToList();
    }

    // Half a surrogate pair (a paste can end in one) is no text to fold.
    private static string Sound(string typed)
    {
        var sound = new StringBuilder(typed.Length);
        foreach (var rune in typed.EnumerateRunes()) sound.Append(rune.ToString());
        return sound.ToString();
    }

    private static bool HasAll(string text, string[] words)
    {
        foreach (var word in words)
            if (!text.Contains(word, StringComparison.Ordinal)) return false;
        return true;
    }

    private static int Rank(ReadOnlySpan<char> name, string typed)
    {
        var at = name.IndexOf(typed, StringComparison.Ordinal);
        if (at <= 0) return at == 0 ? 0 : 3;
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
        return new Entry(new IndexedCard(row.Name, row.Cmc ?? 0, identity, DeckValidator.CanBeCommander(row)),
            $"{name}\n{CardNames.Fold($"{row.TypeLine}\n{text}")}", name.Length);
    }

    // A quoted run, closed or not, else a run without spaces or quotes.
    [GeneratedRegex("""
        "(?<phrase>[^"]*)"?|[^\s"]+
        """)]
    private static partial Regex Words();
}
