using Majik.Client.Session;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

/// <summary>How the import screen words a checked list (#185).</summary>
public class ImportReportTests
{
    private const string NotProved = "Not yet proved in a game";

    private static DeckImportResult Result(IReadOnlyList<RefusedImportCard>? refused = null, IReadOnlyList<DeckListLine>? unknown = null,
        IReadOnlyList<string>? unreadable = null, IReadOnlyList<string>? problems = null, IReadOnlyList<string>? notes = null) =>
        new([new DeckListLine(60, "Mountain")], [new DeckListLine(15, "Pyroblast")], unreadable ?? [], unknown ?? [],
            problems ?? [], refused ?? [], notes ?? [], Deck: null);

    [Fact]
    public void CardsRefusedForTheSameReason_AreOneGroupWithACount()
    {
        var report = ImportReport.From(Result(refused:
        [
            new("Goblin Guide", 4, NotProved),
            new("Ragavan, Nimble Pilferer", 4, "Dash is not supported yet."),
            new("Skullcrack", 3, NotProved),
            new("Searing Blaze", 1, NotProved),
        ]));

        report.Sections.Select(s => s.Heading).Should().Equal(
            "8 cards: Not yet proved in a game", "4 cards: Dash is not supported yet.");
        report.Sections[0].Text.Should().Be("4 Goblin Guide · 3 Skullcrack · 1 Searing Blaze");
        report.CanUse.Should().BeFalse();
        report.Verdict.Should().Be("12 of 75 cards can't be played yet, so this deck can't start a game. Take them out or swap them.");
    }

    [Fact]
    public void OneRefusedCard_IsSingular()
    {
        var report = ImportReport.From(Result(refused: [new("Skullcrack", 1, NotProved)]));

        report.Sections.Single().Heading.Should().Be("1 card: Not yet proved in a game");
        report.Verdict.Should().StartWith("1 of 75 cards can't be played yet");
    }

    [Fact]
    public void ProblemsComeBeforeRefusals_AndNothingIsDropped()
    {
        var report = ImportReport.From(Result(
            refused: [new("Skullcrack", 1, NotProved)],
            unknown: [new(2, "Definitely Not A Card")],
            unreadable: ["Goblin Guide x4"],
            problems: ["main deck has 59 cards; minimum 60"],
            notes: ["Maybeboard: 2 cards left out, not part of the deck."]));

        report.Sections.Select(s => s.Heading).Should().Equal(
            "Lines that were not understood: 1", "Unknown cards: 1", "Deck rules", "1 card: Not yet proved in a game");
        report.Sections[0].Text.Should().Be("Goblin Guide x4");
        report.Sections[1].Text.Should().Be("2 Definitely Not A Card");
        report.Sections[2].Text.Should().Be("main deck has 59 cards; minimum 60");
        report.Notes.Should().Equal("Maybeboard: 2 cards left out, not part of the deck.");
        report.Counts.Should().Be("Main deck 60 · Sideboard 15");
    }

    [Fact]
    public void ProblemsWithoutARefusedCard_SayTheDeckCannotStart()
    {
        ImportReport.From(Result(problems: ["main deck has 59 cards; minimum 60"])).Verdict
            .Should().Be("This deck can't start a game yet. Fix the list and check it again.");
    }

    [Fact]
    public void ManyUnreadableLines_AreCutWithACount()
    {
        var report = ImportReport.From(Result(unreadable: Enumerable.Range(1, 30).Select(i => $"junk {i}").ToList()));

        report.Sections.Single().Text.Split('\n').Should().HaveCount(ImportReport.MostLines + 1).And.EndWith("and 22 more");
    }

    [Fact]
    public void APlayableList_CanBeUsed()
    {
        var names = BuiltInDecks.GetCardNames(BuiltInDecks.Names[0]);
        var report = ImportReport.From(DeckImport.Check(string.Join('\n', names.GroupBy(n => n).Select(g => $"{g.Count()} {g.Key}"))));

        report.CanUse.Should().BeTrue();
        report.Verdict.Should().Be("Every card can be played.");
        report.Sections.Should().BeEmpty();
    }
}
