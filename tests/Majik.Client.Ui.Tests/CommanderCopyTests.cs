using Majik.Client.Session;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

/// <summary>How a deck's commander is worded and marked (#186).</summary>
public class CommanderCopyTests
{
    private static readonly CommanderCard A = new("Thrasios, Triton Hero", "UG");
    private static readonly CommanderCard B = new("Tymna the Weaver", "WB");

    private static DeckImportResult Deck(int marked = 0, int candidates = 2, IReadOnlyList<string>? problems = null,
        IReadOnlyList<RefusedImportCard>? refused = null) =>
        new([new DeckListLine(100, "Island")], [], [], [], problems ?? [], refused ?? [], [], Deck: null)
        {
            Format = MatchFormat.Commander,
            Commanders = new[] { A, B }.Take(marked).ToList(),
            Candidates = new[] { A, B }.Take(candidates).ToList(),
        };

    [Fact]
    public void TheHeading_AsksUntilOneIsMarked()
    {
        CommanderCopy.Heading(Deck()).Should().Be("Which legendary card is the commander?");
        CommanderCopy.Heading(Deck(candidates: 0)).Should().Be("No legendary card in the list, so no commander");
        CommanderCopy.Heading(Deck(marked: 1)).Should().Be("Commander");
        CommanderCopy.Heading(Deck(marked: 2)).Should().Be("Commanders");
        CommanderCopy.Names(Deck(marked: 2)).Should().Be("Thrasios, Triton Hero + Tymna the Weaver");
        CommanderCopy.Names(Deck()).Should().Be("No commander marked");
    }

    [Fact]
    public void TheColourIdentity_IsBothCommandersTogether()
    {
        Deck(marked: 2).CommanderColours.Should().Be("WUBG");
        CommanderCopy.Pips("WU").Should().Be("{W}{U}");
        CommanderCopy.Pips("").Should().Be("{C}");
    }

    [Fact]
    public void AClick_Marks_Unmarks_AndAThirdReplacesTheOldest()
    {
        CommanderCopy.Toggle([], "A").Should().Equal("A");
        CommanderCopy.Toggle([A], B.Name).Should().Equal(A.Name, B.Name);
        CommanderCopy.Toggle([A, B], A.Name).Should().Equal(B.Name);
        CommanderCopy.Toggle([A, B], "C").Should().Equal(B.Name, "C");
    }

    [Fact]
    public void TheReport_JudgesTheDeck_AndListsEveryDeckRule()
    {
        var problems = Enumerable.Range(1, 20).Select(i => $"Card {i}: colour identity {{R}} is outside").ToList();

        var report = ImportReport.From(Deck(marked: 1, problems: problems));

        report.Counts.Should().Be("Commander deck · 100 cards");
        report.Verdict.Should().Be("Not a legal Commander deck yet.");
        report.CanUse.Should().BeTrue("a Commander deck is held, legal or not");
        report.Sections.Single().Text.Split('\n').Should().HaveCount(20);

        ImportReport.From(Deck(marked: 1, refused: [new("Prava", 1, "Not yet proved in a game")])).Verdict
            .Should().Be("A legal Commander deck, but 1 of 100 cards can't be played yet.");
    }
}
