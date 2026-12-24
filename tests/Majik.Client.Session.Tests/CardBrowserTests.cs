using Majik.Client.Session.Decks;
using Majik.Core.CardData;

namespace Majik.Client.Session.Tests;

/// <summary>The search over the card pool (deck builder): names, types and the rules text of every
/// face, folded as names are.</summary>
[Collection(EngineSessionCollection.Name)]
public class CardBrowserTests
{
    private static readonly Lazy<CardBrowser> Index = new(() => CardBrowser.Shared.GetAwaiter().GetResult());

    private static IReadOnlyList<string> Find(string text, bool commanders = false) =>
        Index.Value.Search(new CardQuery(text, CommandersOnly: commanders));

    private static CardEntity Row(string name) => CardPool.Value.GetByName(name)!;

    [Theory]
    [InlineData("lim-dul", "Lim-Dûl's Vault")]
    [InlineData("aether vial", "Aether Vial")]
    [InlineData("AETHER VIAL", "Aether Vial")]
    [InlineData("fire ice", "Fire // Ice")]
    [InlineData("urza\u2019s tower", "Urza's Tower")]
    [InlineData("Fire // Ice", "Fire // Ice")]
    [InlineData("insectile aberration", "Delver of Secrets // Insectile Aberration")]
    public void AName_IsFound_HoweverItIsTyped(string typed, string card) => Find(typed).Should().Contain(card);

    [Fact]
    public void EveryWord_MustBeThere_AndQuotedWordsAreOnePhrase()
    {
        var both = Find("dragon haste");
        both.Should().NotBeEmpty().And.OnlyContain(n => Has(n, "dragon") && Has(n, "haste"));
        Find("dragon").Count.Should().BeGreaterThan(both.Count);

        var phrase = Find("\"draw a card\"");
        phrase.Should().NotBeEmpty().And.OnlyContain(n => Has(n, "draw a card"));
        phrase.Count.Should().BeLessThan(Find("draw a card").Count);
    }

    private static bool Has(string name, string word)
    {
        var row = Row(name);
        return string.Join('\n', new[] { row.Name, row.TypeLine, row.OracleText }.Concat(row.Faces.Select(f => f.OracleText)))
            .Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnEmptyQuery_ListsEveryCard_ByName()
    {
        var all = Find("   ");

        all.Should().HaveCount(CardPool.Value.Count);
        Find("").Should().Equal(all);
    }

    [Theory]
    [InlineData("(")]
    [InlineData("*")]
    [InlineData("\"")]
    [InlineData("\"\"")]
    [InlineData("\"draw")]
    [InlineData("[")]
    [InlineData("bolt\uD83D")]
    [InlineData("bolt\uFFFE")]
    [InlineData("\0")]
    public void StrayCharacters_DoNotThrow(string typed) => FluentActions.Invoking(() => Find(typed)).Should().NotThrow();

    [Fact]
    public void FiveHundredPastedCharacters_DoNotThrow() =>
        Find(string.Concat(Enumerable.Repeat("abcde ", 90))).Should().BeEmpty();

    [Fact]
    public void TheOrder_IsTheStartOfTheName_ThenOfAWord_ThenTheName_ThenTheRest()
    {
        var found = Find("bolt");
        int At(string name) => found.ToList().IndexOf(name);

        At("Bolt Bend").Should().BeGreaterThanOrEqualTo(0).And.BeLessThan(At("Lightning Bolt"));
        At("Lightning Bolt").Should().BeLessThan(At("Thunderbolt"));
        var inNames = found.TakeWhile(n => n.Contains("bolt", StringComparison.OrdinalIgnoreCase)).Count();
        found.Skip(inNames).Should().NotBeEmpty().And.OnlyContain(n => !n.Contains("bolt", StringComparison.OrdinalIgnoreCase));
        At("Bolt Bend").Should().BeLessThan(At("Bolt of Keranos"), "within a group, by name");
        Find("fire ice").TakeWhile(n => n != "Fire // Ice").Should()
            .OnlyContain(n => n.Contains("fire", StringComparison.OrdinalIgnoreCase) && n.Contains("ice", StringComparison.OrdinalIgnoreCase),
                "a name with every word comes before a card that only has them in its text");
    }

    // The pool keeps no rules text of its own for a card of several faces.
    [Theory]
    [InlineData("Brazen Borrower")]
    [InlineData("Wear // Tear")]
    [InlineData("Sink into Stupor")]
    [InlineData("Delver of Secrets")]
    public void TheRulesText_OfEitherFace_FindsTheCard(string card)
    {
        var row = Row(card);
        row.OracleText.Should().BeNullOrEmpty("the text is in the faces");

        row.Faces.Should().HaveCountGreaterThan(1);
        foreach (var face in row.Faces.Where(f => !string.IsNullOrEmpty(f.OracleText)))
            Find($"\"{face.OracleText!.Split('\n')[0]}\"").Should().Contain(row.Name);
    }

    [Fact]
    public void Commanders_AreThoseTheEngineSays()
    {
        var commanders = Find("", commanders: true);

        commanders.Should().Contain("Isamaru, Hound of Konda").And.NotContain("Lightning Bolt")
            .And.OnlyContain(n => Majik.Core.Rules.DeckValidator.CanBeCommander(Row(n)));
    }

    [Fact]
    public void TheSearch_StaysAmongTheNamesGiven_WithoutThoseLeftOut()
    {
        var among = new HashSet<string> { "Lightning Bolt", "Forest", "Mountain" };
        var not = new Dictionary<string, string> { ["Forest"] = "not here" };

        Index.Value.Search(new CardQuery("", among, not)).Should().Equal("Lightning Bolt", "Mountain");
    }

    [Fact]
    public void ACancelledSearch_Stops()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        FluentActions.Invoking(() => Index.Value.Search(new CardQuery("a"), cancelled.Token))
            .Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void ACard_HasItsManaValue_Colours_AndWhetherItMayCommand()
    {
        Index.Value.Find("Wear // Tear")!.Should().Be(new IndexedCard("Wear // Tear", 3, "WR", false, "Instant", "{1}{R}", CardTypes.Instant));
        Index.Value.Find("No Such Card").Should().BeNull();
    }

    private static IReadOnlyList<string> Filtered(CardFilter filter, string text = "") =>
        Index.Value.Search(new CardQuery(text, Filter: filter));

    // Deck builder 2: a card's types are those of every face, from the type lines alone.
    [Fact]
    public void Land_FindsACreatureLand_AndACardWithALandOnItsBack()
    {
        var lands = Filtered(new CardFilter(CardTypes.Land));

        lands.Should().Contain("Dryad Arbor").And.Contain("Sink into Stupor // Soporific Springs").And.Contain("Forest")
            .And.NotContain("Lightning Bolt");
        Filtered(new CardFilter(CardTypes.Enchantment)).Should().Contain("Rancor")
            .And.NotContain("Naturalize", "it only says the word in its text");
    }

    [Fact]
    public void SeveralTypes_MeanAnyOfThem_AndKindsCombine()
    {
        var either = Filtered(new CardFilter(CardTypes.Instant | CardTypes.Sorcery));
        either.Should().Contain("Lightning Bolt").And.Contain("Lava Spike").And.NotContain("Grizzly Bears");

        var legends = Filtered(new CardFilter(CardTypes.Creature, Legendary: true));
        legends.Should().Contain("Isamaru, Hound of Konda").And.NotContain("Grizzly Bears");
        Filtered(new CardFilter(Legendary: true)).Should().Contain("Jace, the Mind Sculptor");
    }

    // CR 903.4: "colours" is the card's colour identity within those chosen.
    [Fact]
    public void Colours_AreAnIdentityWithinThoseChosen()
    {
        var colourless = Filtered(new CardFilter(Colours: "C"));
        colourless.Should().Contain("Sol Ring").And.NotContain("Plains").And.NotContain("Lightning Bolt")
            .And.OnlyContain(n => Index.Value.Find(n)!.ColorIdentity == "");

        var whiteBlue = Filtered(new CardFilter(Colours: "WU"));
        whiteBlue.Should().Contain("Plains").And.Contain("Counterspell").And.Contain("Absorb").And.Contain("Sol Ring")
            .And.NotContain("Lightning Bolt").And.NotContain("Lightning Helix");
    }

    // CR 202.3: both halves of a split card, the front face of a double-faced one, X as 0.
    [Theory]
    [InlineData("Fire // Ice", 4)]
    [InlineData("Delver of Secrets // Insectile Aberration", 1)]
    [InlineData("Fireball", 1)]
    [InlineData("Emrakul, the Promised End", 7)]
    [InlineData("Forest", 0)]
    public void ManaValue_IsTheCardDatas_SevenAndUpTogether(string card, int bucket)
    {
        Filtered(new CardFilter(ManaValues: 1 << bucket)).Should().Contain(card);
        Filtered(new CardFilter(ManaValues: 0xFF & ~(1 << bucket))).Should().NotContain(card);
    }
}
