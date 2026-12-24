namespace Majik.Client.Session.Tests;

/// <summary>A downloaded precon list, checked by the engine as it stands. The lists are invented:
/// a legend and basic lands.</summary>
public class PreconDeckImportTests
{
    private const string Isamaru = "Isamaru, Hound of Konda";

    private static ParsedDeckList List(IReadOnlyList<DeckListLine> main, IReadOnlyList<string> commanders,
        IReadOnlyList<DeckListLine>? side = null) =>
        new("Invented Deck", main, side ?? [], [], [], true) { Commanders = commanders };

    private static DeckImportResult Check(ParsedDeckList list) => DeckImport.Check(list, MatchFormat.Commander, 4);

    [Fact]
    public void ALegalList_IsADeck_ForTheSeatsAsked()
    {
        var result = Check(List([new(99, "Plains"), new(1, Isamaru)], [Isamaru]));

        result.Name.Should().Be("Invented Deck");
        result.Deck!.Commanders.Should().Equal(Isamaru);
        result.Deck.Main.Should().HaveCount(100);
        result.Deck.Seats.Should().Be(4);
        result.CanKeep.Should().BeTrue();
    }

    [Theory]
    [InlineData(98)]
    [InlineData(100)]
    public void AWrongSize_IsKeptWithTheEnginesProblem(int plains)
    {
        var result = Check(List([new(plains, "Plains"), new(1, Isamaru)], [Isamaru]));

        result.Deck.Should().BeNull();
        result.Problems.Should().NotBeEmpty();
        result.CanKeep.Should().BeTrue();
        result.MainCount.Should().Be(plains + 1);
    }

    [Fact]
    public void AnUnknownCard_IsNamed_AndASideboardIsNotMoved()
    {
        var result = Check(List([new(98, "Plains"), new(1, "No Such Card"), new(1, Isamaru)], [Isamaru],
            side: [new(1, "Forest")]));

        result.Unknown.Should().Equal(new DeckListLine(1, "No Such Card"));
        result.Sideboard.Should().Equal(new DeckListLine(1, "Forest"));
        result.CanKeep.Should().BeTrue();
    }

    [Fact]
    public void ThreeCommanders_MarkNone_AndSaySo()
    {
        var result = Check(List([new(97, "Plains"), new(1, Isamaru), new(1, "Krenko, Mob Boss"), new(1, "Prava of the Steel Legion")],
            [Isamaru, "Krenko, Mob Boss", "Prava of the Steel Legion"]));

        result.Commanders.Should().BeEmpty();
        result.Notes.Should().Contain(n => n.Contains("commander section holds 3 cards"));
    }
}
