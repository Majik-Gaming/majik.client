using System.Text.RegularExpressions;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>One thing the priority prompt lets you do with a card: play it as a land, cast it one
/// way (CR 601.2b), or activate one of its abilities (CR 602; from the hand or a graveyard too,
/// engine #3716: cycling, channel). <see cref="Tag"/> names the row for the UI driver
/// (<c>land</c>, <c>cast:&lt;option id&gt;</c>, <c>ability:&lt;ability id&gt;</c>).
/// <see cref="SpendsOther"/>: an ability whose cost can take a permanent (ninjutsu, CR 702.49a).</summary>
public sealed record CardAction(string Text, string Tag, GameCommand Command, bool SpendsOther = false);

/// <summary>
/// What clicking a card in your hand or graveyard offers, read only from the priority prompt's
/// lists: the land it may be played as, each listed cast option, and each listed ability of that
/// card. One action happens at once, unless it is an ability whose cost takes a permanent; that one, and several, open the "How do you cast it?" sheet with the rows in
/// this order. Not rules logic: the engine listed every row (Majik-Gaming-LLC/majik#3740: an
/// <c>ActivateAbilityCommand</c> in the expected kinds with no ability listed offers nothing).
/// </summary>
public static class CardActions
{
    public static IReadOnlyList<CardAction> For(PriorityPrompt prompt, CardView card, string? oracleText, string zone = "Hand")
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(card);
        var rows = new List<CardAction>();
        var id = card.InstanceId;
        if (prompt.PlayableLandIds.Contains(id))
            rows.Add(new CardAction($"Play {card.Name}", "land", Intents.PlayLand(id)));
        if (prompt.CastableCardIds.Contains(id))
        {
            var options = prompt.OptionsFor(id);
            if (options.Count == 0)
                rows.Add(new CardAction(card.ManaCost.Length > 0 ? $"Cast {card.Name}  {card.ManaCost}" : $"Cast {card.Name}", "cast:", Intents.Cast(id)));
            foreach (var o in options)
                rows.Add(new CardAction(CastChoice.RowText(o), $"cast:{o.Id}", Intents.Cast(id, o.Id)));
        }
        var abilities = prompt.AbilitiesOf(id).Where(a => a.Kind != "Mana").ToList();
        foreach (var a in abilities)
            rows.Add(new CardAction(AbilityText.For(card, a, oracleText, zone, abilities), $"ability:{a.AbilityId}|", Intents.Activate(a),
                // An ability the snapshot does not name has an unknown cost, so it is asked first.
                card.Abilities.FirstOrDefault(d => d.Id == a.AbilityId)?.SpendsOtherPermanents ?? true));
        return rows;
    }

    /// <summary>The click happens at once, no sheet: one thing to do, and it spends no permanent.</summary>
    public static bool ActsAtOnce(IReadOnlyList<CardAction> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.Count == 1 && !rows[0].SpendsOther;
    }

    /// <summary>The sheet's heading and question: casting only, or anything else too.</summary>
    public static (string Title, string Question) Sheet(string cardName, IReadOnlyList<CardAction> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.All(r => r.Tag.StartsWith("cast:", StringComparison.Ordinal))
            ? ("Cast " + cardName, "How do you cast it?")
            : (cardName, "What do you do with it?");
    }
}

/// <summary>
/// A readable label for an activated ability. The engine's snapshot names an activated ability by
/// its type ("ActivatedAbility"), so the label comes from the card's printed text: the activated
/// lines for the zone the card is in (hand: cycling, channel, "Discard this card:"; graveyard:
/// "from your graveyard", unearth...; battlefield: the rest), cut to the cost and the first sentence.
/// Display only.
/// </summary>
public static class AbilityText
{
    private static readonly Regex Reminder = new(@"\s*\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex KeywordCost = new(
        @"^(?:(?:[A-Z][a-z]*\s)?[a-z]*cycling|[A-Z][a-z]*cycling|Cycling|Equip|Unearth|Ninjutsu|Embalm|Eternalize|Scavenge|Transmute|Forecast|Reinforce|Bloodrush|Outlast|Level up|Crew|Fortify|Reconfigure|Boast|Encore|Craft)\b",
        RegexOptions.Compiled);
    private static readonly string[] GraveyardKeywords = ["Unearth", "Embalm", "Eternalize", "Scavenge", "Encore"];

    public static string For(CardView card, AbilityRefDto ability, string? oracleText, string zone,
        IReadOnlyList<AbilityRefDto>? listed = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(ability);
        var described = card.Abilities.FirstOrDefault(d => d.Id == ability.AbilityId)?.Description;
        if (Readable(described)) return described!;
        var all = Lines(oracleText, card.Name);
        var here = all.Where(l => ZoneOf(l.Raw, card.Name) == zone).Select(l => l.Label).ToList();
        if (here.Count == 1) return here[0];
        var ids = card.Abilities.Where(d => d.Kind == "Activated" && d.Id != null).Select(d => d.Id!.Value).ToList();
        if (all.Count == ids.Count && ids.IndexOf(ability.AbilityId) is >= 0 and var i) return all[i].Label;
        var k = (listed ?? [ability]).ToList().FindIndex(a => a.AbilityId == ability.AbilityId);
        if (here.Count > 0) return here[Math.Clamp(k, 0, here.Count - 1)];
        return ability.Kind == "Loyalty" ? $"{described} ability" : $"Activate {card.Name}";
    }

    // A description is a label when it is text, not a type name ("ActivatedAbility").
    private static bool Readable(string? d) =>
        !string.IsNullOrWhiteSpace(d) && (d.Contains(' ', StringComparison.Ordinal) || d.Contains('{', StringComparison.Ordinal) || d.Contains(':', StringComparison.Ordinal));

    /// <summary>The printed activated-ability lines, in printed order (mana and loyalty abilities left out).</summary>
    public static IReadOnlyList<(string Raw, string Label)> Lines(string? oracleText, string cardName)
    {
        if (string.IsNullOrWhiteSpace(oracleText)) return [];
        var lines = new List<(string, string)>();
        foreach (var raw in oracleText.Split('\n'))
        {
            var line = Reminder.Replace(raw, "").Trim();
            if (line.Length == 0) continue;
            if (StationCard.IsStationLine(line))
            {
                lines.Add((line, "Station: tap another creature for charge counters"));
                continue;
            }
            if (KeywordCost.IsMatch(line) && !line.Contains(':', StringComparison.Ordinal))
            {
                // "Cycling {2}" reads as the action: "Cycle {2}" (typecycling keeps its printed word).
                lines.Add((line, line.StartsWith("Cycling ", StringComparison.Ordinal) ? "Cycle " + line["Cycling ".Length..] : line));
                continue;
            }
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            var cost = line[..colon];
            if (cost.Contains('"', StringComparison.Ordinal) || cost[0] is '+' or '−' or '-' || char.IsDigit(cost[0])) continue;
            if (!cost.Contains('{', StringComparison.Ordinal) && !Regex.IsMatch(cost, @"\b(Sacrifice|Discard|Exile|Tap|Pay|Remove|Return|Put)\b")) continue;
            var effect = line[(colon + 1)..].Trim();
            if (effect.StartsWith("Add ", StringComparison.Ordinal)) continue; // a mana ability (CR 605)
            var stop = effect.IndexOf(". ", StringComparison.Ordinal);
            lines.Add((line, $"{cost}: {(stop > 0 ? effect[..(stop + 1)] : effect)}"));
        }
        return lines;
    }

    /// <summary>Where a printed activated ability works from (CR 113.6): "Hand", "Graveyard" or "Battlefield".</summary>
    public static string ZoneOf(string line, string cardName)
    {
        ArgumentNullException.ThrowIfNull(line);
        var name = cardName.Split(" // ")[0];
        if (Regex.IsMatch(line, @"cycling\b", RegexOptions.IgnoreCase) || line.StartsWith("Channel", StringComparison.Ordinal)
            || line.Contains("Discard this card", StringComparison.Ordinal) || line.Contains($"Discard {name}", StringComparison.Ordinal))
            return "Hand";
        if (GraveyardKeywords.Any(k => line.StartsWith(k, StringComparison.Ordinal))
            // The cost moves this very card out of the graveyard ("Exile Seasoned Pyromancer from your
            // graveyard:"); exiling other cards from it (Grim Lavamancer) is a battlefield ability.
            || (line.IndexOf(':', StringComparison.Ordinal) is var c && c > 0
                && new[] { "this card", name }.Any(n => line[..c].Contains($"Exile {n} from your graveyard", StringComparison.Ordinal)
                    || line[..c].Contains($"Return {n} from your graveyard", StringComparison.Ordinal))))
            return "Graveyard";
        return "Battlefield";
    }
}
