using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Decks;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

public class DeckTileTests
{
    private static readonly Make.Cards Pool = new(
        new CardInfo("Mountain", "", "Basic Land — Mountain", "", null, null) { ColorIdentity = "R" },
        new CardInfo("Steam Vents", "", "Land — Island Mountain", "", null, null) { ColorIdentity = "UR" },
        new CardInfo("Mishra's Bauble", "{0}", "Artifact", "", null, null),
        new CardInfo("Goblin Guide", "{R}", "Creature — Goblin Scout", "", "2", "2") { Colors = "R", ColorIdentity = "R", ManaValue = 1 },
        new CardInfo("Mutagenic Growth", "{G/P}", "Instant", "", null, null) { Colors = "G", ColorIdentity = "G", ManaValue = 1 },
        new CardInfo("Boros Charm", "{R}{W}", "Instant", "", null, null) { Colors = "RW", ColorIdentity = "RW", ManaValue = 2 },
        new CardInfo("Fireball", "{X}{R}", "Sorcery", "", null, null) { Colors = "R", ColorIdentity = "R", ManaValue = 1 },
        new CardInfo("Reaper King", "{2/W}{2/U}{2/B}{2/R}{2/G}", "Artifact Creature — Scarecrow", "", "6", "6") { ColorIdentity = "WUBRG", ManaValue = 10 },
        new CardInfo("Emrakul, the Promised End", "{13}", "Legendary Creature — Eldrazi", "", "13", "13") { ManaValue = 13 });

    [Fact]
    public void Curve_CountsSpellsByManaValue_LandsLeftOut_SixAndUpTogether()
    {
        var s = DeckSummary.From("Test", [
            "Mountain", "Steam Vents", "Mishra's Bauble", "Goblin Guide", "Goblin Guide", "Mutagenic Growth",
            "Boros Charm", "Fireball", "Reaper King", "Emrakul, the Promised End"], Pool);

        // 0: Bauble · 1: Guide x2, Growth (Phyrexian counts 1), Fireball (X is 0) · 2: Charm
        // · 6+: Reaper King (each {2/W} counts 2: 10) and Emrakul (13).
        s.Curve.Should().Equal(1, 4, 1, 0, 0, 0, 2);
        s.Curve.Sum().Should().Be(s.CardCount - s.Lands);
    }

    // CR 202.3b, 202.3d: a double-faced card has no cost of its own, so the card data's mana value
    // is read, never the printed cost.
    [Theory]
    [InlineData("Delver of Secrets // Insectile Aberration", 1)]
    [InlineData("Sink into Stupor // Soporific Springs", 3)]
    [InlineData("Fire // Ice", 4)]
    [InlineData("Fireball", 1)]
    [InlineData("Emrakul, the Promised End", 6)]
    public void Curve_UsesTheCardDatasManaValue(string card, int bucket)
    {
        var curve = DeckSummary.From("Test", [card], new CardInfoService()).Curve;

        curve[bucket].Should().Be(1);
        curve.Sum().Should().Be(1);
    }

    [Fact]
    public void Pips_AreTheSpellsColourIdentity_NotTheLands()
    {
        // Steam Vents is blue-red, but no spell is blue: no blue pip.
        var s = DeckSummary.From("Test", ["Mountain", "Steam Vents", "Goblin Guide", "Boros Charm", "Mishra's Bauble"], Pool);
        s.Colours.Should().Be("WR");
    }

    [Fact]
    public void Pips_HybridAndPhyrexianSymbols_AddNoColour_WhenThePlainOnesSayIt()
    {
        // Mutagenic Growth ({G/P}) is cast for life in a red deck: no green pip.
        var s = DeckSummary.From("Test", ["Mountain", "Goblin Guide", "Mutagenic Growth", "Fireball"], Pool);
        s.Colours.Should().Be("R");
    }

    [Fact]
    public void Pips_OnlyHybridSymbols_StillGiveTheirColours()
    {
        var s = DeckSummary.From("Test", ["Mutagenic Growth", "Reaper King"], Pool);
        s.Colours.Should().Be("WUBRG");
    }

    [Fact]
    public void Pips_ColourlessDeck_IsEmpty()
    {
        var s = DeckSummary.From("Test", ["Mishra's Bauble", "Emrakul, the Promised End"], Pool);
        s.Colours.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "", 5)]
    [InlineData(DeckArchetype.Combo, "", 2)]
    [InlineData(DeckArchetype.Aggro, "", 2)]
    [InlineData(null, "bel", 2)]
    [InlineData(DeckArchetype.Combo, "bel", 1)]
    [InlineData(DeckArchetype.Control, "bel", 0)]
    [InlineData(null, "goblin", 2)] // a key card's name matches too
    public void Filter_ChipsAndSearchCombine(DeckArchetype? chip, string search, int shown)
    {
        DeckProfile P(string deck, DeckArchetype a, params string[] keys) => new(deck, a, "", keys);
        var decks = new (string Deck, string Label, DeckProfile? Profile)[]
        {
            ("Burn", "Burn", P("Burn", DeckArchetype.Aggro, "Goblin Guide")),
            ("Prowess", "Prowess", P("Prowess", DeckArchetype.Aggro, "Monastery Swiftspear")),
            ("Belcher", "Belcher", P("Belcher", DeckArchetype.Combo, "Goblin Charbelcher")),
            ("AzoriusLotusBelcher", "Azorius Lotus Belcher", P("AzoriusLotusBelcher", DeckArchetype.Midrange, "Lotus Bloom")),
            ("Neobrand", "Neobrand", P("Neobrand", DeckArchetype.Combo, "Neoform")),
        };

        decks.Count(d => DeckFilter.Matches(d.Label, d.Profile, chip, search)).Should().Be(shown);
    }

    [Fact]
    public void Filter_DeckWithoutAProfile_ShowsOnlyUnderAll()
    {
        DeckFilter.Matches("New Deck", null, null, "").Should().BeTrue();
        DeckFilter.Matches("New Deck", null, DeckArchetype.Aggro, "").Should().BeFalse();
    }
}
