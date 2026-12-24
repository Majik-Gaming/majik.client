using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Tests;

/// <summary>A deck as text and as a second file, and the names the client makes.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class DeckCopyTests : IDisposable
{
    private const string Legend = "Isamaru, Hound of Konda";
    private readonly string _folder = Directory.CreateTempSubdirectory("majik-deck-copy-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static SavedDeck Deck(string[] commanders, DeckListLine[] main, DeckListLine[]? side = null, string format = "commander") =>
        new("", "D", format, commanders, main, side ?? []);

    private static IEnumerable<string> PoolNames =>
        CardPool.Value.Search(null, implementedOnly: false, int.MaxValue).Select(r => r.Name);

    private static void ShouldComeBack(SavedDeck deck)
    {
        var text = DeckListWriter.Write(deck);
        var back = DeckImport.Check(text, deck.Format);

        back.Unreadable.Should().BeEmpty(text);
        Lines(back.Main).Should().BeEquivalentTo(Lines(deck.Main));
        Lines(back.Sideboard).Should().BeEquivalentTo(Lines(deck.Sideboard));
        back.Commanders.Select(c => c.Name).Should().BeEquivalentTo(deck.Commanders.Select(PoolName));
    }

    // A list may write a two-faced card by its front; the import gives the pool's name.
    private static string PoolName(string name) => CardNames.Resolve(name) ?? name;

    // The import merges a name's lines.
    private static IEnumerable<DeckListLine> Lines(IEnumerable<DeckListLine> lines) =>
        lines.GroupBy(l => PoolName(l.Name), StringComparer.OrdinalIgnoreCase).Select(g => new DeckListLine(g.Sum(l => l.Count), g.Key));

    [Fact]
    public void EveryNameOfThePool_IsReadBackAsItself()
    {
        var names = PoolNames;
        var wrong = new List<string>();
        foreach (var name in names)
        {
            var parsed = DeckListParser.Parse(DeckListWriter.Write(Deck([], [new(1, name)])));
            if (parsed.Main is not [var line] || CardNames.Resolve(line.Name) != name) wrong.Add(name);
        }

        wrong.Should().BeEmpty();
    }

    [Fact]
    public void ADeckWithSplitAccentedAndUnknownNames_APair_ASideboard_And99OfOne_ComesBack()
    {
        ShouldComeBack(Deck(["Kytheon, Hero of Akros // Gideon, Battle-Forged"],
            [new(1, "Kytheon, Hero of Akros // Gideon, Battle-Forged"), new(1, "Fire // Ice"), new(1, "Lim-Dûl's Vault"),
                new(1, "No Such Card"), new(99, "Plains"), new(1, "Giant Killer // Chop Down")],
            [new(1, "Lurrus of the Dream-Den"), new(2, "Swords to Plowshares")]));
        ShouldComeBack(Deck(["Rograkh, Son of Rohgahh", "Prava of the Steel Legion"],
            [new(1, "Rograkh, Son of Rohgahh"), new(1, "Prava of the Steel Legion"), new(98, "Mountain")]));
        ShouldComeBack(Deck([Legend], [new(3, Legend)]));
        ShouldComeBack(Deck([], [new(4, "Lightning Bolt"), new(400, "Mountain")], [new(3, "Smash to Smithereens")], "modern"));
    }

    [Fact]
    public void AnUnfinishedCommanderDeck_WithNoCommander_AndALegendOutsideIt_ComesBackAsItIs()
    {
        ShouldComeBack(Deck([], [new(2, "Plains")], [new(1, Legend)]));
        ShouldComeBack(Deck([], []));
    }

    [Fact]
    public void EveryBuiltInDeck_ComesBack()
    {
        foreach (var name in BuiltInDecks.AllNames.Concat(BuiltInDecks.AllCommanderNames))
        {
            var commanders = BuiltInDecks.GetCommanderNames(name).ToArray();
            var main = BuiltInDecks.GetCardNames(name).GroupBy(n => n).Select(g => new DeckListLine(g.Count(), g.Key)).ToArray();
            var side = BuiltInDecks.GetSideboardNames(name).GroupBy(n => n).Select(g => new DeckListLine(g.Count(), g.Key)).ToArray();
            ShouldComeBack(Deck(commanders, main, side, commanders.Length > 0 ? "commander" : "modern"));
        }
    }

    [Fact]
    public void GeneratedDecks_ComeBack()
    {
        var names = PoolNames.ToArray();
        var random = new Random(1);
        for (var deck = 0; deck < 20; deck++)
        {
            var main = Enumerable.Range(0, 60).Select(_ => names[random.Next(names.Length)]).Distinct()
                .Select(n => new DeckListLine(random.Next(1, 5), n)).ToArray();
            ShouldComeBack(Deck([], main, [], "modern"));
        }
    }

    [Fact]
    public void ADuplicate_OfAFortyCharacterName_IsCutAtAWord_AndOfACopy_IsNumberedWhenTaken()
    {
        var library = new DeckLibrary(_folder);
        var was = library.Save(Deck([], [new(1, "Plains")]) with { Name = "Every one of my favourite hound dogs now" }, null);

        var copy = library.Duplicate(was);
        var again = library.Duplicate(was);
        var ofCopy = library.Duplicate(copy);

        copy.Name.Should().Be("Every one of my favourite hound… copy");
        again.Name.Should().Be("Every one of my favourite hound… copy 2");
        ofCopy.Name.Length.Should().BeLessThanOrEqualTo(DeckLibrary.MaxNameLength);
        new DeckLibrary(_folder).Decks.Should().HaveCount(4);
        new[] { was, copy, again, ofCopy }.Select(d => d.Id).Distinct().Should().HaveCount(4);
    }

    [Fact]
    public void ALongNameOfAPastedList_IsCutAtAWord() =>
        DeckImport.Check("About\nName Every one of my favourite hound dogs, all of them\n\nDeck\n1 Plains").Name
            .Should().Be("Every one of my favourite hound dogs…");

    [Theory]
    [InlineData("Short", 40, "Short")]
    [InlineData("Kytheon, Hero of Akros // Gideon, Battle-Forged", 40, "Kytheon, Hero of Akros // Gideon…")]
    [InlineData("one two three", 8, "one two…")]
    [InlineData("one two three", 7, "one…")]
    [InlineData("abcdefghij", 5, "abcd…")]
    public void AName_TooLong_IsCutAtAWord_AndSaysSo(string name, int most, string expected) =>
        DeckName.Shorten(name, most).Should().Be(expected);
}
