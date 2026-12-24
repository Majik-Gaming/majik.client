using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Precons;

/// <summary>One Commander deck of MTGJSON's index.</summary>
/// <param name="FileName">What its file is called; it passed <see cref="MtgjsonJson.IsFileName"/>.</param>
/// <param name="Name">The deck's name, cleaned (<see cref="DeckName.Clean"/>).</param>
/// <param name="Code">The set's code, cleaned; empty when the index gives none.</param>
/// <param name="ReleaseDate">Null when the index gives no date.</param>
public sealed record PreconEntry(string FileName, string Name, string Code, DateOnly? ReleaseDate);

/// <summary>MTGJSON's Commander decks, in the order of the file.</summary>
/// <param name="LeftOut">Entries that could not be read and are not among <paramref name="Decks"/>.</param>
public sealed record PreconIndex(IReadOnlyList<PreconEntry> Decks, int LeftOut);

/// <summary>
/// Reads MTGJSON's deck index and deck files. Every byte is a stranger's: depth, counts and lengths
/// are bounded, and what cannot be read is a <see cref="FormatException"/>. No I/O.
/// </summary>
public static partial class MtgjsonJson
{
    /// <summary>The most entries an index may hold.</summary>
    public const int MaxIndexEntries = 20_000;

    private const int MaxDepth = 32;
    private const int MaxTextLength = 200;
    private const int MaxCodeLength = 10;
    private const string CommanderDeck = "Commander Deck";

    /// <summary>Whether <paramref name="fileName"/> may name a deck file, in an address or a path.</summary>
    public static bool IsFileName(string? fileName) =>
        fileName != null && SafeName().IsMatch(fileName) && !DeviceName().IsMatch(fileName);

    /// <summary>The Commander decks of <c>DeckList.json</c>.</summary>
    public static PreconIndex ReadIndex(ReadOnlyMemory<byte> json) => Read(json, root =>
    {
        var data = Member(root, "data", JsonValueKind.Array);
        if (data.GetArrayLength() > MaxIndexEntries) throw new FormatException("The index holds too many decks.");
        var decks = new List<PreconEntry>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var leftOut = 0;
        foreach (var entry in data.EnumerateArray())
        {
            // One bad entry must not lose the whole list.
            try
            {
                var type = Member(entry, "type", JsonValueKind.String).GetString();
                if (type != CommanderDeck) continue;
                var fileName = Member(entry, "fileName", JsonValueKind.String).GetString();
                var name = DeckName.Clean(Member(entry, "name", JsonValueKind.String).GetString(), MaxTextLength);
                if (!IsFileName(fileName) || name.Length == 0 || !names.Add(fileName!))
                {
                    leftOut++;
                    continue;
                }
                var code = DeckName.Clean(OptionalString(entry, "code"), MaxCodeLength);
                DateOnly? released = DateOnly.TryParseExact(OptionalString(entry, "releaseDate"), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
                decks.Add(new PreconEntry(fileName!, name, code, released));
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
                leftOut++;
            }
        }
        return new PreconIndex(decks, leftOut);
    });

    /// <summary>
    /// One deck file as a list to check and save: <c>mainBoard</c> and <c>commander</c> are the deck
    /// (CR 903.5a), one line a card however many printings it has; <c>sideBoard</c> is kept; planes,
    /// schemes, display commanders and tokens are no part of it. One bad card rejects the file, so
    /// that no deck is ever a card short.
    /// </summary>
    public static ParsedDeckList ReadDeck(ReadOnlyMemory<byte> json) => Read(json, root =>
    {
        var data = Member(root, "data", JsonValueKind.Object);
        var entries = 0;
        var copies = 0;
        var commander = Cards(data, "commander", false, ref entries, ref copies);
        var main = Cards(data, "mainBoard", true, ref entries, ref copies);
        var side = Cards(data, "sideBoard", false, ref entries, ref copies);
        if (main.Count + commander.Count == 0) throw new FormatException("The deck holds no card.");
        var name = DeckName.Clean(OptionalString(data, "name"), MaxTextLength);
        return new ParsedDeckList(name.Length == 0 ? null : name, Merge(main.Concat(commander)), Merge(side), [], [], true)
        {
            Commanders = Merge(commander).Select(c => c.Name).ToList(),
        };
    });

    private static T Read<T>(ReadOnlyMemory<byte> json, Func<JsonElement, T> read)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
            return read(document.RootElement);
        }
        // InvalidOperationException: a string holds half a surrogate pair.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new FormatException("The file could not be read.", e);
        }
    }

    private static JsonElement Member(JsonElement of, string name, JsonValueKind kind) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var member) && member.ValueKind == kind
            ? member
            : throw new FormatException($"\"{name}\" is missing or not what it should be.");

    private static string? OptionalString(JsonElement of, string name) =>
        of.TryGetProperty(name, out var member) && member.ValueKind == JsonValueKind.String ? member.GetString() : null;

    private static List<DeckListLine> Cards(JsonElement deck, string board, bool required, ref int entries, ref int copies)
    {
        var lines = new List<DeckListLine>();
        if (!required && !deck.TryGetProperty(board, out _)) return lines;
        foreach (var card in Member(deck, board, JsonValueKind.Array).EnumerateArray())
        {
            if (!Member(card, "count", JsonValueKind.Number).TryGetInt32(out var count)
                || count is < 1 or > DeckListParser.MaxCopiesPerLine)
                throw new FormatException("A card has no usable count.");
            var name = Member(card, "name", JsonValueKind.String).GetString()!;
            if (!IsCardName(name)) throw new FormatException("A card has no usable name.");
            copies += count;
            if (++entries > DeckListParser.MaxCards || copies > DeckListParser.MaxCards)
                throw new FormatException("The deck holds too many cards.");
            lines.Add(new DeckListLine(count, OneName(name)));
        }
        return lines;
    }

    private static bool IsCardName(string name)
    {
        if (name.Length > MaxTextLength || string.IsNullOrWhiteSpace(name)) return false;
        foreach (var rune in name.EnumerateRunes())
            if (rune == Rune.ReplacementChar || Rune.IsControl(rune) || DeckName.TurnsText(rune.Value)
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
        return true;
    }

    // A reversible card is written "X // X"; the card is X.
    private static string OneName(string name)
    {
        var halves = name.Split(" // ");
        return halves.Length == 2 && halves[0] == halves[1] ? halves[0] : name;
    }

    private static List<DeckListLine> Merge(IEnumerable<DeckListLine> lines) =>
        lines.GroupBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DeckListLine(g.Sum(l => l.Count), g.First().Name))
            .ToList();

    // \z, not $: $ also matches before a final line break.
    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,120}\z")]
    private static partial Regex SafeName();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}
