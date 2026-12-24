using Majik.Client.Session.Decks;
using Majik.Core.Api;
using Majik.Core.Rules;

namespace Majik.Client.Session.Tests;

/// <summary>The player's own decks, kept on this computer: one file each, written whole or not at
/// all, and a file the client cannot read is reported and left as it is.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class DeckLibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "majik-decks-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static DeckImportResult Sixty(string name = "Sixty Mountains", int mountains = 60) =>
        DeckImport.Check($"About\nName {name}\n\nDeck\n{mountains} Mountain\n\nSideboard\n2 Forest");

    private static DeckImportResult Commander() =>
        DeckImport.Check("Commander\n1 Isamaru, Hound of Konda\n\nDeck\n99 Plains");

    [Fact]
    public void AnAddedDeck_IsReadBackByAnotherRun_WithEveryPart()
    {
        var added = new DeckLibrary(_folder).Add(Commander());

        var read = new DeckLibrary(_folder).Decks.Should().ContainSingle().Subject;

        read.Id.Should().Be(added.Id);
        read.Name.Should().Be(DeckImport.DefaultName);
        read.FormatId.Should().Be(MatchFormat.Commander.Id);
        read.Commanders.Should().Equal("Isamaru, Hound of Konda");
        read.Main.Should().BeEquivalentTo([new DeckListLine(1, "Isamaru, Hound of Konda"), new DeckListLine(99, "Plains")]);
        read.Sideboard.Should().BeEmpty();
    }

    [Fact]
    public void TheFile_SaysItsVersion_AndNothingOfTheImport()
    {
        var added = new DeckLibrary(_folder).Add(Sixty());

        var file = File.ReadAllText(Path.Combine(_folder, added.Id + ".json"));

        file.Should().Contain("\"version\": 1").And.Contain("\"format\": \"modern\"").And.Contain("Mountain").And.NotContain("About");
        Directory.GetFiles(_folder).Should().ContainSingle("no temporary file is left behind");
    }

    [Fact]
    public void SeveralDecks_AreHeld_AndTwoOfOneNameAreToldApart()
    {
        var library = new DeckLibrary(_folder);

        library.Add(Sixty("Red"));
        library.Add(Sixty("Red", mountains: 61));
        library.Add(Commander());

        new DeckLibrary(_folder).Decks.Select(d => d.Name).Should().Equal(DeckImport.DefaultName, "Red", "Red 2");
    }

    [Fact]
    public void TheSameListAgain_IsTheDeckAlreadyHeld()
    {
        var library = new DeckLibrary(_folder);

        var first = library.Add(Sixty("Red"));
        var again = library.Add(Sixty("Red"));

        again.Id.Should().Be(first.Id);
        library.Decks.Should().ContainSingle();
    }

    [Fact]
    public void RenameAndDelete_AreKept()
    {
        var library = new DeckLibrary(_folder);
        var red = library.Add(Sixty("Red"));
        var other = library.Add(Sixty("Other", mountains: 61));

        library.Rename(red.Id, "  Burn it  ");
        library.Delete(other.Id);

        new DeckLibrary(_folder).Decks.Should().ContainSingle().Which.Name.Should().Be("Burn it");
    }

    [Fact]
    public void ARename_ToAnEmptyName_IsRefused()
    {
        var library = new DeckLibrary(_folder);
        var deck = library.Add(Sixty("Red"));

        library.Invoking(l => l.Rename(deck.Id, "   ")).Should().Throw<ArgumentException>();

        new DeckLibrary(_folder).Decks.Single().Name.Should().Be("Red");
    }

    [Theory]
    [InlineData("""{"version":2,"name":"Later","format":"modern","main":[],"extra":true}""", "newer version")]
    [InlineData("""{"version":1,"name":"Half""", "could not be read")]
    [InlineData("""{"version":1,"name":"No main","format":"modern"}""", "could not be read")]
    [InlineData("""{"version":1,"name":"Odd","format":"nonsense","main":[{"count":1,"name":"Forest"}]}""", "could not be read")]
    [InlineData("""{"version":1,"name":"Huge","format":"modern","main":[{"count":100000,"name":"Forest"}]}""", "could not be read")]
    [InlineData("""{"version":1,"name":"Null","format":"modern","main":[null]}""", "could not be read")]
    [InlineData("null", "could not be read")]
    public void AFileThatCannotBeRead_IsReported_AndLeftAsItIs(string text, string why)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "abc.json");
        File.WriteAllText(path, text);

        var library = new DeckLibrary(_folder);
        library.Add(Sixty());

        library.Decks.Should().ContainSingle().Which.Name.Should().Be("Sixty Mountains");
        library.Problems.Should().ContainSingle().Which.Should().Match<DeckFileProblem>(p => p.File == "abc.json" && p.Why.Contains(why));
        File.ReadAllText(path).Should().Be(text);
    }

    [Fact]
    public void AFileThatBecameNewer_IsNotOverwrittenByARename()
    {
        var library = new DeckLibrary(_folder);
        var deck = library.Add(Sixty("Red"));
        var path = Path.Combine(_folder, deck.Id + ".json");
        File.WriteAllText(path, """{"version":9}""");

        library.Invoking(l => l.Rename(deck.Id, "Blue")).Should().Throw<IOException>();

        File.ReadAllText(path).Should().Be("""{"version":9}""");
        library.Problems.Should().ContainSingle();
        library.Decks.Should().BeEmpty();
    }

    [Fact]
    public void AWriteThatFails_LeavesTheOldFile()
    {
        var library = new DeckLibrary(_folder);
        var deck = library.Add(Sixty("Red"));
        var path = Path.Combine(_folder, deck.Id + ".json");
        var before = File.ReadAllText(path);
        // The deck can be read, not replaced: a read-only file on Windows, a read-only folder elsewhere.
        if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.ReadOnly);
        else File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            library.Invoking(l => l.Rename(deck.Id, "Blue")).Should().Throw<UnauthorizedAccessException>();
        }
        finally
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.Normal);
            else File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.ReadAllText(path).Should().Be(before);
        library.Decks.Single().Name.Should().Be("Red");
        Directory.GetFiles(_folder).Should().ContainSingle("no temporary file is left behind");
    }

    // Two Majik windows on one folder.
    [Fact]
    public void CommandersMarkedOnADeckAnotherRunChanged_DoNotWriteOverIt()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Add(Commander());
        var path = Path.Combine(_folder, was.Id + ".json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("99", "98", StringComparison.Ordinal));
        var changed = File.ReadAllText(path);
        var marked = DeckImport.Check(was, MatchFormat.Commander, 2, []);

        // Refused each time, not only until the new cards have been read.
        library.Invoking(l => l.Update(was, marked)).Should().Throw<IOException>().WithMessage("*changed this deck*");
        library.Invoking(l => l.Update(was, marked)).Should().Throw<IOException>();

        File.ReadAllText(path).Should().Be(changed);
        library.Decks.Single().Main.Should().Contain(new DeckListLine(98, "Plains"));
    }

    [Fact]
    public void ARenameElsewhere_IsKept_WhenACommanderIsMarked()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Add(Commander());
        new DeckLibrary(_folder).Rename(was.Id, "Hounds");

        library.Update(was, DeckImport.Check(was, MatchFormat.Commander, 2, []));

        var read = new DeckLibrary(_folder).Decks.Single();
        read.Name.Should().Be("Hounds");
        read.Commanders.Should().BeEmpty();
    }

    [Fact]
    public void ADeckDeletedElsewhere_IsNotBroughtBackByARename()
    {
        var library = new DeckLibrary(_folder);
        var deck = library.Add(Sixty("Red"));
        new DeckLibrary(_folder).Delete(deck.Id);

        library.Invoking(l => l.Rename(deck.Id, "Blue")).Should().Throw<IOException>();

        Directory.GetFiles(_folder).Should().BeEmpty();
        library.Decks.Should().BeEmpty();
    }

    [Fact]
    public void ARename_ToANameTaken_GetsANumber_AndADecksOwnNameIsFree()
    {
        var library = new DeckLibrary(_folder);
        library.Add(Sixty("Red"));
        var blue = library.Add(Sixty("Blue", mountains: 61));

        library.Rename(blue.Id, "red").Name.Should().Be("red 2");
        library.Rename(blue.Id, "RED 2").Name.Should().Be("RED 2");
    }

    [Theory]
    [InlineData("  two\twords \r\n here ", "two words here")]
    [InlineData("evil\u202Etxt.\u2066x\u200F\uFEFF", "eviltxt.x")]
    [InlineData("\u200B\u200D", "")]
    [InlineData("\0\u0007", "")]
    [InlineData("\uD83D", "")]
    [InlineData("[b]Bold[/b]", "[b]Bold[/b]")]
    [InlineData("123456789012345678901234567890123456789\U0001F600", "123456789012345678901234567890123456789")]
    [InlineData("12345678901234567890123456789012345678901234", "1234567890123456789012345678901234567890")]
    public void AName_IsOneVisibleLine_OfALengthThatFits(string written, string name)
    {
        DeckName.Clean(written).Should().Be(name);
        DeckImport.Check($"About\nName {written.ReplaceLineEndings(" ")}\n\nDeck\n60 Mountain").Name
            .Should().Be(name.Length == 0 ? DeckImport.DefaultName
                // A list's name that does not fit says so.
                : DeckName.Clean(written, int.MaxValue).Length > DeckLibrary.MaxNameLength ? name[..39] + "…" : name);
    }

    // What the import box lets through is what a file may hold: nothing saved is unreadable later.
    [Fact]
    public void TheLargestList_TheBoxTakes_IsReadBack()
    {
        var cards = string.Join('\n', Enumerable.Range(0, DeckListParser.MaxCards - 1).Select(i => $"1 Nosuch{i}card \u4E00"));
        new DeckLibrary(_folder).Add(DeckImport.Check("Commander\n1 Isamaru, Hound of Konda\n\nDeck\n" + cards));

        var library = new DeckLibrary(_folder);

        library.Problems.Should().BeEmpty();
        library.Decks.Single().Main.Should().HaveCount(DeckListParser.MaxCards);
    }

    [Fact]
    public void AFileThatIsTooLarge_OrNotText_IsReported_AndLeftAsItIs()
    {
        Directory.CreateDirectory(_folder);
        var good = """{"version":1,"name":"Caf#","format":"modern","main":[]}""";
        File.WriteAllText(Path.Combine(_folder, "large.json"), good + new string(' ', 300 * 1024));
        var latin = System.Text.Encoding.Latin1.GetBytes(good.Replace('#', '\u00E9'));
        File.WriteAllBytes(Path.Combine(_folder, "latin.json"), latin);

        var library = new DeckLibrary(_folder);

        library.Decks.Should().BeEmpty();
        library.Problems.Select(p => p.File).Should().Equal("large.json", "latin.json");
        File.ReadAllBytes(Path.Combine(_folder, "latin.json")).Should().Equal(latin);
    }

    // #4817: a card can be proved for two players and not for more. Today no card a deck may hold is,
    // so the engine's answer is a scripted one here: each of its two checks refuses Plains from three
    // seats up, one at a time.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeck_IsCheckedForTheTablesSeats_ByBothOfTheEnginesChecks(bool cards)
    {
        var real = DeckImport.EngineChecks.Real;
        var engine = cards
            ? real with { Unsupported = (names, seats) => seats > 2 && names.Contains("Plains") ? [new("Plains", "Not proved")] : [] }
            : real with { Problems = (_, _, _, seats) => seats > 2 ? [new(DeckProblemKind.NotPlayable, "Plains", "not proved")] : [] };
        var saved = new DeckLibrary(null).Add(Commander());

        DeckImportResult Saved(int seats) => DeckImport.Check(saved, MatchFormat.Commander, seats, null, engine);
        DeckImportResult Pasted(int seats) =>
            DeckImport.Check("Commander\n1 Isamaru, Hound of Konda\n\nDeck\n99 Plains", MatchFormat.Commander, null, seats, engine);

        foreach (var check in new[] { Saved, Pasted })
        {
            check(2).Deck!.Seats.Should().Be(2);
            check(4).Deck.Should().BeNull();
            (check(4).Refused.Count + check(4).Problems.Count).Should().Be(1, "the reason is said");
        }
    }

    [Fact]
    public void WithNoFolder_DecksAreHeldForTheRunOnly()
    {
        var library = new DeckLibrary(null);

        var deck = library.Add(Sixty("Red"));
        library.Rename(deck.Id, "Blue");

        library.Decks.Single().Name.Should().Be("Blue");
        library.Delete(deck.Id);
        library.Decks.Should().BeEmpty();
    }

    [Fact]
    public void ASavedDeck_IsCheckedAgainByTheEnginesOwnCheck_AtTheTablesSeats()
    {
        var saved = new DeckLibrary(_folder).Add(Commander());

        var result = DeckImport.Check(saved, MatchFormat.Commander, seats: 4);

        result.Deck.Should().NotBeNull();
        result.Deck!.Seats.Should().Be(4);
        result.Deck.Commanders.Should().Equal("Isamaru, Hound of Konda");
        result.Deck.Main.Should().HaveCount(100);
    }

    [Fact]
    public void ASavedDeck_TheEngineNowRefuses_IsNotPlayable_AndSaysWhy()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "x.json"),
            """{"version":1,"name":"Gone","format":"modern","commanders":[],"main":[{"count":59,"name":"Mountain"},{"count":1,"name":"No Such Card"}],"sideboard":[]}""");

        var result = DeckImport.Check(new DeckLibrary(_folder).Decks.Single(), MatchFormat.Modern, seats: 2);

        result.Deck.Should().BeNull();
        result.Unknown.Should().ContainSingle().Which.Name.Should().Be("No Such Card");
    }

    // A deck being built may be emptied and saved: it is a deck that can't play, not a broken file.
    [Fact]
    public void AnEmptyDeck_IsASavedDeck_ThatIsNotPlayable_AndSaysWhy()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "empty.json"), """{"version":1,"name":"New","format":"modern","main":[]}""");

        var library = new DeckLibrary(_folder);

        library.Problems.Should().BeEmpty();
        var result = DeckImport.Check(library.Decks.Should().ContainSingle().Subject, MatchFormat.Modern, seats: 2);
        result.Deck.Should().BeNull();
        result.Problems.Should().NotBeEmpty();
    }

    // The sideboard guess is for pasted Magic Online text: a saved deck is judged as stored.
    [Fact]
    public void ASavedDeckWithNoCommanderMarked_IsNotGivenOne()
    {
        var saved = new SavedDeck("s", "Cleared", "commander", [], [new(99, "Plains")], [new(1, "Isamaru, Hound of Konda")]);

        var result = DeckImport.Check(saved, MatchFormat.Commander, seats: 2);

        result.Commanders.Should().BeEmpty();
        result.Main.Should().Equal(new DeckListLine(99, "Plains"));
        result.Sideboard.Should().Equal(new DeckListLine(1, "Isamaru, Hound of Konda"));
        result.Problems.Should().Contain(p => p.Contains("no commander is named"));
    }
}
