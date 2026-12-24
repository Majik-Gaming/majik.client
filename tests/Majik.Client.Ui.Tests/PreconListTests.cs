using Majik.Client.Presentation.Precons;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Session.Precons;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

/// <summary>"Get precon decks" without the screen: which decks are listed and in what order, what
/// "Add" does, and what is said. Every deck here is invented.</summary>
public sealed class PreconListTests : IDisposable
{
    private const string Legend = "Isamaru, Hound of Konda";
    private const string LongName = "The Invented Deck Whose Name Goes On And On Past Forty Letters";

    private readonly string _folder = Directory.CreateTempSubdirectory("majik-precon-ui-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static PreconEntry Entry(string name, string code = "AAA", string? released = "2024-01-02") =>
        new(name.Replace(" ", "").Replace("'", ""), name, code, released == null ? null : DateOnly.Parse(released));

    private static IReadOnlyList<PreconRow> Rows(IReadOnlyList<ReadyPrecon> ready, params PreconEntry[] decks) =>
        PreconList.Rows(new PreconIndex(decks, 0), ready);

    [Fact]
    public void ReadyDecksComeFirst_ThenTheRest_EachNewestFirst()
    {
        var rows = Rows([new("Old Ready", "AAA"), new("New Ready", "BBB"), new("Newest", "ZZZ")],
            Entry("Newest", "AAA", "2030-01-01"), // the ready one of this name is another set's
            Entry("Old Ready", "AAA", "2020-01-01"),
            Entry("Undated", "AAA", null),
            Entry("New Ready", "BBB", "2025-01-01"),
            Entry("Older", "AAA", "2019-01-01"));

        rows.Select(r => r.Entry.Name).Should().Equal("New Ready", "Old Ready", "Newest", "Older", "Undated");
        rows.Where(r => r.Ready).Select(r => r.Entry.Name).Should().Equal("New Ready", "Old Ready");
    }

    [Fact]
    public void ACollectorsEdition_IsLeftOutOnlyWhereItsDeckIsListed()
    {
        var rows = Rows([],
            Entry("Pack"), Entry("Pack Collector's Edition"),
            Entry("Blitz (Invented)"), Entry("Blitz Collector's Edition (Invented)"),
            Entry("Alone Collector's Edition"),
            Entry("Twin", "AAA"), Entry("Twin Collector's Edition", "BBB"), Entry("Twin", "BBB"),
            Entry("Twin", "CCC"));

        rows.Select(r => r.Label).Should().BeEquivalentTo("Pack (AAA)", "Blitz (Invented) (AAA)",
            "Alone Collector's Edition (AAA)", "Twin (AAA)", "Twin (BBB)", "Twin (CCC)");
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("invented HOUNDS", true)]
    [InlineData("hounds 2024", true)]
    [InlineData("aaa", true)]
    [InlineData("hounds 2023", false)]
    public void ASearchFindsEveryWordInTheNameSetOrYear(string search, bool found) =>
        Rows([], Entry("Invented Hounds"))[0].Matches(search).Should().Be(found);

    [Fact]
    public void TheShippedListOfReadyDecks_IsReadAndNamesEachDeckOnce()
    {
        PreconList.KnownReady.Should().NotBeEmpty().And.OnlyHaveUniqueItems();
        PreconList.KnownReady.Should().OnlyContain(r => r.Name == r.Name.Trim() && r.Name.Length > 0 && r.Code.Length >= 3);
    }

    // ── What "Add" does ─────────────────────────────────────────────────

    private static DeckImportResult Checked(string name, string land = "Plains", int refused = 0, int unknown = 0)
    {
        var main = new List<DeckListLine> { new(1, Legend), new(99 - unknown, land) };
        var unknownLines = unknown > 0 ? [new DeckListLine(unknown, "Zzyzx of Nowhere")] : new List<DeckListLine>();
        var refusedCards = refused > 0 ? [new RefusedImportCard("Some Card", refused, "not yet")] : new List<RefusedImportCard>();
        return new DeckImportResult([.. main, .. unknownLines], [], [], unknownLines, [], refusedCards, [], null)
        {
            Format = MatchFormat.Commander,
            Name = DeckName.Shorten(name),
            Commanders = [new CommanderCard(Legend, "W")],
        };
    }

    [Fact]
    public void ADeckWithTheSameCards_IsHeld_WhateverItIsCalled()
    {
        var library = new DeckLibrary(_folder);
        var held = library.Rename(library.Add(Checked("Invented Hounds")).Id, "My own name");

        PreconAdd.Decide(Checked("Invented Hounds"), library, "Invented Hounds", null)
            .Should().Be(new PreconDecision(PreconStep.Held, held));
        library.Held(Checked("Invented Hounds", "Swamp")).Should().BeNull();
    }

    [Fact]
    public void ADeckOfTheSameShortenedName_IsAskedAbout_AndTheCopyLeavesItAsItIs()
    {
        var library = new DeckLibrary(_folder);
        var mine = library.Add(Checked(LongName, "Swamp"));
        mine.Name.Length.Should().BeLessThanOrEqualTo(DeckLibrary.MaxNameLength);
        var file = File.ReadAllText(Path.Combine(_folder, mine.Id + ".json"));

        var list = Checked(LongName);
        PreconAdd.Decide(list, library, LongName, null).Should().Be(new PreconDecision(PreconStep.Ask, mine));
        // The file's name may differ from the index's: either marks it.
        PreconAdd.Decide(Checked("Another"), library, LongName, null).Step.Should().Be(PreconStep.Ask);
        PreconList.InLibrary(Entry(LongName), library.Decks, new Dictionary<string, string>()).Should().BeTrue();

        var copy = library.Add(list);
        copy.Id.Should().NotBe(mine.Id);
        copy.Name.Should().NotBe(mine.Name);
        File.ReadAllText(Path.Combine(_folder, mine.Id + ".json")).Should().Be(file);
    }

    [Fact]
    public void ADeckAddedFromThePrecon_IsKnownAfterARenameAndAChange()
    {
        var library = new DeckLibrary(_folder);
        var added = new AddedPrecons(Path.Combine(_folder, "cache"));
        var mine = library.Rename(library.Add(Checked("Invented Hounds", "Swamp")).Id, "Changed");
        added.Remember("InventedHounds", mine.Id); // the file name Entry gives it

        var id = new AddedPrecons(Path.Combine(_folder, "cache")).DeckFor("InventedHounds");
        PreconAdd.Decide(Checked("Invented Hounds"), library, "Invented Hounds", id)
            .Should().Be(new PreconDecision(PreconStep.Ask, mine));
        PreconList.InLibrary(Entry("Invented Hounds"), library.Decks, added.All()).Should().BeTrue();

        library.Delete(mine.Id);
        PreconAdd.Decide(Checked("Invented Hounds"), library, "Invented Hounds", id).Step.Should().Be(PreconStep.Add);
        PreconList.InLibrary(Entry("Invented Hounds"), library.Decks, added.All()).Should().BeFalse();
    }

    [Fact]
    public void OfTwoEditionsOfOneName_OnlyTheOneAddedIsMarked()
    {
        var library = new DeckLibrary(_folder);
        var added = new AddedPrecons(Path.Combine(_folder, "cache"));
        var first = Entry("Twin", "AAA") with { FileName = "Twin_AAA" };
        var second = Entry("Twin", "BBB") with { FileName = "Twin_BBB" };
        added.Remember(first.FileName, library.Add(Checked("Twin", "Swamp")).Id);

        PreconList.InLibrary(first, library.Decks, added.All()).Should().BeTrue();
        PreconList.InLibrary(second, library.Decks, added.All()).Should().BeFalse();
        // Another deck of the same name is still asked about.
        PreconAdd.Decide(Checked("Twin"), library, "Twin", added.DeckFor(second.FileName)).Step.Should().Be(PreconStep.Ask);
        added.Remember(second.FileName, library.Add(Checked("Twin")).Id);
        PreconList.InLibrary(second, library.Decks, added.All()).Should().BeTrue();
        library.Decks.Select(d => d.Name).Should().BeEquivalentTo("Twin", "Twin 2");
    }

    [Fact]
    public void AFullMemoryOfLongNames_IsStillRead()
    {
        var added = new AddedPrecons(_folder);
        File.WriteAllText(Path.Combine(_folder, "added.json"), System.Text.Json.JsonSerializer.Serialize(
            Enumerable.Range(0, 500).ToDictionary(i => $"{i:000}" + new string('x', 117), _ => Guid.NewGuid().ToString("N"))));
        added.Remember("last", "1");
        added.DeckFor("last").Should().Be("1");
        added.All().Should().HaveCount(500);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("")]
    public void ADamagedMemory_IsEmpty_AndIsWrittenAgain(string content)
    {
        File.WriteAllText(Path.Combine(_folder, "added.json"), content);
        var added = new AddedPrecons(_folder);
        added.DeckFor("x").Should().BeNull();
        added.Remember("x", "1");
        added.DeckFor("x").Should().Be("1");
        Directory.GetFiles(_folder).Should().ContainSingle();
    }

    [Fact]
    public void AMemoryThatCannotBeWritten_IsOnlyForgotten()
    {
        var inTheWay = Path.Combine(_folder, "a-file");
        File.WriteAllText(inTheWay, "");
        var added = new AddedPrecons(inTheWay);
        added.Remember("x", "1");
        added.DeckFor("x").Should().BeNull();
    }

    // ── What is said ────────────────────────────────────────────────────

    [Fact]
    public void WhatWasAdded_SaysHowManyCardsCanBePlayedAndWhereTheRestAre()
    {
        PreconCopy.Added("Hounds", Checked("Hounds"), 2).Should().Be("Added Hounds. All 100 cards can be played in a game of 2 players.");
        PreconCopy.Added("Hounds", Checked("Hounds", refused: 41), 4).Should()
            .Be("Added Hounds. 59 of 100 cards can be played in a game of 4 players. The other 41 are under \"To fix\" in the deck builder.");
        PreconCopy.AlreadyThere("Hounds", Checked("Hounds", refused: 1), 4).Should()
            .Be("Already in My decks as Hounds. 99 of 100 cards can be played in a game of 4 players. The other 1 is under \"To fix\" in the deck builder.");
        PreconCopy.Added("Hounds", Checked("Hounds", unknown: 1), 2).Should()
            .Contain("99 of 100 cards can be played in a game of 2 players. The other 1 is under \"To fix\"").And.Contain("Unknown: Zzyzx of Nowhere.");
        var problems = Checked("Hounds") with { Problems = ["a", "b", "c", "d", "e"] };
        PreconCopy.Added("Hounds", problems, 2).Should().Be("Added Hounds. No game can start with it yet.\nThe deck check says: a, b, c and 2 more");
    }

    [Theory]
    [InlineData(PreconFailure.Offline, "MTGJSON could not be reached.")]
    [InlineData(PreconFailure.TimedOut, "MTGJSON did not answer in time.")]
    [InlineData(PreconFailure.HttpError, "MTGJSON answered with an error (503).")]
    [InlineData(PreconFailure.WrongChecksum, "The download arrived damaged: it does not match its checksum.")]
    [InlineData(PreconFailure.TooLarge, "The download is larger than it should be, so it was not taken.")]
    [InlineData(PreconFailure.Malformed, "The download could not be read.")]
    [InlineData(PreconFailure.NotSaved, "The download could not be saved on this computer.")]
    public void EveryFailure_HasPlainWords(PreconFailure failure, string words)
    {
        var none = new PreconAnswer<PreconIndex>(null, null, failure, 503);
        PreconCopy.Failed(none).Should().Be(words);
        var old = new PreconAnswer<PreconIndex>(new PreconIndex([], 0),
            new DateTimeOffset(2026, 3, 9, 12, 0, 0, TimeSpan.Zero), failure, 503);
        PreconCopy.Old(old).Should().Be($"{words} This is the copy saved on 9 March 2026.");
    }
}
