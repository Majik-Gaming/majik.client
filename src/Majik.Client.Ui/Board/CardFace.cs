using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;

namespace Majik.Client.Ui.Board;

/// <summary>
/// What the text-only card frame prints (the fallback while no image is cached) and the name
/// the image cache is asked for. Printed text comes from <see cref="ICardInfoService"/>; the
/// current power/toughness and counters come from the snapshot (<see cref="CardView"/>).
/// </summary>
/// <param name="ImageName">Name to look up an image by; null when no image exists (hidden cards, abilities).</param>
/// <param name="PowerToughness">Current P/T ("3/2") for creatures, else null.</param>
/// <param name="Counters">"+1/+1 ×2 · Charge ×1", or null.</param>
public sealed record CardFace(string Name, string ManaCost, string TypeLine, string RulesText,
    string? PowerToughness, string? Counters, string? ImageName, bool IsHidden)
{
    public static readonly CardFace Hidden = new("", "", "", "", null, null, null, true);

    /// <summary>How the frame is painted when there is no image (printed colours; a land by its colour identity).</summary>
    public FrameTint Tint { get; init; } = new(FrameKind.Colourless, "");

    /// <summary>Printed P/T ("2/2"), for showing current values that differ; null for non-creatures.</summary>
    public string? PrintedPowerToughness { get; init; }

    /// <summary>A station permanent's levels, the reached ones ticked ("✓2+ · 12+"); null off the battlefield and for
    /// other cards.</summary>
    public string? StationLevels { get; init; }

    /// <summary>The same in words, for the enlarged preview.</summary>
    public string? StationNote { get; init; }

    public string? ChosenNameNote { get; init; }

    /// <summary>Printed starting loyalty, else null.</summary>
    public int? Loyalty { get; init; }

    /// <summary>Current loyalty on the battlefield (the state's "Loyalty" counter, CR 306.5b), shown
    /// on the plaque instead of a counter badge; null elsewhere.</summary>
    public int? CurrentLoyalty { get; init; }

    /// <summary>The type line names a land (display only).</summary>
    public bool IsLand => TypeLine.Contains("Land", StringComparison.Ordinal);

    /// <summary>A creature planeswalker (#35): the plaque is its P/T and its current loyalty is a
    /// shield beside it.</summary>
    public bool LoyaltyBesidePlaque => PowerToughness != null && CurrentLoyalty != null;

    /// <summary>The type line names a creature (display only: the P/T plaque).</summary>
    public bool IsCreature => TypeLine.Contains("Creature", StringComparison.Ordinal);

    private static FrameTint TintOf(CardInfo? info, string typeLine, IReadOnlyList<string>? current = null)
    {
        var land = typeLine.Contains("Land", StringComparison.Ordinal);
        // The pool has no colours for a double-faced card: the state's, else the card's identity
        // when it is one colour (two do not say which face has which).
        var colours = info is { IsDoubleFaced: true, Colors: "" }
            ? current != null ? Letters(current) : info.ColorIdentity is { Length: 1 } only ? only : ""
            : info?.Colors;
        return FrameTint.For(land ? info?.ColorIdentity : colours, land);
    }

    private static string? Printed(CardInfo? info) =>
        info?.Power is { } p && info.Toughness is { } t ? $"{p}/{t}" : null;

    /// <summary>A face-down permanent (CR 708.2): drawn as a card back with its P/T and counters.</summary>
    public bool IsFaceDown { get; init; }

    /// <summary>For the face-down permanent's controller only (CR 708.6): the real card, for the
    /// enlarged preview. Null for everyone else.</summary>
    public CardFace? Peek { get; init; }

    /// <summary>An ability on the stack: the card it comes from (drawn dimmed under the
    /// ability's own panel; its printed text in the enlarged preview). Null when unknown or hidden.</summary>
    public CardFace? Source { get; init; }

    /// <summary>What the card has that is not native to it (#267, engine #5351): keywords and abilities an
    /// effect added, each with the card that added it. Drawn in blue after the printed text
    /// (<see cref="AddedText"/>).</summary>
    public IReadOnlyList<AddedLine> Added { get; init; } = [];

    /// <summary>The engine refuses the card (#52, <see cref="CardView.NotPlayable"/>): what is
    /// missing, in its words. Null for a playable card, and wherever the card is not one to cast or
    /// play (the battlefield, the stack).</summary>
    public string? NotPlayable { get; init; }

    /// <summary>The card is a commander (CR 903.3): marked wherever it shows (#187).</summary>
    public bool IsCommander { get; init; }

    public bool IsToken { get; init; }

    /// <summary>The token is labelled as one: its name does not say it. A token whose maker states no name is
    /// "Treasure Token" (CR 111.4); a copy of a card, a named token and a face-down one are not told by name.</summary>
    public bool HasTokenLabel => IsToken && (IsHidden || !Name.EndsWith(" Token", StringComparison.Ordinal));

    /// <summary>The command zone's note (<see cref="CommanderReadout.Note"/>: the tax and the cost
    /// offered); elsewhere a commander's note is the word alone.</summary>
    public string? CommandNote { get; init; }

    /// <summary>The printed card has two faces (the engine's refusal judges the front one).</summary>
    public bool IsDoubleFaced { get; init; }

    /// <summary>What a preview says under the card beyond the card itself: why the engine refuses it
    /// (<see cref="RefusedCard.Note"/>) and its current P/T when an effect changed it; null when nothing.
    /// What it gained is <see cref="Added"/>, drawn in its own colour.</summary>
    public string? StateNote
    {
        get
        {
            var parts = new List<string>();
            if (HasTokenLabel) parts.Add("Token");
            if (IsCommander) parts.Add(CommandNote ?? "Commander");
            if (RefusedCard.Note(this) is { } refused) parts.Add(refused.TrimEnd('.'));
            if (PrintedPowerToughness is { } printed && PowerToughness is { } now && printed != now)
                parts.Add($"Now {now} (printed {printed})");
            if (StationNote != null) parts.Add(StationNote);
            if (ChosenNameNote != null) parts.Add(ChosenNameNote);
            return parts.Count == 0 ? null : string.Join(". ", parts);
        }
    }

    /// <summary>The state's key for a planeswalker's loyalty (StateSnapshotter projects it, CR 306.5b).</summary>
    public const string LoyaltyCounter = "Loyalty";

    /// <summary>The state's key for charge counters.</summary>
    public const string ChargeCounter = "Charge";

    public static CardFace From(CardView card, ICardInfoService cards)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(cards);
        if (card.IsHidden) return Hidden;
        if (card.IsFaceDown)
            // Never a name, cost or text the DTO does not give: a back, the current P/T, counters.
            return Hidden with
            {
                PowerToughness = card.Power is int fp && card.Toughness is int ft ? $"{fp}/{ft}" : null,
                Counters = CountersText(card.Counters),
                IsFaceDown = true,
                IsCommander = card.IsCommander,
                IsToken = card.IsToken,
                Peek = card.FaceDownCard is { } real ? From(real, cards) : null,
            };
        var info = cards.Printed(card.Name);
        var pt = card.Power is int p && card.Toughness is int t ? $"{p}/{t}" : null;
        var type = info?.TypeLine ?? string.Join(' ', card.Types);
        var station = StationCard.Of(info?.OracleText);
        var charge = card.Counters.GetValueOrDefault(ChargeCounter);
        return new CardFace(
            card.Name,
            Cost(info, card.ManaCost),
            type,
            station?.WithBox(Printed(info)) ?? info?.OracleText ?? "",
            pt,
            // Loyalty is never a generic counter: a walker's is its plaque, and a creature
            // planeswalker's (engine #3645) is a shield beside its P/T plaque (#35).
            CountersText(card.Counters.Where(c => c.Key != LoyaltyCounter).ToDictionary()),
            card.IsToken ? null : CardLookup.ImageName(info, card.Name),
            false)
        {
            Tint = TintOf(info, type, card.Colors),
            PrintedPowerToughness = Printed(info),
            StationLevels = card.OnBattlefield ? station?.Levels(charge) : null,
            StationNote = card.OnBattlefield ? station?.LevelsNote(charge) : null,
            ChosenNameNote = card.ChosenCardName is { } chosen ? $"Chosen name: {chosen}" : null,
            Loyalty = info?.Loyalty,
            CurrentLoyalty = card.Counters.TryGetValue(LoyaltyCounter, out var loyalty) ? loyalty : null,
            Added = AddedText.For(card),
            NotPlayable = card.NotPlayable,
            IsCommander = card.IsCommander,
            IsToken = card.IsToken,
            IsDoubleFaced = info?.IsDoubleFaced == true,
        };
    }

    // A back face has no mana cost, whatever the state sends (engine #4417 sends the mana value as
    // generic mana, CR 202.3b). The pool has no cost for a double-faced card's front: the state does.
    private static string Cost(CardInfo? info, string current) =>
        info == null || info is { IsDoubleFaced: true, IsBackFace: false, ManaCost: "" } ? current : info.ManaCost;

    // The snapshot's colour names to letters in W U B R G order.
    private static string Letters(IReadOnlyList<string>? colours) =>
        string.Concat(new[] { ("White", "W"), ("Blue", "U"), ("Black", "B"), ("Red", "R"), ("Green", "G") }
            .Where(c => colours?.Contains(c.Item1) == true).Select(c => c.Item2));

    /// <summary>A card known only by name (deck lists, modal pickers from snapshots).</summary>
    public static CardFace FromName(string name, ICardInfoService cards, int? power = null, int? toughness = null) =>
        Named(name, cards.Printed(name), power, toughness);

    /// <summary>A name picked under CR 201.3 identifies one printed face or split half.</summary>
    public static CardFace ForChosenName(string name, ICardInfoService cards)
    {
        var info = cards.GetPrintedFace(name);
        var face = Named(name, info, null, null);
        // A one-sided card shares one scan. Paint the named half by itself (CR 709.4a).
        return info is { IsDoubleFaced: false, FaceOfCard: not null } ? face with { ImageName = null } : face;
    }

    private static CardFace Named(string name, CardInfo? info, int? power, int? toughness)
    {
        // A station card's printed box is no power or toughness of its own (CR 722.2c).
        var station = StationCard.Of(info?.OracleText);
        var pt = power is int p && toughness is int t ? $"{p}/{t}" : station == null ? Printed(info) : null;
        var rules = station?.WithBox(Printed(info)) ?? info?.OracleText ?? "";
        return new CardFace(name, info?.ManaCost ?? "", info?.TypeLine ?? "", rules, pt, null,
            CardLookup.ImageName(info, name), false)
        {
            Tint = TintOf(info, info?.TypeLine ?? ""),
            PrintedPowerToughness = Printed(info),
            Loyalty = info?.Loyalty,
        };
    }

    /// <summary>A stack object: a spell shows its card; an ability shows its description on a plain frame.</summary>
    /// <param name="source">The ability's source card (<see cref="StackItemView.SourceCardId"/>), if the view has it.</param>
    public static CardFace ForStackItem(StackItemView item, ICardInfoService cards, CardView? source = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        // A split half, a fused card or an adventure is on the stack as that face (its name,
        // cost and types, engine #3813): show the face, not the whole card.
        if (item.Kind.Contains("Spell", StringComparison.OrdinalIgnoreCase) && cards.PrintedSpell(item.Description) is { } info)
            return Named(item.Description, info, null, null) with { IsCommander = item.IsCommander };
        // The description is the title (it stays when the small frame drops its rules text);
        // the kind is the type line.
        return new CardFace(item.Description, "", Humanize(item.Kind), item.RulesText ?? "", null, null, null, false)
        {
            IsCommander = item.IsCommander,
            Source = source is { IsHidden: false, IsFaceDown: false } ? From(source, cards) with { Counters = null, PowerToughness = null } : null,
        };
    }

    public static string? CountersText(IReadOnlyDictionary<string, int> counters) =>
        counters.Count == 0 ? null
            : string.Join(" · ", counters.Where(c => c.Value != 0).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} ×{c.Value}"));

    /// <summary>"TriggeredAbility" → "Triggered ability".</summary>
    public static string Humanize(string pascal)
    {
        if (string.IsNullOrEmpty(pascal)) return pascal;
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < pascal.Length; i++)
        {
            var c = pascal[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(pascal[i - 1])) sb.Append(' ').Append(char.ToLowerInvariant(c));
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
