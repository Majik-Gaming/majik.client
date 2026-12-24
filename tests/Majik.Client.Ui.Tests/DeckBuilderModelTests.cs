using System.Diagnostics;
using Majik.Client.Presentation.Cards;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Ui.Tests;

/// <summary>The deck builder's screen without the screen: what it searches, what it shows, when it
/// saves. The engine's answers are scripted; the card index is the real one.</summary>
public class DeckBuilderModelTests : IDisposable
{
    private const string Legend = "Isamaru, Hound of Konda";
    private const string Bear = "Grizzly Bears";

    private readonly FakeTimeProvider _time = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("majik-builder-model-").FullName;
    private readonly ScriptedEngine _engine = new();

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    private DeckLibrary Library() => new(_folder);

    private DeckBuilderModel Open(DeckLibrary library, SavedDeck? deck = null,
        Func<SavedDeck, SavedDeck?, SavedDeck>? save = null) => new(library, deck, 4, _engine, _time, save);

    private static void Until(DeckBuilderModel model, Func<bool> done)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            model.Tick();
            if (done()) return;
            Thread.Sleep(2);
        }
        while (sw.Elapsed < TimeSpan.FromSeconds(60));
        throw new TimeoutException("the model never got there");
    }

    private void Ready(DeckBuilderModel model) => Until(model, () => model.ResultsState == ResultsState.Ready && !model.Searching);

    [Fact]
    public void ANewDeck_AsksForACommanderFirst_AndOffersOnlyThose()
    {
        var model = Open(Library());

        Ready(model);

        model.ChoosingCommander.Should().BeTrue();
        model.Results.Should().Contain(Legend).And.NotContain(Bear);
    }

    [Fact]
    public void ANewDeck_HasNoFile_UntilItHasACommander()
    {
        var library = Library();
        var model = Open(library);
        Ready(model);

        _time.Advance(TimeSpan.FromMinutes(1));
        model.Tick();
        model.Flush().Should().BeTrue();

        library.Decks.Should().BeEmpty();
        Directory.GetFiles(_folder).Should().BeEmpty();
    }

    [Fact]
    public void ChoosingACommander_NamesTheDeck_AndShowsTheCardsThatFit()
    {
        _engine.Refuse(Legend, (Bear, "Grizzly Bears: colour identity {G} is outside"));
        var model = Open(Library());
        Ready(model);

        model.ChooseCommander(Legend);
        Ready(model);

        model.ChoosingCommander.Should().BeFalse();
        model.Deck.Name.Should().Be(Legend);
        model.Deck.Commanders.Should().Equal(Legend);
        model.Results.Should().Contain("Plains").And.NotContain(Bear);
    }

    [Fact]
    public void TheDeck_IsSavedOneSecondAfterTheLastChange_AndNotBefore()
    {
        var library = Library();
        var model = Open(library);
        model.ChooseCommander(Legend);
        _time.Advance(TimeSpan.FromMilliseconds(900));
        model.Tick();
        library.Decks.Should().BeEmpty();

        model.Add("Plains");
        _time.Advance(TimeSpan.FromMilliseconds(900));
        model.Tick();
        library.Decks.Should().BeEmpty("the second change began the second again");

        _time.Advance(TimeSpan.FromMilliseconds(100));
        model.Tick();

        Library().Decks.Should().ContainSingle().Which.Main.Should().HaveCount(2);
    }

    [Fact]
    public void Flush_SavesAtOnce_AndTheNextSaveWritesTheSameDeck()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.Flush().Should().BeTrue();
        model.SetCount("Plains", 35);
        model.Flush().Should().BeTrue();

        var saved = Library().Decks.Should().ContainSingle().Which;
        saved.Main.Sum(l => l.Count).Should().Be(36);
        model.Deck.Id.Should().Be(saved.Id);
        model.Notice.Should().BeNull();
    }

    [Fact]
    public void AnExistingDeck_IsChangedInPlace()
    {
        var library = Library();
        var kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend], [new(1, Legend), new(2, "Plains")], []), null);

        var model = Open(library, kept);
        model.RemoveOne("Plains");
        model.Flush().Should().BeTrue();

        model.ChoosingCommander.Should().BeFalse();
        Library().Decks.Should().ContainSingle().Which.Main.Should().Contain(new DeckListLine(1, "Plains"));
    }

    [Fact]
    public void AFailedWrite_IsSaid_AndTriedAgainOnlyAfterAChangeOrOnAsking()
    {
        var library = Library();
        var fail = true;
        var tries = 0;
        var model = Open(library, save: (deck, was) =>
        {
            tries++;
            return fail ? throw new IOException("The disk is full.") : library.Save(deck, was);
        });
        model.ChooseCommander(Legend);
        _time.Advance(TimeSpan.FromSeconds(1));
        model.Tick();

        model.SaveError.Should().Be("The disk is full.");
        _time.Advance(TimeSpan.FromSeconds(30));
        model.Tick();
        tries.Should().Be(1, "a failing write is not repeated every frame");
        model.Flush().Should().BeFalse("there is something left to lose");

        fail = false;
        model.Retry();

        model.SaveError.Should().BeNull();
        model.Flush().Should().BeTrue();
        Library().Decks.Should().ContainSingle();
    }

    [Fact]
    public void ADeckChangedByAnotherWindow_IsKeptAsASecondDeck_AndThePlayerIsTold()
    {
        var library = Library();
        var kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend], [new(1, Legend)], []), null);
        var model = Open(library, kept);
        Library().Save(kept with { Main = [new(1, Legend), new(7, "Plains")] }, kept);

        model.Add("Forest");
        model.Flush().Should().BeTrue();

        model.Deck.Name.Should().Be("Hounds 2");
        model.Notice.Should().Contain("Hounds 2");
        Library().Decks.Should().HaveCount(2);
    }

    [Fact]
    public void ANewerSearch_CancelsTheOlder_AndOnlyItsAnswerShows()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        Ready(model);

        for (var i = 0; i < 20; i++)
        {
            model.Search(i % 2 == 0 ? "a" : "e");
            model.Tick();
        }
        model.Search("grizzly bears");
        Ready(model);

        model.Results.Should().Equal(Bear);
    }

    [Fact]
    public void UntilTheAnswersAreIn_NothingIsOffered()
    {
        _engine.Loading = true;
        var model = Open(Library());

        Until(model, () => model.Cards != null);
        model.Tick();

        model.ResultsState.Should().Be(ResultsState.Loading);
        model.Results.Should().BeEmpty();
    }

    [Fact]
    public void ACheckThatStopped_IsSaid_AndAskedAgainOnRequest()
    {
        _engine.Failure = "out of memory";
        var model = Open(Library());

        Until(model, () => model.ResultsState == ResultsState.Failed);
        model.ResultsFailure.Should().Be("out of memory");

        _engine.Failure = null;
        model.Retry();

        _engine.Retries.Should().Be(1);
        Ready(model);
    }

    [Fact]
    public void TheDeck_IsCheckedAfterEveryChange_AndTheEnginesWordsAreShown()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.Tick();
        _engine.Asked.Should().ContainSingle().Which.Should().Be((model.Deck.Main, 4));

        _engine.Answered(model.Deck, ["deck has 1 cards; Commander takes exactly 100"],
            [new RefusedImportCard(Legend, 1, "Dash is not supported yet.")]);
        model.Tick();

        model.Verdict.State.Should().Be(VerdictState.NotReady);
        model.Verdict.Headline.Should().Be("Not ready");
        model.Verdict.Reasons.Should().Equal("deck has 1 cards; Commander takes exactly 100", $"1 {Legend}: Dash is not supported yet.");
        model.Sections[0].Rows.Should().ContainSingle().Which.Problem.Should().Be("Dash is not supported yet.");
    }

    [Fact]
    public void Checking_IsSaidOnlyAfterAQuarterOfASecond_AndTheLastAnswerStaysUntilThen()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.Tick();
        _engine.Answered(model.Deck, ["not enough cards"], []);
        model.Tick();

        model.Add("Plains");
        _engine.Checking = true;
        model.Tick();
        model.Verdict.State.Should().Be(VerdictState.NotReady);

        _time.Advance(TimeSpan.FromMilliseconds(260));
        model.Tick();

        model.Verdict.State.Should().Be(VerdictState.Checking);
        model.Verdict.Headline.Should().Be("Checking...");
    }

    [Fact]
    public void TheDeck_IsGroupedByWhatTheCardsAre_AndCounted()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.Add(Bear);
        model.SetCount("Plains", 35);
        model.Add("Lightning Bolt");
        Ready(model);

        model.Sections.Select(s => (s.Title, s.Count)).Should().Equal(("Commander", 1), ("Creatures", 1), ("Spells", 1), ("Lands", 35));
        model.CountText.Should().Be("38 / 100");
    }

    [Fact]
    public void RemovingTheCommandersLine_AsksForACommanderAgain()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.Add("Plains");

        model.RemoveOne(Legend);

        model.Deck.Commanders.Should().BeEmpty();
        model.ChoosingCommander.Should().BeTrue();
    }

    // CR 702.124 — an imported deck may have two commanders, and the builder opens it.
    [Fact]
    public void ADeckWithAPair_IsJudgedByBoth()
    {
        const string Red = "Rograkh, Son of Rohgahh", White = "Prava of the Steel Legion";
        _engine.Refuse(Red, ("Swords to Plowshares", "outside red"));
        _engine.Refuse($"{Red}+{White}", (Bear, "outside both"));
        var library = Library();
        var pair = library.Save(new SavedDeck("", "Pair", "commander", [Red, White],
            [new(1, Red), new(1, White), new(1, "Swords to Plowshares"), new(1, Bear)], []), null);
        var model = Open(library, pair);
        Ready(model);

        model.Results.Should().Contain("Swords to Plowshares").And.NotContain(Bear);
        model.Sections.Single(s => s.Title == "Commander").Rows.Select(r => r.Name).Should().BeEquivalentTo(Red, White);
        model.Sections.SelectMany(s => s.Rows).Where(r => r.Problem != null).Select(r => r.Name).Should().Equal(Bear);

        // An edit keeps both, and without the one the other judges alone.
        model.Add("Plains");
        model.Flush().Should().BeTrue();
        Library().Decks.Single().Commanders.Should().Equal(Red, White);
        model.RemoveOne(White);
        Ready(model);
        model.Results.Should().NotContain("Swords to Plowshares");
    }

    [Fact]
    public void ACardTheCheckTakesOut_IsTheSameQuestion_AndAnotherSearchIsNot()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        Ready(model);
        var question = model.ResultsQuestion;

        _engine.Drop("Plains");
        Until(model, () => !model.Results.Contains("Plains"));
        model.ResultsQuestion.Should().Be(question, "the player keeps their place in the list");

        model.Search("angel");
        Until(model, () => model.ResultsQuestion != question);
    }

    [Fact]
    public void ANewDeckThatLostItsCommanderBeforeItWasWritten_KeepsItsCards()
    {
        var full = true;
        var library = Library();
        var model = Open(library, save: (deck, was) => full ? throw new IOException("disk full") : library.Save(deck, was));
        model.ChooseCommander(Legend);
        model.SetCount("Plains", 60);
        model.Flush().Should().BeFalse();
        model.RemoveOne(Legend);

        model.Flush().Should().BeFalse("there are sixty cards to lose");
        full = false;
        model.Flush().Should().BeTrue();

        Library().Decks.Should().ContainSingle().Which.Main.Should().Equal(new DeckListLine(60, "Plains"));
    }

    [Fact]
    public void ChangingTheCommander_KeepsEveryCard_AndCanBeGivenUp()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.Add(Bear);

        model.ChangeCommander();
        model.ChoosingCommander.Should().BeTrue();
        model.CancelCommanderChange();
        model.Deck.Commanders.Should().Equal(Legend);

        model.ChangeCommander();
        model.ChooseCommander("Yargle and Multani");

        model.Deck.Commanders.Should().Equal("Yargle and Multani");
        model.Deck.Main.Select(l => l.Name).Should().Contain([Legend, Bear]);
        model.Deck.Name.Should().Be(Legend, "a new commander does not rename the deck");
    }

    [Fact]
    public void ASideboardCard_IsShown_AndCanBeRemoved()
    {
        var library = Library();
        var kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend], [new(1, Legend)], [new(2, Bear)]), null);
        var model = Open(library, kept);

        model.Sections.Last().Title.Should().Be("Sideboard");
        model.RemoveFromSideboard(Bear);
        model.RemoveFromSideboard(Bear);

        model.Deck.Sideboard.Should().BeEmpty();
    }

    [Fact]
    public void ACardShows_OnlyAfterThePointerRestsOnIt()
    {
        var model = Open(Library());

        model.Point("Plains");
        _time.Advance(TimeSpan.FromMilliseconds(150));
        model.Tick();
        model.Point("Forest");
        _time.Advance(TimeSpan.FromMilliseconds(150));
        model.Tick();
        model.Previewed.Should().BeNull("neither was rested on for long enough");

        _time.Advance(TimeSpan.FromMilliseconds(60));
        model.Tick();
        model.Previewed.Should().Be("Forest");

        model.Point("Island");
        model.Search("x");
        _time.Advance(TimeSpan.FromSeconds(1));
        model.Tick();
        model.Previewed.Should().Be("Forest", "typing is not resting on a card");
    }

    /// <summary>The engine as the model sees it, answering what the test says.</summary>
    private sealed class ScriptedEngine : IBuilderEngine
    {
        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _notAllowed = new();
        private PlayableCards? _playable;

        public bool Loading { get; set; }

        public string? Failure { get; set; }

        public int Retries { get; private set; }

        public List<(IReadOnlyList<DeckListLine> Main, int Seats)> Asked { get; } = new();

        public DeckAnswer? Answer { get; private set; }

        public bool Checking { get; set; }

        public Task<CardBrowser> Cards => CardBrowser.Shared;

        public void Refuse(string commander, params (string Card, string Why)[] cards) =>
            _notAllowed[commander] = cards.ToDictionary(c => c.Card, c => c.Why);

        public PlayableCards? Playable(int seats)
        {
            if (Loading) return null;
            if (Failure != null) return new PlayableCards(new HashSet<string>(), false, Failure);
            return _playable ??= new PlayableCards(Cards.Result.Search(new CardQuery()).ToHashSet(StringComparer.Ordinal), true);
        }

        public void Drop(string card) => _playable = new PlayableCards(Playable(4)!.Names.Where(n => n != card).ToHashSet(StringComparer.Ordinal), false);

        public void Retry(int seats) => Retries++;

        public Task<IReadOnlyDictionary<string, string>> NotAllowedWith(IReadOnlyList<string> commanders) =>
            Task.FromResult(_notAllowed.GetValueOrDefault(string.Join('+', commanders)) ?? new Dictionary<string, string>());

        public void Ask(SavedDeck deck, int seats) => Asked.Add((deck.Main, seats));

        public void Answered(SavedDeck deck, string[] problems, RefusedImportCard[] refused) =>
            Answer = new DeckAnswer(deck, 4, new DeckImportResult(deck.Main, deck.Sideboard, [], [], problems, refused, [], null), null);
    }
}
