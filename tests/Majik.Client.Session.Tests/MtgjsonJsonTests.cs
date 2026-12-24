using System.Text;
using Majik.Client.Session.Precons;

namespace Majik.Client.Session.Tests;

/// <summary>MTGJSON's deck files in its format, with invented decks only.</summary>
public class MtgjsonJsonTests
{
    private static ReadOnlyMemory<byte> Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private static string Card(string name, object count) =>
        $$"""{"name":{{System.Text.Json.JsonSerializer.Serialize(name)}},"count":{{count}},"uuid":"x"}""";

    private static ParsedDeckList Deck(string main, string commander = "", string side = "") => MtgjsonJson.ReadDeck(Bytes(
        $$$"""{"meta":{},"data":{"name":"Invented Deck","commander":[{{{commander}}}],"mainBoard":[{{{main}}}],"sideBoard":[{{{side}}}]}}"""));

    [Fact]
    public void ADeckFileBecomesTheCommandersAndOneLinePerCard()
    {
        var list = MtgjsonJson.ReadDeck(Bytes($$$"""
            {"meta":{"date":"2000-01-01"},"data":{"name":"Invented Deck","releaseDate":"2000-01-01",
              "commander":[{{{Card("First Leader", 1)}}},{{{Card("Second Leader", 1)}}}],
              "mainBoard":[{{{Card("Forest", 3)}}},{{{Card("Some Spell", 1)}}},{{{Card("Forest", 2)}}}],
              "sideBoard":[],"schemes":[],
              "planes":[{{{Card("Some Plane", 1)}}}],
              "displayCommander":[{{{Card("First Leader", 1)}}}],
              "tokens":[{"name":"Some Token"}]}}
            """));

        list.Name.Should().Be("Invented Deck");
        list.HasCommander.Should().BeTrue();
        list.Commanders.Should().Equal("First Leader", "Second Leader");
        list.Main.Should().Equal(new DeckListLine(5, "Forest"), new DeckListLine(1, "Some Spell"),
            new DeckListLine(1, "First Leader"), new DeckListLine(1, "Second Leader"));
        list.Sideboard.Should().BeEmpty();
        list.Unreadable.Should().BeEmpty();
    }

    [Fact]
    public void ASideboardIsKept_AndAReversibleCardHasOneName()
    {
        var list = Deck(Card("Twin Face // Twin Face", 1) + "," + Card("Left // Right", 1), side: Card("Spare", 2));

        list.Main.Select(l => l.Name).Should().Equal("Twin Face", "Left // Right");
        list.Sideboard.Should().Equal(new DeckListLine(2, "Spare"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("251")]
    [InlineData("1.5")]
    [InlineData("\"1\"")]
    [InlineData("null")]
    public void ABadCount_RejectsTheWholeFile(string count) =>
        FluentActions.Invoking(() => Deck(Card("Forest", 1) + "," + Card("Some Spell", count))).Should().Throw<FormatException>();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Two\nLines")]
    [InlineData("Turned\u202EAround")]
    [InlineData("Line\u2028Break")]
    public void ABadName_RejectsTheWholeFile(string name) =>
        FluentActions.Invoking(() => Deck(Card("Forest", 1) + "," + Card(name, 1))).Should().Throw<FormatException>();

    [Fact]
    public void ANameOver200Characters_RejectsTheWholeFile()
    {
        Deck(Card(new string('a', 200), 1)).Main.Should().ContainSingle();
        FluentActions.Invoking(() => Deck(Card(new string('a', 201), 1))).Should().Throw<FormatException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("<html></html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"data":[]}""")]
    [InlineData("""{"data":{}}""")]
    [InlineData("""{"data":{"mainBoard":{}}}""")]
    [InlineData("""{"data":{"mainBoard":[]}}""")]
    [InlineData("""{"data":{"mainBoard":[1]}}""")]
    [InlineData("""{"data":{"mainBoard":[{"name":null,"count":1}]}}""")]
    [InlineData("""{"data":{"mainBoard":[{"name":"\ud800","count":1}]}}""")]
    [InlineData("""{"data":{"commander":7,"mainBoard":[{"name":"Forest","count":1}]}}""")]
    public void WhatIsNoDeckFile_IsAFormatException(string json) =>
        FluentActions.Invoking(() => MtgjsonJson.ReadDeck(Bytes(json))).Should().Throw<FormatException>();

    [Fact]
    public void ADeeplyNestedFile_IsRejected()
    {
        var nested = new string('[', 100) + new string(']', 100);
        var json = $$$"""{"data":{"mainBoard":[{"name":"Forest","count":1,"x":{{{nested}}}}]}}""";
        FluentActions.Invoking(() => MtgjsonJson.ReadDeck(Bytes(json))).Should().Throw<FormatException>();
    }

    [Fact]
    public void MoreThan500EntriesOrCopies_IsRejected()
    {
        Deck(Card("Forest", 250) + "," + Card("Island", 250)).Main.Should().HaveCount(2);
        FluentActions.Invoking(() => Deck(Card("Forest", 250) + "," + Card("Island", 250), Card("Leader", 1)))
            .Should().Throw<FormatException>();
        var many = string.Join(",", Enumerable.Range(0, 501).Select(i => Card($"Card {i}", 1)));
        FluentActions.Invoking(() => Deck(many)).Should().Throw<FormatException>();
    }

    private static PreconIndex Index(params string[] entries) =>
        MtgjsonJson.ReadIndex(Bytes($$"""{"meta":{},"data":[{{string.Join(",", entries)}}]}"""));

    private static string Entry(string fileName, string name = "Invented Deck", string type = "Commander Deck",
        string date = "\"2000-02-03\"") =>
        $$"""{"code":"ZZZ","fileName":{{System.Text.Json.JsonSerializer.Serialize(fileName)}},"name":{{System.Text.Json.JsonSerializer.Serialize(name)}},"releaseDate":{{date}},"source":"x","type":"{{type}}"}""";

    [Fact]
    public void TheIndex_ListsCommanderDecksOnly()
    {
        var index = Index(Entry("One_ZZZ"), Entry("Two_ZZZ", type: "Jumpstart"), Entry("Thrée_ZZZ", type: "Theme Deck"),
            Entry("Four-4_ZZZ", "Undated", date: "null"));

        index.LeftOut.Should().Be(0);
        index.Decks.Should().Equal(new PreconEntry("One_ZZZ", "Invented Deck", "ZZZ", new DateOnly(2000, 2, 3)),
            new PreconEntry("Four-4_ZZZ", "Undated", "ZZZ", null));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("%2e%2e")]
    [InlineData("x?y")]
    [InlineData("x#y")]
    [InlineData("CON")]
    [InlineData("lpt1")]
    [InlineData("Thrée")]
    [InlineData("x\n")]
    [InlineData("")]
    public void ABadFileName_IsNotListed(string fileName)
    {
        MtgjsonJson.IsFileName(fileName).Should().BeFalse();
        var index = Index(Entry(fileName), Entry("Good"));
        index.Decks.Select(d => d.FileName).Should().Equal("Good");
        index.LeftOut.Should().Be(1);
    }

    [Fact]
    public void AFileNameMayHave120Characters_Not121()
    {
        MtgjsonJson.IsFileName(new string('a', 120)).Should().BeTrue();
        MtgjsonJson.IsFileName(new string('a', 121)).Should().BeFalse();
    }

    [Fact]
    public void ABadEntry_IsLeftOutAndCounted()
    {
        var index = Index("7", "{}", """{"type":"Commander Deck","fileName":1,"name":"x"}""",
            """{"type":"Commander Deck","fileName":"a","name":"\ud800"}""", Entry("Blank", "  \u202E "),
            Entry("Good"), Entry("Good", "Again"));

        index.Decks.Select(d => d.Name).Should().Equal("Invented Deck");
        index.LeftOut.Should().Be(6);
    }

    [Fact]
    public void ANameFromTheIndex_IsOnePlainLine_AndCut()
    {
        var index = Index(Entry("A", "[b]Bold[/b]\n\u202E[url]x"), Entry("B", new string('n', 10_000)));

        index.Decks[0].Name.Should().Be("[b]Bold[/b] [url]x", "brackets are shown as written, never read as markup");
        index.Decks[1].Name.Should().HaveLength(200);
    }

    [Fact]
    public void AnIndexOfMoreThan20000Entries_IsRejected()
    {
        var many = Enumerable.Repeat("{}", MtgjsonJson.MaxIndexEntries + 1).ToArray();
        FluentActions.Invoking(() => Index(many)).Should().Throw<FormatException>();
    }
}
