using System.Text.Encodings.Web;
using System.Text.Json;

namespace Majik.Client.Session.Decks;

/// <summary>A deck the player keeps: its format, name, commanders and cards, and nothing of how it
/// was made (an import, later the deck builder). It is not a deck a game is dealt: only
/// <see cref="DeckImport.Check(SavedDeck, MatchFormat, int, IReadOnlyList{string}?)"/> makes one of
/// those.</summary>
/// <param name="Id">The file's name, without its ending.</param>
/// <param name="FormatId">The format it was saved in (<see cref="MatchFormat.Id"/>).</param>
/// <param name="Commanders">The marked commander or pair, each also in <paramref name="Main"/>.</param>
public sealed record SavedDeck(string Id, string Name, string FormatId, IReadOnlyList<string> Commanders,
    IReadOnlyList<DeckListLine> Main, IReadOnlyList<DeckListLine> Sideboard)
{
    public MatchFormat Format => MatchFormat.Find(FormatId) ?? MatchFormat.Modern;
}

/// <summary>A deck file the client could not take; it is never written over or removed.</summary>
public sealed record DeckFileProblem(string File, string Why);

/// <summary>
/// The player's decks on this computer: one JSON file each in one folder, with a version number.
/// A file is written whole (to a temporary file beside it, then renamed over it) or not at all. A
/// file that cannot be read, or was written by a newer version, is listed in <see cref="Problems"/>
/// and left byte for byte as it is. Not thread safe: one owner, the screen.
/// </summary>
public sealed class DeckLibrary
{
    /// <summary>The version of the file format written here.</summary>
    public const int Version = 1;

    /// <summary>The longest name a deck may have.</summary>
    public const int MaxNameLength = DeckImport.MaxNameLength;

    private const string Extension = ".json";
    private const long MaxFileBytes = 256 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // The file as written. Every part is nullable: a file is judged, not trusted.
    private sealed record DeckFile(int Version, string? Name, string? Format, IReadOnlyList<string>? Commanders,
        IReadOnlyList<DeckListLine>? Main, IReadOnlyList<DeckListLine>? Sideboard);

    private readonly string? _folder;
    private readonly Dictionary<string, SavedDeck> _decks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeckFileProblem> _problems = new(StringComparer.Ordinal);

    /// <param name="folder">Where the decks are kept; null holds them in memory for this run only
    /// (automated runs, which must never touch the player's own).</param>
    public DeckLibrary(string? folder)
    {
        _folder = folder;
        if (folder == null) return;
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var path in Directory.EnumerateFiles(folder, "*" + Extension))
                Load(Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _problems[""] = new DeckFileProblem(folder, "The folder of saved decks could not be read: " + ex.Message);
        }
    }

    /// <summary>Every deck read, by name.</summary>
    public IReadOnlyList<SavedDeck> Decks => _decks.Values
        .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();

    public IReadOnlyList<DeckFileProblem> Problems => _problems.Values.OrderBy(p => p.File, StringComparer.Ordinal).ToList();

    public SavedDeck? Find(string? id) => id != null && _decks.TryGetValue(id, out var deck) ? deck : null;

    /// <summary>Keep a checked list. One with the same format, commanders and cards as a deck
    /// already held is that deck; a name already taken gets a number.</summary>
    /// <exception cref="ArgumentException">The list may not be kept (<see cref="DeckImportResult.CanKeep"/>).</exception>
    /// <exception cref="IOException">It could not be written.</exception>
    public SavedDeck Add(DeckImportResult checkedList)
    {
        ArgumentNullException.ThrowIfNull(checkedList);
        if (!checkedList.CanKeep) throw new ArgumentException("This list cannot be kept.", nameof(checkedList));
        var deck = Of(Guid.NewGuid().ToString("N"), checkedList.Name, checkedList);
        if (_decks.Values.FirstOrDefault(d => SameCards(d, deck)) is { } held) return held;
        var name = deck.Name;
        for (var n = 2; _decks.Values.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            var number = $" {n}";
            name = deck.Name[..Math.Min(deck.Name.Length, MaxNameLength - number.Length)].TrimEnd() + number;
        }
        return Write(deck with { Name = name });
    }

    /// <summary>Keep the commanders marked anew on a saved deck (and the cards as the check moved
    /// them).</summary>
    public SavedDeck Update(string id, DeckImportResult checkedList)
    {
        var held = Current(id);
        return Write(Of(id, held.Name, checkedList) with { FormatId = held.FormatId });
    }

    /// <exception cref="ArgumentException">The name is empty.</exception>
    /// <exception cref="IOException">It could not be written.</exception>
    public SavedDeck Rename(string id, string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new ArgumentException("A deck needs a name.", nameof(name));
        return Write(Current(id) with { Name = trimmed[..Math.Min(trimmed.Length, MaxNameLength)].TrimEnd() });
    }

    public void Delete(string id)
    {
        Current(id);
        if (_folder != null) File.Delete(PathOf(id));
        _decks.Remove(id);
    }

    // The deck as its file holds it now: another run may have changed it since it was read, and one
    // that cannot be read any more is never written over.
    private SavedDeck Current(string id)
    {
        if (_folder != null)
        {
            _decks.Remove(id);
            _problems.Remove(id);
            Load(id);
        }
        return Find(id) ?? throw new IOException(_problems.TryGetValue(id, out var problem)
            ? problem.Why : "The saved deck is not there any more.");
    }

    private void Load(string id)
    {
        var path = PathOf(id);
        var file = Path.GetFileName(path);
        const string unreadable = "This saved deck could not be read. The file is left as it is.";
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return;
            if (info.Length > MaxFileBytes) { _problems[id] = new(file, unreadable); return; }
            var text = File.ReadAllText(path);
            // The version first: a newer format may not read as this one at all.
            using (var document = JsonDocument.Parse(text))
            {
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("version", out var v) && v.TryGetInt32(out var version) && version > Version)
                {
                    _problems[id] = new(file, $"This deck was saved by a newer version of Majik (format {version}). The file is left as it is.");
                    return;
                }
            }
            var read = JsonSerializer.Deserialize<DeckFile>(text, Json);
            if (read is not { Version: Version } || string.IsNullOrWhiteSpace(read.Name) || MatchFormat.Find(read.Format ?? "") == null
                || !Sound(read.Main) || read.Main!.Count == 0 || !Sound(read.Sideboard ?? [])
                || (read.Commanders ?? []).Any(string.IsNullOrWhiteSpace))
            {
                _problems[id] = new(file, unreadable);
                return;
            }
            _decks[id] = new SavedDeck(id, read.Name.Trim()[..Math.Min(read.Name.Trim().Length, MaxNameLength)], read.Format!,
                read.Commanders ?? [], read.Main, read.Sideboard ?? []);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _problems[id] = new(file, unreadable);
        }
    }

    private static bool Sound(IReadOnlyList<DeckListLine>? lines) =>
        lines != null && lines.All(l => l is { Count: > 0 and <= DeckListParser.MaxCards } && !string.IsNullOrWhiteSpace(l.Name))
        && lines.Sum(l => (long)l.Count) <= DeckListParser.MaxCards;

    private SavedDeck Write(SavedDeck deck)
    {
        if (_folder != null)
        {
            Directory.CreateDirectory(_folder);
            var path = PathOf(deck.Id);
            var temporary = path + ".tmp";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new DeckFile(Version, deck.Name, deck.FormatId, deck.Commanders, deck.Main, deck.Sideboard), Json);
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        _decks[deck.Id] = deck;
        return deck;
    }

    private string PathOf(string id) => Path.Combine(_folder ?? "", id + Extension);

    private static SavedDeck Of(string id, string name, DeckImportResult list) =>
        new(id, name, list.Format.Id, list.Commanders.Select(c => c.Name).ToList(), list.Main.ToList(), list.Sideboard.ToList());

    private static bool SameCards(SavedDeck a, SavedDeck b) =>
        a.FormatId == b.FormatId && Set(a.Commanders.Select(c => new DeckListLine(1, c))).SetEquals(Set(b.Commanders.Select(c => new DeckListLine(1, c))))
        && Set(a.Main).SetEquals(Set(b.Main)) && Set(a.Sideboard).SetEquals(Set(b.Sideboard));

    private static HashSet<DeckListLine> Set(IEnumerable<DeckListLine> lines) => lines.ToHashSet();
}
