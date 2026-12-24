using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Tests;

/// <summary>The deck builder's write: any deck, unfinished included, and never over what another
/// run wrote.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class DeckSaveTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "majik-decks-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static SavedDeck New(string name = "Ghalta", params DeckListLine[] main) =>
        new(Guid.NewGuid().ToString("N"), name, "commander", [], main, []);

    private string PathOf(SavedDeck deck) => Path.Combine(_folder, deck.Id + ".json");

    private SavedDeck Read(string id) => new DeckLibrary(_folder).Find(id)!;

    [Fact]
    public void ANewDeck_IsWritten_UnfinishedAsItIs_AndATakenNameIsNumbered()
    {
        var library = new DeckLibrary(_folder);

        var first = library.Save(New("Ghalta", new DeckListLine(1, "Forest")), was: null);
        var second = library.Save(New("Ghalta"), was: null);

        first.Name.Should().Be("Ghalta");
        second.Name.Should().Be("Ghalta 2");
        Read(first.Id).Main.Should().Equal(new DeckListLine(1, "Forest"));
        Read(second.Id).Main.Should().BeEmpty();
    }

    [Fact]
    public void AnEdit_IsWrittenOverTheDeck_AndADeckEmptiedToNothingLoadsAgain()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(New("G", new DeckListLine(1, "Forest")), null);

        var saved = library.Save(DeckEdit.RemoveOne(was, "Forest"), was);

        saved.Id.Should().Be(was.Id);
        saved.Name.Should().Be("G");
        var read = new DeckLibrary(_folder);
        read.Problems.Should().BeEmpty();
        read.Decks.Should().ContainSingle().Which.Main.Should().BeEmpty();
    }

    [Fact]
    public void ARenameElsewhere_IsKept()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(New("G"), null);
        new DeckLibrary(_folder).Rename(was.Id, "Hounds");

        var saved = library.Save(DeckEdit.Add(was, "Forest"), was);

        saved.Id.Should().Be(was.Id);
        Read(was.Id).Name.Should().Be("Hounds");
    }

    [Fact]
    public void AFileChangedByAnotherRun_IsNotWrittenOver_AndTheEditIsASecondDeck()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(New("G", new DeckListLine(5, "Forest")), null);
        var other = new DeckLibrary(_folder);
        other.Save(DeckEdit.Add(other.Find(was.Id)!, "Plains"), other.Find(was.Id));
        var theirs = File.ReadAllText(PathOf(was));

        var mine = library.Save(DeckEdit.Add(was, "Island"), was);

        mine.Id.Should().NotBe(was.Id);
        mine.Name.Should().Be("G 2");
        File.ReadAllText(PathOf(was)).Should().Be(theirs);
        Read(mine.Id).Main.Select(l => l.Name).Should().Equal("Forest", "Island");
        library.Decks.Select(d => d.Name).Should().Equal("G", "G 2");
    }

    [Fact]
    public void ADeletedFile_IsNotBroughtBack_AndTheEditIsKeptAsANewDeck()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(New("G"), null);
        new DeckLibrary(_folder).Delete(was.Id);

        var mine = library.Save(DeckEdit.Add(was, "Forest"), was);

        mine.Id.Should().NotBe(was.Id);
        mine.Name.Should().Be("G 2");
        File.Exists(PathOf(was)).Should().BeFalse();
        Directory.GetFiles(_folder).Should().ContainSingle();
    }

    [Fact]
    public void AFileThatCanNoLongerBeRead_IsLeft_AndTheEditIsKeptAsANewDeck()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(New("G"), null);
        File.WriteAllText(PathOf(was), """{"version":9}""");

        var mine = library.Save(DeckEdit.Add(was, "Forest"), was);

        mine.Id.Should().NotBe(was.Id);
        File.ReadAllText(PathOf(was)).Should().Be("""{"version":9}""");
    }

    [Fact]
    public void AFortyCharacterName_StillGetsItsNumber_AndFits()
    {
        var library = new DeckLibrary(_folder);
        var name = new string('a', DeckLibrary.MaxNameLength);
        var was = library.Save(New(name), null);
        new DeckLibrary(_folder).Delete(was.Id);

        var mine = library.Save(was, was);

        mine.Name.Should().Be(new string('a', DeckLibrary.MaxNameLength - 3) + "… 2");
    }

    [Fact]
    public void AFolderThatIsReadOnly_FailsTheWrite_AndChangesNothing()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(New("G", new DeckListLine(1, "Forest")), null);
        var before = File.ReadAllText(PathOf(was));
        if (OperatingSystem.IsWindows()) File.SetAttributes(PathOf(was), FileAttributes.ReadOnly);
        else File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            library.Invoking(l => l.Save(DeckEdit.Add(was, "Plains"), was)).Should().Throw<UnauthorizedAccessException>();
        }
        finally
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(PathOf(was), FileAttributes.Normal);
            else File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.ReadAllText(PathOf(was)).Should().Be(before);
        library.Find(was.Id)!.Main.Should().Equal(new DeckListLine(1, "Forest"));
        Directory.GetFiles(_folder).Should().ContainSingle();
        library.Save(DeckEdit.Add(was, "Plains"), was).Id.Should().Be(was.Id, "the next try writes the same deck");
    }

    [Fact]
    public void AWriteThatFailsHalfWay_LeavesTheOldFile_AndNoTemporaryOne()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(New("G", new DeckListLine(1, "Forest")), null);
        var before = File.ReadAllText(PathOf(was));
        library.Put = (stream, bytes) =>
        {
            stream.Write(bytes.AsSpan(0, bytes.Length / 2));
            throw new IOException("disk full");
        };

        library.Invoking(l => l.Save(DeckEdit.Add(was, "Plains"), was)).Should().Throw<IOException>();

        File.ReadAllText(PathOf(was)).Should().Be(before);
        Directory.GetFiles(_folder).Should().ContainSingle();
        library.Find(was.Id)!.Main.Should().Equal(new DeckListLine(1, "Forest"));
    }

    [Fact]
    public void ADeckTheNextStartWouldNotRead_IsNotWritten()
    {
        var library = new DeckLibrary(_folder);

        library.Invoking(l => l.Save(New("G", new DeckListLine(DeckListParser.MaxCards + 1, "Forest")), null)).Should().Throw<IOException>();
        library.Invoking(l => l.Save(New("G", new DeckListLine(0, "Forest")), null)).Should().Throw<IOException>();
        library.Invoking(l => l.Save(New("G") with { FormatId = "nosuch" }, null)).Should().Throw<IOException>();
        library.Invoking(l => l.Save(New("G") with { Commanders = [" "] }, null)).Should().Throw<IOException>();
        library.Invoking(l => l.Save(New("   "), null)).Should().Throw<ArgumentException>();

        (Directory.Exists(_folder) ? Directory.GetFiles(_folder) : []).Should().BeEmpty();
    }

    [Fact]
    public void ANewDeck_NeverTakesTheFileOfAnother_WhateverIdItCarries()
    {
        var library = new DeckLibrary(_folder);
        var held = library.Save(New("G", new DeckListLine(1, "Forest")), null);

        var copy = library.Save(held with { Main = [] }, null);
        var nameless = library.Save(held with { Id = "" }, null);

        new[] { held.Id, copy.Id, nameless.Id }.Should().OnlyHaveUniqueItems();
        Read(held.Id).Main.Should().Equal(new DeckListLine(1, "Forest"));
        library.Decks.Select(d => d.Name).Should().Equal("G", "G 2", "G 3");
    }

    [Fact]
    public void WithNoFolder_DecksAreHeldForTheRun()
    {
        var library = new DeckLibrary(null);
        var was = library.Save(New("G"), null);

        var saved = library.Save(DeckEdit.Add(was, "Forest"), was);

        library.Decks.Should().ContainSingle().Which.Should().Be(saved);
    }

    [Fact]
    public void AnUnknownCard_IsKeptByteForByte()
    {
        var library = new DeckLibrary(_folder);
        const string Odd = "Nosuch Card  \u00C6 \u4E00";

        var saved = library.Save(New("G", new DeckListLine(2, Odd)), null);
        var edited = Read(saved.Id);
        new DeckLibrary(_folder).Save(DeckEdit.Add(edited, "Forest"), edited);

        Read(saved.Id).Main.Should().Contain(new DeckListLine(2, Odd));
    }

    [Fact]
    public void ADeckHoldingARefusedCard_IsSavedAndReloaded_AndNoPlayableDeckComesFromIt()
    {
        var library = new DeckLibrary(_folder);
        var deck = DeckEdit.SetCommander(New("G"), "Ghalta, Primal Hunger");
        deck = DeckEdit.SetCount(DeckEdit.Add(deck, "Black Lotus"), "Forest", 98);

        var saved = library.Save(deck, null);

        var read = Read(saved.Id);
        read.Main.Select(l => l.Name).Should().Contain("Black Lotus");
        DeckImport.Check(read, MatchFormat.Commander, 4).Deck.Should().BeNull();
    }
}
