using System.Text;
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

    // A file that is not UTF-8 is unreadable, not read with its letters replaced.
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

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
        if (Held(checkedList) is { } held) return held;
        var deck = Of(Guid.NewGuid().ToString("N"), checkedList.Name, checkedList);
        return Write(deck with { Name = Free(deck.Name, deck.Id) });
    }

    /// <summary>The deck already held with the same format, commanders and cards as the list, under
    /// whatever name, or null: <see cref="Add"/> would give it back and write nothing.</summary>
    public SavedDeck? Held(DeckImportResult checkedList)
    {
        ArgumentNullException.ThrowIfNull(checkedList);
        var deck = Of("", checkedList.Name, checkedList);
        return _decks.Values.FirstOrDefault(d => SameCards(d, deck));
    }

    /// <summary>Keep the commanders marked anew on a saved deck (and the cards as the check moved
    /// them).</summary>
    /// <param name="was">The deck that was checked.</param>
    /// <exception cref="IOException">It could not be written, or its file no longer holds the cards
    /// of <paramref name="was"/>: another run changed them, and they are not written over.</exception>
    public SavedDeck Update(SavedDeck was, DeckImportResult checkedList)
    {
        ArgumentNullException.ThrowIfNull(was);
        var held = Current(was.Id);
        if (!SameCards(held, was)) throw new IOException("Another Majik window changed this deck. Open it again to change it.");
        return Write(Of(held.Id, held.Name, checkedList) with { FormatId = held.FormatId });
    }

    /// <summary>Test seam: how the bytes reach the temporary file.</summary>
    internal Action<Stream, byte[]> Put { get; set; } = static (stream, bytes) => stream.Write(bytes);

    /// <summary>The deck builder's write: any deck, unfinished or empty included. A deck is never
    /// written over what another run wrote: when its file no longer holds
    /// <paramref name="was"/>, or is gone or unreadable, the edit is kept as a new deck with a
    /// number after its name. The returned deck (its id and name may be new) is the
    /// <paramref name="was"/> of the next save.</summary>
    /// <param name="was">The deck as this run last read or saved it; null for a new one, which
    /// always gets a file of its own, whatever id it carries.</param>
    /// <exception cref="ArgumentException">The name is empty.</exception>
    /// <exception cref="IOException">It could not be written, or the next start could not read it.</exception>
    /// <exception cref="UnauthorizedAccessException">It could not be written.</exception>
    public SavedDeck Save(SavedDeck deck, SavedDeck? was)
    {
        ArgumentNullException.ThrowIfNull(deck);
        var name = DeckName.Clean(deck.Name);
        if (name.Length == 0) throw new ArgumentException("A deck needs a name.", nameof(deck));
        if (!Sound(deck.FormatId, deck.Commanders, deck.Main, deck.Sideboard))
            throw new IOException("This deck holds something a saved deck can't, so it was not saved.");
        var id = Guid.NewGuid().ToString("N");
        if (was == null) return Write(deck with { Id = id, Name = Free(name, id) });

        SavedDeck? held;
        try { held = Current(was.Id); }
        catch (IOException) { held = null; }
        if (held == null || !SameCards(held, was)) return Write(deck with { Id = id, Name = Numbered(name, id) });
        // A name given by another run stands unless this edit gave one.
        var wanted = name == was.Name ? held.Name : name;
        return Write(deck with { Id = held.Id, Name = Free(wanted, held.Id) });
    }

    /// <summary>Give a deck another name; one already taken gets a number.</summary>
    /// <exception cref="ArgumentException">The name is empty.</exception>
    /// <exception cref="IOException">It could not be written.</exception>
    public SavedDeck Rename(string id, string name)
    {
        var clean = DeckName.Clean(name);
        if (clean.Length == 0) throw new ArgumentException("A deck needs a name.", nameof(name));
        return Write(Current(id) with { Name = Free(clean, id) });
    }

    /// <summary>A second deck with the same cards, as a file of its own, "name copy". The deck
    /// given is not touched, and need not have its file any more.</summary>
    /// <exception cref="IOException">It could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">It could not be written.</exception>
    public SavedDeck Duplicate(SavedDeck deck)
    {
        ArgumentNullException.ThrowIfNull(deck);
        const string suffix = " copy";
        var id = Guid.NewGuid().ToString("N");
        var name = DeckName.Shorten(deck.Name, MaxNameLength - suffix.Length) + suffix;
        return Write(deck with { Id = id, Name = Free(name, id) });
    }

    // The name, with a number when another deck than this one has it.
    private string Free(string wanted, string id) => Taken(wanted, id) ? Numbered(wanted, id) : wanted;

    // The first of "name 2", "name 3", ... that no other deck has.
    private string Numbered(string wanted, string id)
    {
        for (var n = 2; ; n++)
        {
            var number = $" {n}";
            var name = DeckName.Shorten(wanted, MaxNameLength - number.Length) + number;
            if (!Taken(name, id)) return name;
        }
    }

    private bool Taken(string name, string id) =>
        _decks.Values.Any(d => d.Id != id && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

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
            var text = File.ReadAllText(path, Strict);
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
            var name = DeckName.Clean(read?.Name);
            if (read is not { Version: Version } || name.Length == 0
                || !Sound(read.Format, read.Commanders ?? [], read.Main, read.Sideboard ?? []))
            {
                _problems[id] = new(file, unreadable);
                return;
            }
            _decks[id] = new SavedDeck(id, name, read.Format!,
                read.Commanders ?? [], read.Main!, read.Sideboard ?? []);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException
            or DecoderFallbackException)
        {
            _problems[id] = new(file, unreadable);
        }
    }

    // What a file may hold; read and written by the same rule, so nothing saved is unreadable later.
    private static bool Sound(string? format, IReadOnlyList<string> commanders, IReadOnlyList<DeckListLine>? main,
        IReadOnlyList<DeckListLine>? sideboard) =>
        MatchFormat.Find(format) != null && !commanders.Any(string.IsNullOrWhiteSpace) && Sound(main) && Sound(sideboard);

    private static bool Sound(IReadOnlyList<DeckListLine>? lines) =>
        lines != null && lines.All(l => l is { Count: > 0 and <= DeckListParser.MaxCards } && !string.IsNullOrWhiteSpace(l.Name))
        && lines.Sum(l => (long)l.Count) <= DeckListParser.MaxCards;

    private SavedDeck Write(SavedDeck deck)
    {
        if (_folder != null)
        {
            Directory.CreateDirectory(_folder);
            var path = PathOf(deck.Id);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new DeckFile(Version, deck.Name, deck.FormatId, deck.Commanders, deck.Main, deck.Sideboard), Json);
            // Never a file the next start would not read.
            if (bytes.Length > MaxFileBytes) throw new IOException("This deck is too large to be saved.");
            // A name of its own: another run may be writing the same deck.
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    Put(stream, bytes);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
            }
            catch
            {
                Discard(temporary);
                throw;
            }
        }
        _decks[deck.Id] = deck;
        return deck;
    }

    // A temporary file that can't be removed is no deck and is never read as one.
    private static void Discard(string temporary)
    {
        try { File.Delete(temporary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string PathOf(string id) => Path.Combine(_folder ?? "", id + Extension);

    private static SavedDeck Of(string id, string name, DeckImportResult list) =>
        new(id, name, list.Format.Id, list.Commanders.Select(c => c.Name).ToList(), list.Main.ToList(), list.Sideboard.ToList());

    private static bool SameCards(SavedDeck a, SavedDeck b) =>
        a.FormatId == b.FormatId && Set(a.Commanders.Select(c => new DeckListLine(1, c))).SetEquals(Set(b.Commanders.Select(c => new DeckListLine(1, c))))
        && Set(a.Main).SetEquals(Set(b.Main)) && Set(a.Sideboard).SetEquals(Set(b.Sideboard));

    private static HashSet<DeckListLine> Set(IEnumerable<DeckListLine> lines) => lines.ToHashSet();
}
