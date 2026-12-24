using Majik.Client.Session.Decks;

namespace Majik.Client.Ui.Decks;

/// <summary>One filter button: its words and what pressing it does to the filters.</summary>
/// <param name="Label">What it is found by (tests): the words, with the kind where they are not enough.</param>
public sealed record FilterChip(string Text, string Label, Func<CardFilter, bool> IsOn, Func<CardFilter, CardFilter> Toggle);

/// <summary>The filter buttons of the deck builder, in the order shown.</summary>
public static class BuilderFilters
{
    public static IReadOnlyList<FilterChip> Types { get; } =
    [
        .. new[] { CardTypes.Creature, CardTypes.Instant, CardTypes.Sorcery, CardTypes.Artifact, CardTypes.Enchantment,
                CardTypes.Planeswalker, CardTypes.Land, CardTypes.Battle }
            .Select(t => new FilterChip(t.ToString(), t.ToString(), f => f.Types.HasFlag(t), f => f with { Types = f.Types ^ t })),
        new FilterChip(BuilderCopy.Legendary, BuilderCopy.Legendary, f => f.Legendary, f => f with { Legendary = !f.Legendary }),
    ];

    public static IReadOnlyList<FilterChip> Colours { get; } =
        new (char Letter, string Name)[] { ('W', "White"), ('U', "Blue"), ('B', "Black"), ('R', "Red"), ('G', "Green"), ('C', "Colorless") }
            .Select(c => new FilterChip(c.Name, c.Name,
                f => f.Colours.Contains(c.Letter, StringComparison.Ordinal),
                f => f with
                {
                    Colours = f.Colours.Contains(c.Letter, StringComparison.Ordinal)
                        ? f.Colours.Replace(c.Letter.ToString(), "", StringComparison.Ordinal) : f.Colours + c.Letter,
                }))
            .ToList();

    public static IReadOnlyList<FilterChip> ManaValues { get; } = Enumerable.Range(0, CardFilter.ManaValueBuckets)
        .Select(v =>
        {
            var text = v == CardFilter.ManaValueBuckets - 1 ? $"{v}+" : v.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new FilterChip(text, $"{BuilderCopy.ManaValue} {text}", f => (f.ManaValues & (1 << v)) != 0,
                f => f with { ManaValues = f.ManaValues ^ (1 << v) });
        })
        .ToList();
}
