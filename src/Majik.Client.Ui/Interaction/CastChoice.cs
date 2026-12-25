using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>
/// What clicking a castable card does (CR 601.2b: the player announces how they cast it). Read
/// only from the engine's cast options: one way casts at once unless it can spend a permanent.
/// Otherwise ask, with the engine's labels in the engine's order. No option listed (an older engine)
/// casts from hand for the printed cost. Not rules logic.
/// </summary>
public abstract record CastChoice
{
    private CastChoice() { }

    /// <summary>Cast now; <see cref="OptionId"/> is null when the engine listed no option.</summary>
    public sealed record Direct(string? OptionId) : CastChoice;

    /// <summary>Ask which way: one row per option.</summary>
    public sealed record Ask(IReadOnlyList<CastOptionDto> Options) : CastChoice;

    public static CastChoice For(PriorityPrompt prompt, Guid cardInstanceId)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var options = prompt.OptionsFor(cardInstanceId);
        return options.Count switch
        {
            0 => new Direct(null),
            1 when !options[0].SpendsOtherPermanents => new Direct(options[0].Id),
            _ => new Ask(options),
        };
    }

    /// <summary>A menu row: the engine's label, then its mana cost (as pips) when the label shows
    /// no cost and there is one to pay ("Cast Force of Negation  {1}{U}{U}"; "Flashback — {2}{R}"
    /// and "Exile Opt from your hand rather than ..." stay as they are).</summary>
    public static string RowText(CastOptionDto option)
    {
        ArgumentNullException.ThrowIfNull(option);
        // The option's cost is the true total (engine #3833: taxes, reductions and minimums,
        // CR 601.2f); a label that names the printed cost ("Evoke Solitude for {R/W}{R/W}") gets
        // the total beside it when the two differ.
        var cost = option.ManaCost;
        if (cost.Length == 0 || cost == "{0}" || option.Label.Contains(cost, StringComparison.Ordinal)) return option.Label;
        return option.Label.Contains('{', StringComparison.Ordinal) ? $"{option.Label}  (total {cost})" : $"{option.Label}  {cost}";
    }

    /// <summary>The castable cards a zone pile offers (graveyard or exile), for its glow and count.</summary>
    public static int CountFrom(PriorityPrompt? prompt, string zone) => prompt?.CastableFrom(zone).Count ?? 0;
}
