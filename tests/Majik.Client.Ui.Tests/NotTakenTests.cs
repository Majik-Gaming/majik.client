using Majik.Client.Session;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

/// <summary>What of a pasted list does not go into a deck is named, every line of it.</summary>
public class NotTakenTests
{
    [Fact]
    public void AListReadWhole_HasNothingToSay() =>
        NotTaken.From(DeckImport.Check("1 Mountain")).Should().BeEmpty();

    [Fact]
    public void EveryLineNotRead_IsListed_HoweverMany()
    {
        var lines = Enumerable.Range(1, 40).Select(i => $"nonsense {i}").ToList();

        var said = NotTaken.From(DeckImport.Check(string.Join('\n', lines)));

        said.Should().ContainSingle();
        said[0].Heading.Should().Be("40 lines were not read");
        said[0].Text.Split('\n').Should().Equal(lines);
    }

    [Fact]
    public void CardsLeftOut_AndCardsWithNoRoom_AreNamed()
    {
        var said = NotTaken.From(DeckImport.Check("1 Mountain\n\nMaybeboard\n2 Shock"), [new(3, "Forest")]);

        said.Select(s => (s.Heading, s.Text)).Should().Equal(
            ("Not part of a deck (maybeboard or tokens): 2 cards", "2 Shock"),
            ("No room, a deck holds 500 cards: 3 cards", "3 Forest"));
    }
}
