using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>
/// Words for picking mana sources by hand (CR 601.2g-h): what each chosen source can make, set
/// against the cost the engine reports, so the player can see when the cost is covered. The
/// client judges nothing here: it lists the colours each source's mana abilities can make
/// (<c>ProducedManaColors</c>, WUBRG then C) and the engine's remaining cost, and the engine
/// decides at payment.
/// </summary>
public static class ManaPick
{
    /// <summary>Whether to send the engine's proposal without asking. An unknown best leaves the
    /// decision with the player, as does a count without a printed threshold.</summary>
    public static bool PaysImmediately(PayManaPrompt prompt, bool enabled, bool scripted)
    {
        if (!enabled || scripted || !prompt.CanAutoPay || prompt.PhyrexianPips.Count > 0) return false;
        if (prompt.Preference is not { } preference) return true;
        if (preference.Best is not int best || preference is { AtLeast: null, AtMost: null }) return false;

        var (min, max) = (preference.AtLeast ?? int.MinValue, preference.AtMost ?? int.MaxValue);
        return best < min || best > max
            || preference.Proposed is int proposed && proposed >= min && proposed <= max;
    }

    /// <summary>The hint when the floating mana covers the cost and no source is offered.</summary>
    public static string FloatingPaysHint(bool canCancel) =>
        canCancel ? "Your floating mana pays this. To tap other sources first, cancel the cast." : "Your floating mana pays this.";

    /// <summary>What the spell counts and what the automatic proposal gives (CR 601.2h).
    /// The proposal's count stays the same when the player picks sources.</summary>
    public static string? PreferenceLine(PaymentPreferenceDto? preference)
    {
        if (preference is not { } p) return null;
        var color = p.Color switch
        {
            "White" => "{W}", "Blue" => "{U}", "Black" => "{B}", "Red" => "{R}",
            "Green" => "{G}", "Colorless" => "{C}", _ => "mana of the named color",
        };
        string Amount(int n) => p.Measure switch
        {
            "Colors" => n == 1 ? "one color" : $"{n} colors",
            "OfColor" => $"{n} {color}",
            "MostOfAColor" => $"{n} mana of one color",
            "Treasure" => $"{n} mana from Treasures",
            "Amounts" => n == 1 ? "one mana amount" : $"{n} mana amounts",
            _ => $"{n}",
        };
        var rule = p switch
        {
            { AtMost: int maximum } => $"At most {Amount(maximum)}.",
            { AtLeast: int minimum } => $"Needs {Amount(minimum)}.",
            { Measure: "Colors" } => "Counts the colors of mana you spend.",
            { Measure: "OfColor" } => $"Counts the {color} you spend.",
            { Measure: "MostOfAColor" } => "Counts the most mana you spend of any one color.",
            { Measure: "Treasure" } => "Counts the mana you spend from Treasures.",
            { Measure: "Amounts", Amounts.Count: > 0 } => $"Counts mana amounts you meet ({string.Join(", ", p.Amounts)}).",
            { Measure: "Amounts" } => "Counts the mana amounts you meet.",
            _ => null,
        };
        if (rule is null || p.Proposed is not int count) return rule;
        return p switch
        {
            { AtMost: not null } => $"{rule} Automatic payment spends {count}.",
            { AtLeast: int minimum } when count < minimum => $"{rule} Automatic payment gives {count} of {minimum}.",
            _ => $"{rule} Automatic payment gives {count}.",
        };
    }

    /// <summary>"{R}" for a source that makes one colour; "{W}/{U}/{B}/{R}/{G}" for one that
    /// makes any of several (one of them per activation).</summary>
    public static string Symbols(string producedColors) =>
        string.IsNullOrEmpty(producedColors) ? "" : string.Join("/", producedColors.Select(c => $"{{{c}}}"));

    /// <summary>The cluster's info line while sources are picked: "Chosen 2: Mountain {R},
    /// Treasure {W}/{U}/{B}/{R}/{G} · cost {1}{G}". Null with nothing chosen.</summary>
    public static string? ChosenLine(IReadOnlyList<(string Name, string ProducedColors)> chosen, string? remainingCost)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        if (chosen.Count == 0) return null;
        var sources = Counted(chosen.Select(c => $"{c.Name} {Symbols(c.ProducedColors)}".TrimEnd()));
        return $"Chosen {chosen.Count}: {sources}" + (string.IsNullOrEmpty(remainingCost) ? "" : $"  ·  cost {remainingCost}");
    }

    /// <summary>A list of picks with identical ones counted ("5× Treasure, Forest"), so picking many
    /// tokens does not fill the column.</summary>
    public static string Counted(IEnumerable<string> picks) =>
        string.Join(", ", picks.GroupBy(p => p).Select(g => g.Count() > 1 ? $"{g.Count()}× {g.Key}" : g.Key));

    /// <summary>Why there is no automatic payment, in the engine's terms only. The mana prompt
    /// carries no reason today (<c>ManaPaymentViewDto.AutoPayAvailable</c> false), so the line
    /// names the two cases the engine refuses (paying would spend a source you would lose, such as
    /// a sacrificed token, or mana restricted in what it may pay for) and never guesses which
    /// source it is. A reason the engine sends replaces that sentence.</summary>
    public static string NoAutoPayHint(string? engineReason, bool canCancel) =>
        (string.IsNullOrWhiteSpace(engineReason)
            ? "Paying this needs a source you would lose or restricted mana: choose the sources"
            : $"{engineReason.TrimEnd('.', ' ')}: choose the sources")
        + " (click, or Enter / Space on one), then pay."
        + (canCancel ? " Esc cancels." : "");
}
