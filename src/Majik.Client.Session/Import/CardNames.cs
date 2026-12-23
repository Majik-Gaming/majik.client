using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Majik.Client.Session;

/// <summary>
/// The card pool's name for a name a deck list writes (#185): the engine's own lookup first
/// (case, reprint names, a front face), then either face of a split, adventure or two-faced card,
/// "A/B" for "A // B", and accents left off. Lookup only; it says nothing about playing a card.
/// </summary>
internal static partial class CardNames
{
    private sealed record Index(
        Dictionary<string, string> Full, Dictionary<string, string> Front, Dictionary<string, string?> Other);

    private static readonly Lazy<Index> Faces = new(Build);

    /// <summary>The pool's name for <paramref name="written"/>, or null when no card has it.</summary>
    public static string? Resolve(string written)
    {
        var spelled = Slashes().Replace(written, " // ");
        return Lookup(written) ?? (spelled == written ? null : Lookup(spelled));
    }

    private static string? Lookup(string name)
    {
        if (CardPool.Value.GetByName(name) is { } row) return row.Name;
        var key = Fold(name);
        var faces = Faces.Value;
        // A back face two cards share names neither.
        return faces.Full.GetValueOrDefault(key) ?? faces.Front.GetValueOrDefault(key) ?? faces.Other.GetValueOrDefault(key);
    }

    private static Index Build()
    {
        var index = new Index(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        foreach (var row in CardPool.Value.Search(null, implementedOnly: false, int.MaxValue))
        {
            index.Full[Fold(row.Name)] = row.Name;
            var faces = row.Name.Split(" // ");
            if (faces.Length < 2) continue;
            index.Front[Fold(faces[0])] = row.Name;
            foreach (var face in faces.Skip(1))
            {
                var key = Fold(face);
                if (!index.Other.TryAdd(key, row.Name) && index.Other[key] != row.Name) index.Other[key] = null;
            }
        }
        return index;
    }

    /// <summary>Lower case with accents off and "ae" for the ligature: how a name is looked up,
    /// and how the deck builder's search reads names, types and rules text.</summary>
    internal static string Fold(string name)
    {
        var folded = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c is 'Æ' or 'æ') folded.Append("ae");
            else folded.Append(char.ToLowerInvariant(c));
        }
        return folded.ToString();
    }

    [GeneratedRegex(@"\s*/+\s*")]
    private static partial Regex Slashes();
}
