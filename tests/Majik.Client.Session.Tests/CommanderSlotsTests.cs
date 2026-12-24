using Majik.Client.Session.Decks;
using Majik.Client.Session.Scripting;
using Majik.Core.Rules;

namespace Majik.Client.Session.Tests;

/// <summary>Two commanders and a companion (deck builder): which cards the engine takes for each
/// slot, and a deck that has them imported, saved, loaded and played. The lists are invented.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class CommanderSlotsTests : IDisposable
{
    private const string Akiri = "Akiri, Line-Slinger";
    private const string Bruse = "Bruse Tarl, Boorish Herder";
    private const string Rograkh = "Rograkh, Son of Rohgahh";
    private const string Background = "Raised by Giants";
    private const string Lurrus = "Lurrus of the Dream-Den";
    private const string Zirda = "Zirda, the Dawnwaker"; // red and white, as the pair

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "majik-slots-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static PoolAnswers Engine => PoolAnswers.Shared;

    // CR 702.124h (partner), i (partner with a text), j (partner with), k (friends forever),
    // m (choose a Background), n (Doctor's companion).
    [Theory]
    [InlineData("Thrasios, Triton Hero", "Tymna the Weaver")]
    [InlineData("Abby, Merciless Soldier", "Ellie, Brick Master")]
    [InlineData("Pir, Imaginative Rascal", "Toothy, Imaginary Friend")]
    [InlineData("Cecily, Haunted Mage", "Othelm, Sigardian Outcast")]
    [InlineData("Wilson, Refined Grizzly", Background)]
    [InlineData("The Tenth Doctor", "Rose Tyler")]
    public async Task APairOfEachKind_IsOffered_ChosenInEitherOrder(string one, string other)
    {
        (await Engine.PartnersOf(one)).Should().Contain(other).And.NotContain(one);
        (await Engine.PartnersOf(other)).Should().Contain(one).And.NotContain(other);
    }

    [Fact]
    public async Task OnlyThePairsTheEngineTakes_AreOffered()
    {
        (await Engine.PartnersOf("Pir, Imaginative Rascal")).Should().Equal(["Toothy, Imaginary Friend"], "it names its partner");
        (await Engine.PartnersOf("Abby, Merciless Soldier")).Should().NotContain("Kratos, Stoic Father", "two partner texts differ")
            .And.NotContain(Akiri);
        (await Engine.PartnersOf("Isamaru, Hound of Konda")).Should().BeEmpty();
    }

    // A deck can name a commander the engine does not know (a typo in a pasted list).
    [Fact]
    public async Task ACommanderTheEngineDoesNotKnow_HasNoPartner()
    {
        (await Engine.PartnersOf("No Such Commander")).Should().BeEmpty();
    }

    [Fact]
    public void ABackgroundAlone_IsRefused_InTheEnginesWords()
    {
        var result = DeckImport.Check($"Commander\n1 {Background}\n\nDeck\n99 Forest", seats: 4);

        result.Problems.Should().Contain(p => p.Contains("only as the second commander"));
        result.Deck.Should().BeNull();
    }

    [Fact]
    public async Task TheCompanions_AreTheCardsTheEngineTakesOutside()
    {
        var companions = await Engine.Companions();

        companions.Should().Contain(Lurrus).And.NotContain("Isamaru, Hound of Konda").And.NotContain("Plains");
    }

    [Fact]
    public async Task ACancelledLook_IsAskedAgain_AndAFinishedOneIsKept()
    {
        var pool = new PoolAnswers(() => ["A", "B"], _ => false, (_, _) => [], check: (_, _) => [], legendary: _ => true);
        using var gone = new CancellationTokenSource();
        gone.Cancel();

        var cancelled = pool.PartnersOf("A", gone.Token);
        await FluentActions.Awaiting(() => cancelled).Should().ThrowAsync<OperationCanceledException>();
        var asked = pool.PartnersOf("A");

        (await asked).Should().BeEquivalentTo("A", "B");
        pool.PartnersOf("A").Should().BeSameAs(asked, "kept per commander");
    }

    [Fact]
    public void APastedPairAndCompanion_ComeInUnchanged()
    {
        var text = $"Commander\n1 {Akiri}\n1 {Bruse}\n\nDeck\n98 Plains\n\nSideboard\n1 {Zirda}\n";

        var first = DeckImport.Check(text, MatchFormat.Commander, seats: 4);
        var again = DeckImport.Check(DeckListWriter.Write(first.ToSavedDeck()), MatchFormat.Commander, seats: 4);

        foreach (var read in new[] { first, again })
        {
            read.Commanders.Select(c => c.Name).Should().Equal(Akiri, Bruse);
            read.Sideboard.Should().Equal(new DeckListLine(1, Zirda));
            read.MainCount.Should().Be(100);
            read.Problems.Should().NotContain(p => p.Contains("cannot both be commanders") || p.Contains("colour identity of"));
        }
    }

    // A precon list comes checked as it stands (CR 903.3: two commanders, both in the deck).
    [Fact]
    public void APreconWithTwoCommanders_ComesInWithBoth_AndIsNotMarkedWrong()
    {
        var list = new ParsedDeckList("Invented Pair", [new(98, "Plains"), new(1, Akiri), new(1, Bruse)], [], [], [], true)
        {
            Commanders = [Akiri, Bruse],
        };

        var result = DeckImport.Check(list, MatchFormat.Commander, 4);

        result.Problems.Should().BeEmpty();
        result.Deck!.Commanders.Should().Equal(Akiri, Bruse);
    }

    [Fact]
    public void TheEdits_KeepTheOtherCommander_AndDropNoSideboard()
    {
        var one = new SavedDeck("", "D", "commander", [Akiri], [new(1, Akiri), new(1, "Plains")], []);

        var pair = DeckEdit.SetSecondCommander(one, Bruse);
        var changed = DeckEdit.SetSecondCommander(pair, Rograkh, replacing: Akiri);
        var removed = DeckEdit.RemoveOne(pair, Akiri);

        pair.Commanders.Should().Equal(Akiri, Bruse);
        changed.Commanders.Should().Equal(Rograkh, Bruse);
        changed.Main.Select(l => l.Name).Should().Contain(Akiri, "the old one stays as a card");
        removed.Commanders.Should().Equal(Bruse);
        DeckEdit.SetSecondCommander(pair, Rograkh).Should().BeSameAs(pair, "never three (CR 702.124g)");

        var held = DeckEdit.SetCompanion(one, Lurrus);
        held.Sideboard.Should().Equal(new DeckListLine(1, Lurrus));
        DeckEdit.SetCompanion(held, "Kaheera, the Orphanguard").Sideboard.Should().Equal(new DeckListLine(1, "Kaheera, the Orphanguard"));
        var two = one with { Sideboard = [new(1, "Forest"), new(1, "Island")] };
        DeckEdit.SetCompanion(two, Lurrus).Should().BeSameAs(two);
    }

    // The file is the version-1 file the previous client reads: the same parts, two names among
    // the commanders, one card in the sideboard.
    [Fact]
    public void APairAndACompanion_AreSavedAndReadBack_InTheSameFileFormat()
    {
        var saved = new DeckLibrary(_folder).Save(new SavedDeck("", "Pair", "commander", [Akiri, Bruse],
            [new(1, Akiri), new(1, Bruse), new(98, "Plains")], [new(1, Lurrus)]), null);

        var read = new DeckLibrary(_folder).Find(saved.Id)!;

        read.Commanders.Should().Equal(Akiri, Bruse);
        read.Sideboard.Should().Equal(new DeckListLine(1, Lurrus));
        var file = File.ReadAllText(Path.Combine(_folder, saved.Id + ".json"));
        System.Text.Json.JsonDocument.Parse(file).RootElement.EnumerateObject().Select(p => p.Name)
            .Should().Equal("version", "name", "format", "commanders", "main", "sideboard");
        file.Should().Contain("\"version\": 1");
    }

    [Fact]
    public async Task ASavedPair_IsDealtToFourSeats_AndBotsPlayIt_FromTheCommandZone()
    {
        var library = new DeckLibrary(_folder);
        var saved = library.Save(new SavedDeck("", "Pair", "commander", [Akiri, Bruse],
            [new(1, Akiri), new(1, Bruse), new(49, "Plains"), new(49, "Mountain")], []), null);
        var deck = DeckImport.Check(new DeckLibrary(_folder).Find(saved.Id)!, MatchFormat.Commander, 4).Deck!;
        var options = LocalGameOptions.Table("You", SeatDeck.Own(deck), [SeatDeck.Own(deck), SeatDeck.Own(deck), SeatDeck.Own(deck)], 5)
            with { Format = MatchFormat.Commander };
        var commanders = new Dictionary<Guid, string[]>();
        var cast = new HashSet<string>();

        var ended = await FullGameRunner.PlayAsync(options, new SimplePromptAnswerer(AnswerPolicy.Active, seed: 5),
            answeredWithState: (prompt, _, state) =>
            {
                foreach (var player in state.Players)
                {
                    commanders.TryAdd(player.Id, (player.Commanders ?? []).Select(c => c.Name).Order().ToArray());
                    if (player.Id != prompt.PlayerId)
                        foreach (var card in player.Battlefield.Cards) cast.Add(card.Name);
                }
            });

        ended.Outcome.Should().NotBe(GameOutcome.Faulted);
        commanders.Should().HaveCount(4);
        commanders.Values.Should().AllSatisfy(c => c.Should().Equal(Akiri, Bruse));
        cast.Should().Contain([Akiri, Bruse], "a bot casts both of its commanders");
    }
}
