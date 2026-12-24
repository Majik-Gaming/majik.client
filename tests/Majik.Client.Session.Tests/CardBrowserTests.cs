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
        Index.Value.Find("Wear // Tear")!.Should().Be(new IndexedCard("Wear // Tear", 3, "WR", false, "Instant", "{1}{R}"));
        Index.Value.Find("No Such Card").Should().BeNull();
    }
}
