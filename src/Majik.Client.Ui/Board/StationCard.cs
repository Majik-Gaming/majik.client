using System.Text.RegularExpressions;

namespace Majik.Client.Ui.Board;

/// <summary>
/// What a station card (CR 721) prints, for display: the numbers of its station symbols ("2+ | ...") and the one its
/// power and toughness box is beside, the one its reminder names ("artifact creature at 12+") or else its only one.
/// What a permanent with those charge counters has and is comes from the engine; this only says which levels its
/// count has reached (CR 721.2a) and where the printed box belongs.
/// </summary>
public sealed partial class StationCard
{
    private readonly string _text;
    private readonly int[] _symbols;
    private readonly int? _creatureAt;

    private StationCard(string text, int[] symbols)
    {
        _text = text;
        _symbols = symbols;
        _creatureAt = Reminder().Match(text) is { Success: true } named ? int.Parse(named.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            : symbols is [var only] ? only : null;
    }

    /// <summary>Null unless a line of <paramref name="oracleText"/> is the word "Station", reminder apart (CR 702.184).</summary>
    public static StationCard? Of(string? oracleText)
    {
        if (oracleText == null || !oracleText.Contains("Station", StringComparison.Ordinal)) return null;
        if (!oracleText.Split('\n').Any(IsStationLine)) return null;
        var symbols = Symbol().Matches(oracleText).Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        return new StationCard(oracleText, symbols.ToArray());
    }

    /// <summary>"Station", with or without its reminder text.</summary>
    public static bool IsStationLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var paren = line.IndexOf('(', StringComparison.Ordinal);
        return (paren < 0 ? line : line[..paren]).Trim() == "Station";
    }

    /// <summary>Every level in printed order, a tick on each that <paramref name="charge"/> counters reach:
    /// "✓2+ · 12+".</summary>
    public string Levels(int charge) =>
        string.Join(" · ", _symbols.Select(n => (charge >= n ? "✓" : "") + n + "+"));

    /// <summary>The same in words: "Station: 2+ reached, 12+ not reached yet".</summary>
    public string LevelsNote(int charge)
    {
        static string Said(IEnumerable<int> levels, string how) =>
            levels.Any() ? $"{string.Join(" and ", levels.Select(n => n + "+"))} {how}" : "";
        var parts = new[] { Said(_symbols.Where(n => charge >= n), "reached"), Said(_symbols.Where(n => charge < n), "not reached yet") };
        return "Station: " + string.Join(", ", parts.Where(p => p.Length > 0));
    }

    /// <summary>The printed text with the box (<paramref name="box"/>, "3/5") at the head of its symbol's line: off
    /// the battlefield the card has no power or toughness (CR 721.2c), and a text frame has no other place for it.</summary>
    public string WithBox(string? box) =>
        box == null || _creatureAt is not { } at ? _text
            : Regex.Replace(_text, $@"(?m)^{at}\+ \| ", m => $"{m.Value}{box} · ");

    [GeneratedRegex(@"(?m)^(\d{1,2})\+ \|")]
    private static partial Regex Symbol();

    [GeneratedRegex(@"artifact creature at (\d{1,2})\+")]
    private static partial Regex Reminder();
}
