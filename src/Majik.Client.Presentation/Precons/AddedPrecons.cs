using System.Text.Json;

namespace Majik.Client.Presentation.Precons;

/// <summary>
/// Which saved deck was added from which precon, so that a deck the player has renamed or changed is
/// still known: <c>added.json</c> in the precon cache folder. It is only a memory. A file that cannot
/// be read is empty, and one that cannot be written loses the memory and nothing else.
/// </summary>
public sealed class AddedPrecons(string folder)
{
    private const string File = "added.json";
    private const int MaxEntries = 500;
    private const long MaxBytes = 128 * 1024;

    private readonly string _path = Path.Combine(folder, File);

    /// <summary>The id of the deck added from the precon of this file name, or null.</summary>
    public string? DeckFor(string fileName) => Read().GetValueOrDefault(fileName);

    /// <summary>Every precon remembered and the id of its deck, read once.</summary>
    public IReadOnlyDictionary<string, string> All() => Read();

    public void Remember(string fileName, string deckId)
    {
        var held = Read();
        held[fileName] = deckId;
        var temp = _path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            Directory.CreateDirectory(folder);
            System.IO.File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(
                held.Skip(Math.Max(0, held.Count - MaxEntries)).ToDictionary()));
            System.IO.File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { System.IO.File.Delete(temp); }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException) { }
        }
    }

    private Dictionary<string, string> Read()
    {
        try
        {
            var file = new FileInfo(_path);
            if (file.Exists && file.Length <= MaxBytes
                && JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllBytes(_path)) is { } read)
                return read;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }
        return [];
    }
}
