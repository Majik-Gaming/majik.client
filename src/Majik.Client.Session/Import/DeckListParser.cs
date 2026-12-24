using System.Text.RegularExpressions;
using Majik.Core.Rules;

namespace Majik.Client.Session;

/// <summary>One line of a deck list: how many copies of a card.</summary>
public sealed record DeckListLine(int Count, string Name);

/// <summary>A pasted deck list as it reads, before any name is looked up.</summary>
/// <param name="Name">The deck's name, when the text gives one.</param>
/// <param name="Unreadable">Lines that are neither a card, a heading nor a comment.</param>
/// <param name="Notes">What was read in a way the player should know (cards left out).</param>
/// <param name="HasCommander">The list has a commander section or category.</param>
public sealed record ParsedDeckList(string? Name, IReadOnlyList<DeckListLine> Main, IReadOnlyList<DeckListLine> Sideboard,
    IReadOnlyList<string> Unreadable, IReadOnlyList<string> Notes, bool HasCommander)
{
    /// <summary>The names the list puts in its commander section, as written; they are among
    /// <see cref="Main"/> (CR 903.5a: the commander is one of the deck's cards).</summary>
    public IReadOnlyList<string> Commanders { get; init; } = [];

    /// <summary>The names the list puts in its companion section; they are among
    /// <see cref="Sideboard"/>.</summary>
    public IReadOnlyList<string> Companions { get; init; } = [];

    /// <summary>The cards of a maybeboard or token list, which are no part of the deck.</summary>
    public IReadOnlyList<DeckListLine> LeftOut { get; init; } = [];
}

/// <summary>
/// Reads the common deck list text formats (#185): MTGO <c>.txt</c> ("4 Card Name", a blank line or
/// "Sideboard" before the sideboard), the Moxfield export (set code, collector number, <c>*F*</c>),
/// the Archidekt export ("4x Name (set) 12 [Category] ^label^") and the Arena layout (About, Deck,
/// Companion, Sideboard). Text only: names are not looked up and no card is judged here.
/// </summary>
public static partial class DeckListParser
{
    /// <summary>The longest paste that is read; a deck list is a few thousand characters.</summary>
    public const int MaxLength = 20_000;

    /// <summary>The most cards read from one list, far more than any deck holds.</summary>
    public const int MaxCards = 500;

    internal const int MaxCopiesPerLine = 250;

    internal const string NoSideboardNote = "No sideboard was read. Put a line \"Sideboard\" before the sideboard cards.";

    private enum Section { Main, Sideboard, Maybeboard, Tokens, Commander, Companion, About }

    // Headings that only group the cards of the section they are in.
    private static readonly HashSet<string> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        "creature", "creatures", "instant", "instants", "sorcery", "sorceries", "artifact", "artifacts",
        "enchantment", "enchantments", "planeswalker", "planeswalkers", "land", "lands", "battle", "battles",
        "kindred", "spells", "other", "other spells", "instants and sorceries",
    };

    /// <summary>Read <paramref name="text"/>. Never throws for what it holds.</summary>
    public static ParsedDeckList Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength)
            return new ParsedDeckList(null, [], [], [$"The text is too long to be a deck list (over {MaxLength:N0} characters)."], [], false);

        string? name = null;
        var section = Section.Main;
        var cards = new List<(Section Section, DeckListLine Line, int Block)>();
        var unreadable = new List<string>();
        var total = 0;
        // Blank lines split the cards of the unmarked deck into blocks (the MTGO sideboard rule).
        var block = 0;
        var cardsInBlock = false;
        // A list that marks its parts or groups its cards says nothing with a blank line.
        var marked = false;
        var hasCommander = false;
        // Cards read under the current heading.
        var inSection = 0;

        foreach (var raw in text.TrimStart('﻿').ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Replace('’', '\'').Replace('‘', '\'').Trim();
            if (line.Length == 0)
            {
                if (cardsInBlock) { block++; cardsInBlock = false; }
                // A commander or companion section holds a card or two and ends here.
                if (section == Section.About || (section is Section.Commander or Section.Companion && inSection > 0))
                    section = Section.Main;
                continue;
            }

            var comment = line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('#');
            if (Heading(line.TrimStart('/', '#').Trim()) is var (heading, isGroup))
            {
                if (isGroup)
                {
                    marked = true;
                    // "Creatures" after the commander is the deck again.
                    if (section is Section.Commander or Section.Companion) section = Section.Main;
                }
                else
                {
                    section = heading;
                    inSection = 0;
                    marked |= heading is Section.Main or Section.Sideboard;
                    hasCommander |= heading == Section.Commander;
                }
                continue;
            }
            if (comment) continue;
            if (section == Section.About && line.StartsWith("Name ", StringComparison.OrdinalIgnoreCase))
            {
                name = line[5..].Trim();
                continue;
            }

            var match = CardLine().Match(line);
            if (!match.Success || !int.TryParse(match.Groups["count"].Value, out var count)
                || count is < 1 or > MaxCopiesPerLine || total + count > MaxCards
                || Card(match.Groups["rest"].Value) is not var (card, category))
            {
                unreadable.Add(line);
                continue;
            }

            var where = category ?? (match.Groups["sb"].Success ? Section.Sideboard
                : section == Section.About ? Section.Main : section);
            marked |= where == Section.Sideboard;
            hasCommander |= where == Section.Commander;
            total += count;
            inSection++;
            cards.Add((where, new DeckListLine(count, card), block));
            if (where == Section.Main) cardsInBlock = true;
        }

        var main = cards.Where(c => c.Section is Section.Main or Section.Commander).ToList();
        var side = cards.Where(c => c.Section == Section.Sideboard).Select(c => c.Line).ToList();
        var notes = new List<string>();

        var blocks = marked ? [] : main.Where(c => c.Section == Section.Main).GroupBy(c => c.Block).ToList();
        if (blocks.Count == 2 && blocks[1].Sum(c => c.Line.Count) <= DeckValidator.SideboardMaximum)
        {
            side.AddRange(blocks[1].Select(c => c.Line));
            main.RemoveAll(c => c.Section == Section.Main && c.Block == blocks[1].Key);
        }
        else if (blocks.Count > 1)
        {
            notes.Add(NoSideboardNote);
        }

        // CR 702.139a — a companion is outside the game: in a constructed deck, in the sideboard.
        foreach (var (_, companion, _) in cards.Where(c => c.Section == Section.Companion))
        {
            if (side.Any(s => string.Equals(s.Name, companion.Name, StringComparison.OrdinalIgnoreCase))) continue;
            side.Add(companion);
            notes.Add($"{companion.Name} is listed as the companion and was added to the sideboard.");
        }

        foreach (var (left, label) in new[] { (Section.Maybeboard, "Maybeboard"), (Section.Tokens, "Tokens") })
        {
            var lines = cards.Where(c => c.Section == left).Select(c => c.Line).ToList();
            var count = lines.Sum(l => l.Count);
            if (count > 0) notes.Add($"{label}: {count} {(count == 1 ? "card" : "cards")} left out, not part of the deck: "
                + string.Join(" · ", lines.Select(l => $"{l.Count} {l.Name}")));
        }

        return new ParsedDeckList(name, main.Select(c => c.Line).ToList(), side, unreadable, notes, hasCommander)
        {
            Commanders = cards.Where(c => c.Section == Section.Commander).Select(c => c.Line.Name).ToList(),
            Companions = cards.Where(c => c.Section == Section.Companion).Select(c => c.Line.Name).ToList(),
            LeftOut = cards.Where(c => c.Section is Section.Maybeboard or Section.Tokens).Select(c => c.Line).ToList(),
        };
    }

    // "Sideboard", "SIDEBOARD:", "Creatures (12)": a section, or a group inside one.
    private static (Section Section, bool IsGroup)? Heading(string line)
    {
        var word = HeadingCount().Replace(line, "").TrimEnd(':', ' ').ToLowerInvariant();
        Section? section = word switch
        {
            "deck" or "main" or "mainboard" or "maindeck" or "main deck" => Section.Main,
            "sideboard" or "side board" or "sb" => Section.Sideboard,
            "maybeboard" or "maybe board" or "considering" => Section.Maybeboard,
            "tokens" => Section.Tokens,
            "commander" or "commanders" => Section.Commander,
            "companion" => Section.Companion,
            "about" => Section.About,
            _ => null,
        };
        if (section is { } s) return (s, false);
        return Groups.Contains(word) ? (Section.Main, true) : null;
    }

    // What follows the count: the name, with the exporter's annotations taken off, and the part of
    // the deck an Archidekt category puts the card in.
    private static (string Name, Section? Category)? Card(string rest)
    {
        rest = Label().Replace(rest, " ");
        Section? category = null;
        var noDeck = false;
        foreach (Match tag in Category().Matches(rest))
        {
            foreach (var part in tag.Groups[1].Value.Split(','))
            {
                var word = part.Split('{')[0].Trim().ToLowerInvariant();
                // Archidekt flags its own Sideboard category {noDeck} too ("Sideboard{noDeck}{noPrice}"):
                // the name says where the card goes; the flag alone leaves a card out.
                if (word == "maybeboard") category = Section.Maybeboard;
                else if (word == "sideboard") category ??= Section.Sideboard;
                else if (word == "commander") category ??= Section.Commander;
                else if (part.Contains("{noDeck}", StringComparison.OrdinalIgnoreCase)) noDeck = true;
            }
        }
        if (noDeck) category ??= Section.Maybeboard;
        rest = Category().Replace(rest, " ");
        rest = Finish().Replace(rest, " ").Trim();
        rest = Printing().Replace(rest, "");
        rest = Spaces().Replace(rest, " ").Trim();
        return rest.Length == 0 ? null : (rest, category);
    }

    [GeneratedRegex(@"^(?<sb>SB:\s*)?(?<count>\d+)(?:\s*[xX](?=\s))?\s+(?<rest>\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex CardLine();

    [GeneratedRegex(@"\s*\(\d+\)\s*:?\s*$")]
    private static partial Regex HeadingCount();

    // Archidekt's colour label: ^Have,#37d67a^
    [GeneratedRegex(@"\^[^^]*\^")]
    private static partial Regex Label();

    [GeneratedRegex(@"\[([^\]]*)\]")]
    private static partial Regex Category();

    // Foil, etched: *F*, *E*
    [GeneratedRegex(@"\*[A-Za-z]{1,3}\*")]
    private static partial Regex Finish();

    // "(2X2) 117": a set code (no spaces, unlike a name's own parentheses) and a collector number.
    [GeneratedRegex(@"\s+\([A-Za-z0-9]{2,6}\)(\s+[^\s()]+)?\s*$")]
    private static partial Regex Printing();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
