using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Tests;

/// <summary>A pasted list opened in the deck builder: saved as a deck whatever the engine refuses of
/// it, with everything it does not carry named (project item 354089837).</summary>
public class PastedDeckForTheBuilderTests : IDisposable
{
    private const string Legend = "Isamaru, Hound of Konda";

    private readonly string _folder = Directory.CreateTempSubdirectory("majik-pasted-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    private SavedDeck Keep(DeckImportResult result) => new DeckLibrary(_folder).Save(result.ToSavedDeck(), null);

    [Fact]
    public void AListOfAHundredUnknownNames_IsKept_EveryOneOfThem()
    {
        var text = string.Join('\n', Enumerable.Range(1, 100).Select(i => $"1 No Such Card {i}"));

        var result = DeckImport.Check(text);

        result.CanOpen.Should().BeTrue();
        Keep(result).Main.Should().HaveCount(100).And.Contain(new DeckListLine(1, "No Such Card 57"));
        new DeckLibrary(_folder).Decks.Should().ContainSingle().Which.Main.Should().HaveCount(100);
    }

    [Fact]
    public void AListOfOnlyACommanderSection_OpensAsACommanderDeck()
    {
        var result = DeckImport.Check($"Commander\n1 {Legend}", MatchFormat.Modern);

        var deck = Keep(result);

        deck.FormatId.Should().Be(MatchFormat.Commander.Id);
        deck.Commanders.Should().Equal(Legend);
        deck.Main.Should().Equal(new DeckListLine(1, Legend));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FiveHundredCards_AreAllKept_AndTheOnesPastThatAreNamed(string end)
    {
        var whole = string.Join(end, "250 Mountain", "250 Plains");

        var full = DeckImport.Check(whole);
        var over = DeckImport.Check(whole + end + "1 Forest");

        full.Unreadable.Should().BeEmpty();
        Keep(full).Main.Sum(l => l.Count).Should().Be(500);
        over.Unreadable.Should().Equal("1 Forest");
        over.MainCount.Should().Be(500);
    }

    [Fact]
    public void OnlyTheTextThatWasRead_CanBeOpened()
    {
        DeckImport.Check("hello").CanOpen.Should().BeFalse();
        DeckImport.Check("Sideboard\n1 Mountain").CanOpen.Should().BeTrue("a sideboard is cards too");
    }

    [Fact]
    public void ACardInDeckAndSideboard_UnderTwoSpellings_EndsAsOneLineOfEach()
    {
        var result = DeckImport.Check("1 lightning bolt\n2 Lightning Bolt\n\nSideboard\n1 LIGHTNING BOLT\n1 Lightning Bolt");

        var deck = Keep(result);

        deck.Main.Should().Equal(new DeckListLine(3, "Lightning Bolt"));
        deck.Sideboard.Should().Equal(new DeckListLine(2, "Lightning Bolt"));
    }

    [Fact]
    public void CardsLeftOutOfTheDeck_AreNamed()
    {
        var result = DeckImport.Check("1 Mountain\n\nMaybeboard\n2 Shock\n\nTokens\n1 Goblin Token");

        result.LeftOut.Should().Equal(new DeckListLine(2, "Shock"), new DeckListLine(1, "Goblin Token"));
        result.Notes.Should().Contain(n => n.Contains("Maybeboard") && n.Contains("2 Shock"))
            .And.Contain(n => n.Contains("Tokens") && n.Contains("1 Goblin Token"));
    }
}
