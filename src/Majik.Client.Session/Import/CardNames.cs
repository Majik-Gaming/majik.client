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

    /// <summary>Lower case with accents off, "ae" for the ligature and a straight apostrophe for a
    /// curly one: how a name is looked up, and how the deck builder's search reads names, types and
    /// rules text. Takes any text: a paste may hold characters that are none.</summary>
    internal static string Fold(string name)
    {
        var folded = new StringBuilder(name.Length);
        foreach (var c in Decomposed(name))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c is 'Æ' or 'æ') folded.Append("ae");
            else if (c is '\u2018' or '\u2019') folded.Append('\'');
            else folded.Append(char.ToLowerInvariant(c));
        }
        return folded.ToString();
    }

    private static string Decomposed(string text)
    {
        try { return text.Normalize(NormalizationForm.FormD); }
        // Half a surrogate pair (a paste cut inside one) or a code point that is no character.
        catch (ArgumentException)
        {
            var sound = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes())
                if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.OtherNotAssigned) sound.Append(rune.ToString());
            return sound.ToString().Normalize(NormalizationForm.FormD);
        }
    }

    [GeneratedRegex(@"\s*/+\s*")]
    private static partial Regex Slashes();
}
