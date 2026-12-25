using System.Globalization;
using System.Text;

namespace Majik.Client.Session.Decks;

/// <summary>A deck's name as the screens, the log and the file hold it: one line, not empty, and
/// nothing in it that hides text or turns its direction. A pasted list or a file may say
/// anything.</summary>
public static class DeckName
{
    /// <summary>The name with control characters and runs of space as one space, text direction
    /// marks and broken characters left out, and at most <paramref name="most"/> characters, never
    /// cut inside one. Empty when nothing of it can be seen.</summary>
    public static string Clean(string? name, int most = DeckImport.MaxNameLength)
    {
        var text = new StringBuilder();
        var seen = false;
        foreach (var rune in (name ?? "").EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                if (text.Length > 0 && text[^1] != ' ') text.Append(' ');
                continue;
            }
            if (rune == Rune.ReplacementChar || TurnsText(rune.Value)) continue;
            seen |= Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format;
            text.Append(rune.ToString());
        }
        if (!seen) return "";

        var clean = text.ToString();
        var length = 0;
        while (length < clean.Length)
        {
            var next = StringInfo.GetNextTextElementLength(clean, length);
            if (length + next > most) break;
            length += next;
        }
        return clean[..length].Trim();
    }

    /// <summary>A name the client makes: cut at a word, with an ellipsis, when it is longer than
    /// <paramref name="most"/>.</summary>
    public static string Shorten(string name, int most = DeckImport.MaxNameLength)
    {
        var whole = Clean(name, int.MaxValue);
        if (whole.Length <= most) return whole;
        var cut = Clean(whole, most - 1);
        var space = cut.LastIndexOf(' ');
        if (space > 0 && whole[cut.Length] != ' ') cut = cut[..space];
        return cut.TrimEnd(' ', ',', ':', ';', '-', '/') + "…";
    }

    /// <summary>The name of a deck made for this commander: the front face's (CR 712.6a).</summary>
    public static string ForCommander(string card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return Shorten(card.Split(" // ")[0]);
    }

    // The marks, embeddings, overrides and isolates of the Unicode bidirectional algorithm, and the
    // byte order mark. The joiners stay: letters and emoji need them.
    internal static bool TurnsText(int c) =>
        c is 0x061C or 0x200E or 0x200F or 0xFEFF or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069);
}
