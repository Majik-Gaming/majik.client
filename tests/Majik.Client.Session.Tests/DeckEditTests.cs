using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Tests;

/// <summary>The deck builder's edits: each makes a new deck value and says nothing of what is
/// legal.</summary>
[Collection(EngineSessionCollection.Name)]
public class DeckEditTests
{
    private static SavedDeck Empty() => new("d", "D", "commander", [], [], []);

    private static SavedDeck Ghalta() => DeckEdit.SetCommander(Empty(), "Ghalta, Primal Hunger");

    [Fact]
    public void Add_AddsACopy_AndLeavesTheOldValueAsItWas()
    {
        var empty = Empty();

        var one = DeckEdit.Add(empty, "Forest");
        var two = DeckEdit.Add(one, "forest");

        empty.Main.Should().BeEmpty();
        one.Main.Should().Equal(new DeckListLine(1, "Forest"));
        two.Main.Should().Equal(new DeckListLine(2, "Forest"));
    }

    [Fact]
    public void SetCount_PutsThatMany_AndZeroRemovesTheLine()
    {
        var deck = DeckEdit.SetCount(Empty(), "Forest", 35);

        deck.Main.Should().Equal(new DeckListLine(35, "Forest"));
        DeckEdit.RemoveOne(deck, "Forest").Main.Should().Equal(new DeckListLine(34, "Forest"));
        DeckEdit.SetCount(deck, "Forest", 0).Main.Should().BeEmpty();
        DeckEdit.SetCount(deck, "Forest", -3).Main.Should().BeEmpty();
    }

    [Fact]
    public void AnEditThatChangesNothing_ReturnsTheDeckItself()
    {
        var deck = Ghalta();

        DeckEdit.RemoveOne(deck, "Forest").Should().BeSameAs(deck);
        DeckEdit.SetCount(deck, "Ghalta, Primal Hunger", 1).Should().BeSameAs(deck);
        DeckEdit.SetCommander(deck, "Ghalta, Primal Hunger").Should().BeSameAs(deck);
        DeckEdit.ClearCommander(Empty()).Commanders.Should().BeEmpty();
    }

    // A file holds no more cards than the next start reads.
    [Fact]
    public void ACount_IsNeverMoreThanAFileHolds()
    {
        var deck = DeckEdit.SetCount(DeckEdit.Add(Empty(), "Forest"), "Plains", int.MaxValue);

        deck.Main.Sum(l => l.Count).Should().Be(DeckListParser.MaxCards);
        DeckEdit.Add(deck, "Island").Should().BeSameAs(deck);
    }

    // CR 903.5a — the commander is one of the deck's cards.
    [Fact]
    public void TheCommander_IsALineOfTheDeck_AndTheOldOneStaysAsACard()
    {
        var deck = DeckEdit.SetCommander(Ghalta(), "Isamaru, Hound of Konda");

        deck.Commanders.Should().Equal("Isamaru, Hound of Konda");
        deck.Main.Select(l => l.Name).Should().Equal("Ghalta, Primal Hunger", "Isamaru, Hound of Konda");
    }

    [Fact]
    public void ACommanderInTheSideboard_IsMovedIntoTheDeck()
    {
        var saved = Empty() with { Sideboard = [new DeckListLine(1, "Ghalta, Primal Hunger")] };

        var deck = DeckEdit.SetCommander(saved, "Ghalta, Primal Hunger");

        deck.Sideboard.Should().BeEmpty();
        deck.Main.Should().Equal(new DeckListLine(1, "Ghalta, Primal Hunger"));
    }

    [Fact]
    public void RemovingTheCommandersLine_ClearsTheMark_AndClearingKeepsTheCard()
    {
        DeckEdit.RemoveOne(Ghalta(), "Ghalta, Primal Hunger").Commanders.Should().BeEmpty();
        var cleared = DeckEdit.ClearCommander(Ghalta());
        cleared.Commanders.Should().BeEmpty();
        cleared.Main.Should().Equal(new DeckListLine(1, "Ghalta, Primal Hunger"));
    }

    [Fact]
    public void ChangingTheCommander_KeepsTheCardsOutsideItsColours_EachWithTheEnginesReason()
    {
        var deck = DeckEdit.SetCount(DeckEdit.Add(Ghalta(), "Llanowar Elves"), "Forest", 5);

        var changed = DeckEdit.SetCommander(deck, "Isamaru, Hound of Konda");
        var result = DeckImport.Check(changed, MatchFormat.Commander, 2);

        changed.Main.Select(l => l.Name).Should().Contain(["Ghalta, Primal Hunger", "Llanowar Elves", "Forest"]);
        result.Problems.Should().Contain(p => p.StartsWith("Llanowar Elves:") && p.Contains("colour identity"))
            .And.Contain(p => p.StartsWith("Forest:") && p.Contains("903.5d"));
    }

    // CR 903.5b
    [Fact]
    public void ASecondCopy_GetsTheEnginesMessage_AndABasicOrACardThatSaysSoDoesNot()
    {
        var deck = DeckEdit.SetCount(Ghalta(), "Forest", 35);
        deck = DeckEdit.SetCount(deck, "Seven Dwarves", 7);
        deck = DeckEdit.SetCount(deck, "Llanowar Elves", 2);

        var problems = DeckImport.Check(deck, MatchFormat.Commander, 2).Problems;

        problems.Should().Contain(p => p.StartsWith("Llanowar Elves: 2 copies (max 1)"));
        problems.Should().NotContain(p => p.StartsWith("Forest:"));
        problems.Should().NotContain(p => p.StartsWith("Seven Dwarves:") && p.Contains("copies"));
    }

    [Fact]
    public void TheDeckSizeToFill_IsTheEnginesOwn()
    {
        MatchFormat.Commander.DeckSize.Should().Be(100);
        MatchFormat.Modern.DeckSize.Should().Be(60);
    }
}
