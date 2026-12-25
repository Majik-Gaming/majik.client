using System.Text.RegularExpressions;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>One row of a permanent's ability menu (#114).</summary>
/// <param name="Cost">The cost column: mana and tap symbols in braces ("{1}, {T}, Sacrifice this
/// artifact"), a signed loyalty cost ("+1", "−2") when <paramref name="IsLoyalty"/>, other costs in
/// short words ("Remove a +1/+1 counter"); empty for a mana row, unless it takes another permanent
/// ("Sacrifice a creature").</param>
/// <param name="Text">What the ability does: its own text, whole (never "Activate &lt;card&gt;").</param>
/// <param name="From">The card a lent ability came from ("Walking Ballista", CR 613.1f), else null.</param>
/// <param name="Enabled">The engine offers it now; a greyed row can't be clicked.</param>
/// <param name="Reason">Why a greyed row can't be activated (the engine's words), else null.</param>
/// <param name="Tag">For the UI driver: <c>ability:&lt;id&gt;|&lt;colour&gt;</c> for an enabled row (as
/// before), <c>ability-off:&lt;id&gt;</c> for a greyed one.</param>
/// <param name="Command">What clicking it sends; null for a greyed row.</param>
/// <param name="Added">An effect gave the permanent this ability (#267, engine #5351): drawn in the added blue.</param>
/// <param name="AddedBy">The card whose effect gave it, when the engine says.</param>
/// <param name="Key">The number key (1-9) that picks it; enabled rows only, in order.</param>
/// <param name="IsTurnUp">The row turns the face-down permanent face up (CR 116.2b): a special action, not an
/// ability. Its <paramref name="Cost"/> is the engine's price in braces; <c>Tag</c> is <c>turnup:&lt;option id&gt;</c>.</param>
/// <param name="AddsNoMana">A mana row whose permanent makes no mana now (CR 106.5): clicking the permanent
/// never takes it at once.</param>
/// <param name="SpendsOther">Its cost can take a permanent other than this one, as the engine says
/// (<see cref="AbilityDto.SpendsOtherPermanents"/>): clicking the permanent never takes it at once.</param>
public sealed record AbilityMenuRow(string Cost, string Text, string? From, bool Enabled, string? Reason, string Tag,
    GameCommand? Command, int? Key = null, bool IsLoyalty = false, bool IsMana = false, bool Added = false, string? AddedBy = null,
    bool IsTurnUp = false, bool AddsNoMana = false, bool SpendsOther = false)
{
    /// <summary>The row's added-ness as the shared line (#267): "+ ... from Agatha's Soul Cauldron"; null for a native row.</summary>
    public AddedLine? AddedNote => Added ? new AddedLine("Added", AddedBy) : null;
}

/// <summary>
/// The menu shown when you click one of your permanents at priority (#114, owner decision
/// 2026-12-04): one row per action, mana first (as the old menu: one row per colour the engine
/// offers, or "Tap for no mana" when it offers a mana ability and no colour, #344), then every
/// activated and loyalty ability in printed order, then the abilities lent by other cards (Agatha's
/// Soul Cauldron), each with its cost, its text and, when lent, its source.
/// Abilities the engine does not offer now are listed greyed with the engine's reason
/// (<see cref="PriorityPrompt.Unavailable"/>, engine Majik-Gaming-LLC/majik#4362). Legality is only the
/// engine's: a row is enabled exactly when the prompt lists its ability. Display only.
/// </summary>
public static partial class AbilityMenu
{
    /// <summary>The reason shown when the engine gives none.</summary>
    public const string CantNow = "Can't activate now";

    /// <summary>The cost column of a mana row whose cost takes another permanent, when its printed words
    /// can't be told.</summary>
    public const string SpendsOtherMana = "Uses another permanent";

    /// <summary>The mana row of a permanent that makes no mana now (#344, CR 106.5, 605.2).</summary>
    public const string NoMana = "Tap for no mana";

    public static IReadOnlyList<AbilityMenuRow> For(PriorityPrompt prompt, CardView card, string? oracleText)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(card);
        var offered = prompt.AbilitiesOf(card.InstanceId);
        var unavailable = prompt.UnavailableOf(card.InstanceId);
        var rows = new List<AbilityMenuRow>();

        // Mana (CR 605): as the old menu, one row per colour the permanent makes.
        var colours = card.ProducedManaColors;
        // The command names an ability by what it makes, "" only when that is not needed. A permanent
        // with several mana abilities may have one that adds no mana beside one that does (CR 106.5),
        // so its lone row says which: the colour, or "0" for none.
        var manaAbilities = card.Abilities.Where(a => a.Kind.EndsWith("ManaAbility", StringComparison.Ordinal)).ToList();
        var several = manaAbilities.Count > 1;
        // A mana row names no ability (its id is empty), so any mana ability that spends another
        // permanent makes the row ask first.
        var manaSpendsOther = manaAbilities.Any(a => a.SpendsOtherPermanents);
        foreach (var mana in offered.Where(a => a.Kind == "Mana"))
        {
            if (colours.Length > 1)
            {
                foreach (var colour in colours)
                    rows.Add(ManaRow(mana, $"Add {{{colour}}}", colour.ToString()));
            }
            else if (colours.Length == 1)
                rows.Add(ManaRow(mana, $"Add {{{colours}}}", several ? colours : ""));
            else
                rows.Add(ManaRow(mana, NoMana, several ? "0" : "") with { AddsNoMana = true });
        }
        // Such a row says what goes before you choose it.
        if (manaSpendsOther)
        {
            var cost = ManaCostWords(card, manaAbilities, oracleText);
            rows = rows.Select(r => r with { SpendsOther = true, Cost = cost }).ToList();
        }

        // Turning a face-down permanent face up (CR 116.2b, 708.7): its own row, its price from the engine.
        foreach (var option in prompt.TurnUpOf(card.InstanceId))
            rows.Add(new AbilityMenuRow(option.ManaCost, option.Label, null, true, null, $"turnup:{option.Id}",
                Intents.TurnFaceUp(option), IsTurnUp: true));

        var listed = new HashSet<Guid>();
        // Native rows are the printed ones; an ability an effect added is never matched to the printed text
        // by position (an equipment's "{1}: ..." is not the card's second printed line).
        var own = card.Abilities.Where(a => a.Id != null && a.Kind is "Activated" or "Loyalty" && a.GrantedFromCardName == null && !a.Added).ToList();
        var lent = card.Abilities.Where(a => a.Id != null && a.Kind == "Activated" && (a.GrantedFromCardName != null || a.Added)).ToList();
        var ownActivated = own.Where(a => a.Kind == "Activated" && a.Text == null).Select(a => a.Id!.Value).ToList();
        foreach (var dto in own.Concat(lent))
        {
            var id = dto.Id!.Value;
            var on = offered.FirstOrDefault(a => a.AbilityId == id && a.Kind != "Mana");
            var off = unavailable?.FirstOrDefault(a => a.AbilityId == id);
            if (on == null && off == null) continue;
            listed.Add(id);
            var (cost, text) = Describe(card, dto, oracleText, ownActivated, on, offered);
            rows.Add(Row(dto.Kind == "Loyalty", cost, text, dto.GrantedFromCardName, on, off, id) with
                {
                    Added = dto.Added,
                    AddedBy = dto.Added ? dto.AddedByCardName : null,
                    SpendsOther = dto.SpendsOtherPermanents,
                });
        }
        // An offered ability the snapshot does not name (it should): still a row, labelled from the printed text.
        foreach (var on in offered.Where(a => a.Kind != "Mana" && !listed.Contains(a.AbilityId)))
        {
            var (cost, text) = Split(AbilityText.For(card, on, oracleText, "Battlefield", offered));
            // Its cost is unknown, so it is asked first.
            rows.Add(Row(on.Kind == "Loyalty", cost, text, null, on, null, on.AbilityId) with { SpendsOther = true });
        }
        return Number(TellApart(rows));
    }

    private static AbilityMenuRow ManaRow(AbilityRefDto mana, string text, string colour) =>
        new("", text, null, true, null, $"ability:{mana.AbilityId}|{colour}", Intents.Activate(mana, colour), IsMana: true);

    private static AbilityMenuRow Row(bool loyalty, string cost, string text, string? from, AbilityRefDto? on,
        UnavailableAbilityDto? off, Guid id) =>
        on != null
            ? new AbilityMenuRow(cost, text, from, true, null, $"ability:{id}|", Intents.Activate(on), IsLoyalty: loyalty)
            : new AbilityMenuRow(cost, text, from, false, string.IsNullOrWhiteSpace(off?.Reason) ? CantNow : off!.Reason,
                $"ability-off:{id}", null, IsLoyalty: loyalty);

    /// <summary>The click happens at once, no menu: a permanent with only mana abilities and one enabled
    /// mana row (tapping a land for mana stays one click), or one enabled row that is its only row.
    /// A permanent with any other activated ability, offered or greyed, opens the menu so you see
    /// every ability and why a greyed one can't be used (#135). A row that adds no mana is never
    /// taken at once: one click would tap the permanent for nothing (#344). Nor is one whose cost can
    /// take another permanent (station, crew, "sacrifice a creature"): one click never spends it.</summary>
    public static bool ActsAtOnce(IReadOnlyList<AbilityMenuRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        // Turning a permanent up spends mana: the menu shows the price first, never a click that pays at once.
        if (rows.Any(r => r.IsTurnUp)) return false;
        var enabled = rows.Where(r => r.Enabled).ToList();
        return enabled.Count == 1 && !enabled[0].AddsNoMana && !enabled[0].SpendsOther && (rows.Count == 1 || rows.All(r => r.IsMana));
    }

    /// <summary>The click opens the menu: there are rows and they do not act at once (greyed rows
    /// alone open it too, so you see why).</summary>
    public static bool Opens(IReadOnlyList<AbilityMenuRow> rows) => rows.Count > 0 && !ActsAtOnce(rows);

    private static (string Cost, string Text) Describe(CardView card, AbilityDto dto, string? oracleText,
        IReadOnlyList<Guid> ownActivated, AbilityRefDto? on, IReadOnlyList<AbilityRefDto> offered)
    {
        // An ability under a station symbol (CR 721.2) has its own words from the engine: the printed line it
        // is on starts with its number, so it is never matched by position.
        if (dto is { Added: false, GrantedFromCardName: null, Text: { } words })
        {
            var (c, t) = Split(words);
            return (ShortCost(c, card.Name), t);
        }
        if (dto.Added && dto.GrantedFromCardName == null)
        {
            // Added by an effect with no text of its own from the engine: its words, else its kind.
            var (c, t) = Split(AddedText.AbilityWords(dto));
            return (ShortCost(c, card.Name), t);
        }
        if (dto.GrantedFromCardName != null)
        {
            // A lent ability (engine #4350): its own text as this permanent has it (CR 201.5).
            var full = dto.Text ?? dto.Description;
            var (c, t) = Split(full);
            return (ShortCost(dto.Cost ?? c, card.Name), t);
        }
        if (dto.Kind == "Loyalty")
        {
            var change = int.TryParse(dto.Description.Replace('−', '-'), out var n) ? n : (int?)null;
            var line = change is int k ? LoyaltyLines(oracleText).FirstOrDefault(l => l.Change == k) : default;
            var signed = change is int s ? Signed(s) : dto.Description;
            return (signed, line.Text ?? "Loyalty ability");
        }
        // The card's own activated ability: its printed line, matched by position.
        var id = dto.Id!.Value;
        var index = ownActivated.ToList().IndexOf(id);
        var all = ActivatedLines(oracleText, card.Name, null);
        var here = ActivatedLines(oracleText, card.Name, "Battlefield");
        var lines = all.Count == ownActivated.Count ? all : here.Count == ownActivated.Count ? here : null;
        if (lines != null && index >= 0) return (ShortCost(lines[index].Cost, card.Name), lines[index].Text);
        if (here.Count == 1) return (ShortCost(here[0].Cost, card.Name), here[0].Text);
        var label = AbilityText.For(card, on ?? new AbilityRefDto(card.InstanceId, id, "Activated"), oracleText, "Battlefield", offered);
        if (label.StartsWith("Activate ", StringComparison.Ordinal)) return ("", $"Ability {index + 1}");
        var (cost, text) = Split(label);
        return (ShortCost(cost, card.Name), text);
    }

    /// <summary>"cost: effect" split at the first colon outside quotes; no colon → no cost.</summary>
    public static (string Cost, string Text) Split(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        var quote = line.IndexOf('"', StringComparison.Ordinal);
        if (colon <= 0 || (quote >= 0 && quote < colon)) return ("", line.Trim());
        return (line[..colon].Trim(), line[(colon + 1)..].Trim());
    }

    /// <summary>A cost in short words: "Remove a +1/+1 counter from this creature" reads "Remove a
    /// +1/+1 counter" (the menu sits beside the card it is on).</summary>
    public static string ShortCost(string cost, string cardName)
    {
        ArgumentNullException.ThrowIfNull(cost);
        var name = Regex.Escape((cardName ?? "").Split(" // ")[0]);
        // An ability word ("Threshold — ", CR 207.2c) has no rules meaning and is not a cost.
        cost = AbilityWord().Replace(cost, "");
        var shorter = Regex.Replace(cost, @"\b(counters?) from (?:this (?:creature|artifact|permanent|land|planeswalker)|it" + (name.Length > 0 ? "|" + name : "") + @")\b", "$1");
        return shorter.Length > 0 ? char.ToUpperInvariant(shorter[0]) + shorter[1..] : shorter;
    }

    private static string Signed(int n) => n > 0 ? $"+{n}" : n < 0 ? $"−{-n}" : "0";

    /// <summary>The printed loyalty abilities (CR 606): "+1: ...", "−2: ...", "0: ...", whole.</summary>
    public static IReadOnlyList<(int Change, string Text)> LoyaltyLines(string? oracleText)
    {
        if (string.IsNullOrWhiteSpace(oracleText)) return [];
        var lines = new List<(int, string)>();
        foreach (var raw in oracleText.Split('\n'))
        {
            var m = LoyaltyLine().Match(Reminder().Replace(raw, "").Trim());
            if (!m.Success) continue;
            var n = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            lines.Add((m.Groups[1].Value == "+" ? n : m.Groups[1].Value.Length > 0 ? -n : n, m.Groups[3].Value.Trim()));
        }
        return lines;
    }

    /// <summary>The printed activated abilities (no mana or loyalty ones), whole, in printed order;
    /// only those that work from <paramref name="zone"/> when one is given (CR 113.6).</summary>
    public static IReadOnlyList<(string Cost, string Text)> ActivatedLines(string? oracleText, string cardName, string? zone)
    {
        var lines = new List<(string, string)>();
        foreach (var (raw, _) in AbilityText.Lines(oracleText, cardName))
        {
            if (zone != null && AbilityText.ZoneOf(raw, cardName) != zone) continue;
            if (StationCard.IsStationLine(raw))
            {
                // CR 702.184a, in short words; it is only ever activated as a sorcery, which the engine says.
                lines.Add(("Tap another creature", "Station: put charge counters equal to its power"));
                continue;
            }
            if (!raw.Contains(':', StringComparison.Ordinal))
            {
                // A keyword with a cost ("Equip {2}", "Cycling {2}"): the cost, then the keyword.
                var space = raw.IndexOf(" {", StringComparison.Ordinal);
                lines.Add(space > 0 ? (raw[(space + 1)..], raw[..space]) : ("", raw));
                continue;
            }
            lines.Add(Split(raw));
        }
        return lines;
    }

    /// <summary>The cost of a mana row that spends another permanent (<see cref="SpendsOtherMana"/> when
    /// it can't be told): the printed one, when the permanent has one printed "cost: Add" line and no effect
    /// added a mana ability (CR 605.1a). Display only: whether to ask is the engine's field.</summary>
    private static string ManaCostWords(CardView card, IReadOnlyList<AbilityDto> manaAbilities, string? oracleText)
    {
        if (manaAbilities.Any(a => a.Added || a.GrantedFromCardName != null)) return SpendsOtherMana;
        var printed = (oracleText ?? "").Split('\n')
            .Select(l => Split(Reminder().Replace(l, "").Trim()))
            .Where(l => l.Cost.Length > 0 && l.Text.StartsWith("Add ", StringComparison.Ordinal))
            .ToList();
        return printed.Count == 1 ? ShortCost(printed[0].Cost, card.Name) : SpendsOtherMana;
    }

    // Two rows that read the same (two copies of one lent ability) get a number on their source line.
    private static List<AbilityMenuRow> TellApart(List<AbilityMenuRow> rows)
    {
        var seen = new Dictionary<(string, string, string?), int>();
        var counts = rows.GroupBy(r => (r.Cost, r.Text, r.From)).ToDictionary(g => g.Key, g => g.Count());
        return rows.Select(r =>
        {
            var key = (r.Cost, r.Text, r.From);
            if (counts[key] < 2) return r;
            var n = seen[key] = seen.GetValueOrDefault(key) + 1;
            return r with { From = r.From == null ? $"Copy {n}" : $"{r.From} (copy {n})" };
        }).ToList();
    }

    private static IReadOnlyList<AbilityMenuRow> Number(List<AbilityMenuRow> rows)
    {
        var key = 0;
        return rows.Select(r => r.Enabled && key < 9 ? r with { Key = ++key } : r).ToList();
    }

    [GeneratedRegex(@"^([+−-]?)(\d+):\s*(.+)$")]
    private static partial Regex LoyaltyLine();

    [GeneratedRegex(@"^[A-Z][A-Za-z' ]* — ")]
    private static partial Regex AbilityWord();

    [GeneratedRegex(@"\s*\([^)]*\)")]
    private static partial Regex Reminder();
}
