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
        model.CancelPick();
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

    // Deck builder 2.
    private const string Refused = "Giant Killer // Chop Down";
    private const string Why = "Adventure is not supported yet.";

    private DeckBuilderModel Built()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        Ready(model);
        return model;
    }

    private void RefuseOne() => _engine.NotWorking[Refused] = Why;

    [Fact]
    public void CardsThatDoNotWork_AreListedOnlyWithTheSwitchOff_WithTheEnginesReason()
    {
        RefuseOne();
        var model = Built();
        model.Results.Should().NotContain(Refused);

        model.WorksOnly = false;
        Ready(model);
        model.Results.Should().Contain(Refused);
        model.Look([Refused, "Plains"]);
        Until(model, () => model.NotWorking(Refused) != null);

        model.RowProblem(Refused).Should().Be(Why);
        model.RowProblem("Plains").Should().BeNull();
    }

    [Fact]
    public void ACardThatDoesNotWork_CannotBeAdded_AndIsSaidWhy()
    {
        RefuseOne();
        var model = Built();
        model.WorksOnly = false;
        Ready(model);

        model.Add(Refused);
        model.Tick();

        model.Copies(Refused).Should().Be(0);
        model.Refusal.Should().Contain(Refused).And.Contain(Why);
        model.Add("Plains");
        model.Refusal.Should().BeNull("the next card went in");
    }

    [Fact]
    public void ACardThatDoesNotWork_CannotBeACommander()
    {
        const string Legendary = "Rograkh, Son of Rohgahh";
        _engine.NotWorking[Legendary] = Why;
        var model = Open(Library());
        model.WorksOnly = false;
        Ready(model);

        model.ChooseCommander(Legendary).Should().BeFalse("the screen keeps the search");
        model.Tick();

        model.Deck.Commanders.Should().BeEmpty();
        model.Refusal.Should().Contain(Why);
    }

    [Fact]
    public void ACardNotYetChecked_WaitsForTheEnginesAnswer_BeforeItGoesIn()
    {
        var model = Built();
        _engine.Unconfirmed();
        _engine.Hold = true;

        model.Add("Plains");
        model.Tick();
        model.Copies("Plains").Should().Be(0);

        _engine.Hold = false;
        model.Tick();
        model.Copies("Plains").Should().Be(1);
    }

    // A deck from an import or an older engine keeps what it holds; it can only lose the card.
    [Fact]
    public void ADeckHoldingACardThatDoesNotWork_OpensMarked_AndItsCountOnlyGoesDown()
    {
        RefuseOne();
        var library = Library();
        var kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend], [new(1, Legend), new(2, Refused)], []), null);
        var file = File.ReadAllText(Directory.GetFiles(_folder).Single());

        var model = Open(library, kept);
        Until(model, () => model.Sections.SelectMany(s => s.Rows).Any(r => r.Problem == Why));
        model.Add(Refused);
        model.SetCount(Refused, 9).Should().BeFalse();
        model.Copies(Refused).Should().Be(2);
        File.ReadAllText(Directory.GetFiles(_folder).Single()).Should().Be(file);

        _engine.NotWorking.Clear(); // a newer engine
        var later = Open(Library(), Library().Decks.Single());
        Ready(later);
        later.Sections.SelectMany(s => s.Rows).Should().OnlyContain(r => r.Problem == null);
        File.ReadAllText(Directory.GetFiles(_folder).Single()).Should().Be(file, "the mark is not in the file");

        model.RemoveOne(Refused);
        model.Copies(Refused).Should().Be(1);
    }

    [Fact]
    public void CardsOutsideTheCommandersColours_ShowWithTheirReason_WhenTheSwitchIsOff()
    {
        _engine.Refuse(Legend, (Bear, "outside white"));
        var model = Built();

        model.AllowedOnly = false;
        Until(model, () => model.Results.Contains(Bear));

        model.RowProblem(Bear).Should().Be("outside white");
        model.Add(Bear);
        model.Copies(Bear).Should().Be(1, "only a card that does not work is kept out");
    }

    [Fact]
    public void AFilter_IsAnotherQuestion_AndOnlyTheNewestAnswerShows()
    {
        var model = Built();
        var question = model.ResultsQuestion;

        model.Filter = model.Filter with { Types = CardTypes.Instant };
        model.Tick();
        model.Filter = model.Filter with { Types = CardTypes.Land, Colours = "W" };
        Ready(model);

        model.ResultsQuestion.Should().NotBe(question);
        model.Results.Should().Contain("Plains").And.NotContain("Swords to Plowshares").And.NotContain("Island");

        model.Filter = new CardFilter(CardTypes.Battle, ManaValues: 1 << 0);
        model.Tick();
        Ready(model);
        model.Results.Should().BeEmpty();
        model.Filter.Any.Should().BeTrue();
        model.ClearFilters();
        Until(model, () => model.Results.Contains("Swords to Plowshares"));
        model.Filter.Any.Should().BeFalse();
    }

    // CR 202.3: the same curve as on deck select, from the card data's mana value.
    [Fact]
    public void TheDecksCurveColoursAndKinds_AreCounted()
    {
        var model = Built();
        model.Stats.Curve.Sum().Should().Be(1, "the commander");

        model.RemoveOne(Legend);
        model.Stats.Curve.Sum().Should().Be(0);
        model.Stats.Lands.Should().Be(0);

        model.ChooseCommander(Legend);
        model.SetCount("Plains", 40);
        foreach (var card in new[] { "Fire // Ice", "Delver of Secrets // Insectile Aberration", "Fireball", "Lightning Helix", Bear })
            model.Add(card);
        Ready(model);

        var stats = model.Stats;
        (stats.Lands, stats.Creatures, stats.Others).Should().Be((40, 3, 3));
        stats.Curve.Should().Equal(0, 3, 2, 0, 1, 0, 0, 0);
        // Deck select ends a bar earlier, at 6+.
        var tile = DeckSummary.From("d", model.Deck.Main.SelectMany(l => Enumerable.Repeat(l.Name, l.Count)).ToList(),
            CardInfoService.Shared).Curve;
        tile.Should().Equal([.. stats.Curve.Take(6), stats.Curve.Skip(6).Sum()]);
        stats.Colours.Should().Equal(('W', 2), ('U', 2), ('R', 3), ('G', 1));

        model.RemoveOne(Legend);
        model.SetCount("Plains", 0);
        model.SetCount("Fire // Ice", 0);
        model.SetCount(Bear, 99);
        model.Stats.Curve.Should().Equal(0, 2, 100, 0, 0, 0, 0, 0);

        // 6 and 7 or more are told apart, as by the filters.
        model.Add("Akroma, Angel of Wrath");
        Ready(model);
        model.Stats.Curve.Should().EndWith([0, 1]);
    }

    [Theory]
    [InlineData(false, true, true, "Only cards that work in the game and fit your commander are listed.")]
    [InlineData(false, true, false, "Only cards that work in the game are listed.")]
    [InlineData(false, false, true, "Only cards that fit your commander are listed.")]
    [InlineData(false, false, false, "")]
    [InlineData(true, false, true, "Only cards that can be a commander are listed.")]
    public void AnEmptyList_NamesOnlyTheSwitchesThatAreOn(bool commander, bool works, bool allowed, string why) =>
        BuilderCopy.NoResultsBecause(commander, works, allowed).Should().Be(why);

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
    private const string Long = "Kytheon, Hero of Akros // Gideon, Battle-Forged";

    private DeckBuilderModel Started(DeckLibrary library)
    {
        var model = Open(library);
        model.ChooseCommander(Legend);
        model.Flush().Should().BeTrue();
        return model;
    }

    private static string Cards(SavedDeck deck) => string.Join(";", deck.Commanders) + "|"
        + string.Join(";", deck.Main.Select(l => $"{l.Count} {l.Name}")) + "|" + deck.Name;

    [Fact]
    public void AnyRowOfEdits_UndoneStepByStep_GivesTheDeckAsOpened_InTheFileToo()
    {
        var library = Library();
        var opened = library.Save(new SavedDeck("", "Hounds", "commander", [Legend], [new(1, Legend), new(2, "Plains")], []), null);
        var model = Open(library, opened);
        model.Add("Forest");
        model.SetCount("Plains", 40);
        model.Rename("Dogs");
        model.Flush();
        model.RemoveOne("Forest");
        model.ChooseCommander(Bear);

        var steps = 0;
        for (; model.CanUndo; steps++) model.Undo();
        model.Flush().Should().BeTrue();

        steps.Should().Be(5, "a typed count is one step");
        Cards(model.Deck).Should().Be(Cards(opened));
        Cards(Library().Decks.Single()).Should().Be(Cards(opened));
        model.Undo();
        Cards(model.Deck).Should().Be(Cards(opened));

        while (model.CanRedo) model.Redo();
        model.Deck.Commanders.Should().Equal(Bear);
        model.Deck.Name.Should().Be("Dogs");
    }

    [Fact]
    public void UndoOfTheFirstCommander_LeavesAnEmptyDeck_ThatIsStillThereAfterARestart()
    {
        var model = Started(Library());

        model.Undo();
        model.Flush().Should().BeTrue();

        model.ChoosingCommander.Should().BeTrue();
        var held = Library().Decks.Should().ContainSingle().Which;
        held.Main.Should().BeEmpty();
        held.Commanders.Should().BeEmpty();
        held.Name.Should().Be(Legend);
    }

    [Fact]
    public void AnUndo_EndsWithTheVerdictAndTheFileOfTheUndoneDeck()
    {
        var model = Started(Library());
        model.Add("Forest");
        model.Tick();

        model.Undo();
        model.Tick();
        _time.Advance(TimeSpan.FromSeconds(1));
        model.Tick();

        _engine.Asked[^1].Main.Should().Equal(new DeckListLine(1, Legend));
        Library().Decks.Single().Main.Should().Equal(new DeckListLine(1, Legend));
    }

    [Fact]
    public void ACardStillWaitingForTheEngine_DoesNotLandAfterAnUndo()
    {
        var model = Started(Library());
        _engine.Hold = true;
        _engine.Unconfirmed();
        model.Add("Forest");

        model.Undo();
        _engine.Hold = false;
        model.Tick();

        model.Deck.Main.Should().BeEmpty();
        model.CanRedo.Should().BeTrue();
    }

    [Fact]
    public void ADuplicate_AndItsOriginal_ChangeIndependently()
    {
        var model = Started(Library());
        model.Add("Plains");

        model.Duplicate().Should().BeTrue();

        model.Deck.Name.Should().Be(Legend + " copy");
        model.CanUndo.Should().BeFalse("the copy has no steps of its own yet");
        model.Add("Forest");
        model.Flush().Should().BeTrue();
        var decks = Library().Decks;
        decks.Should().HaveCount(2);
        decks.Single(d => d.Name == Legend).Main.Select(l => l.Name).Should().Equal(Legend, "Plains");
        decks.Single(d => d.Name != Legend).Main.Select(l => l.Name).Should().Equal(Legend, "Plains", "Forest");
    }

    [Fact]
    public void ADuplicate_OfADeckAnotherRunDeleted_IsStillMade()
    {
        var library = Library();
        var model = Started(library);
        new DeckLibrary(_folder).Delete(model.Deck.Id);

        model.Duplicate().Should().BeTrue();

        Library().Decks.Should().ContainSingle().Which.Main.Should().Equal(new DeckListLine(1, Legend));
    }

    [Fact]
    public void ACopyThatCannotBeWritten_IsSaid_AndTheDeckStays()
    {
        var library = Library();
        var model = Started(library);
        var id = model.Deck.Id;
        // The decks folder becomes a file, so nothing can be written.
        Directory.Delete(_folder, recursive: true);
        File.WriteAllText(_folder, "");

        model.Duplicate().Should().BeFalse();
        File.Delete(_folder);
        Directory.CreateDirectory(_folder);

        model.Notice.Should().StartWith("The copy was not made:");
        model.Deck.Id.Should().Be(id);
    }

    [Fact]
    public void ADeck_IsNamedAfterTheFrontFaceOfItsCommander()
    {
        var model = Open(Library());

        model.ChooseCommander(Long);

        model.Deck.Name.Should().Be("Kytheon, Hero of Akros");
    }

    [Fact]
    public void ARename_ToNothing_ChangesNothing()
    {
        var model = Started(Library());

        model.Rename("  ").Should().BeFalse();

        model.Deck.Name.Should().Be(Legend);
    }

    [Fact]
    public void ADuplicate_AfterARefusedCard_SaysItIsTheCopy()
    {
        _engine.NotWorking[Bear] = "not playable";
        var model = Started(Library());
        model.Add(Bear);

        model.Duplicate().Should().BeTrue();

        model.Refusal.Should().BeNull("it would hide that the copy is being changed");
    }

    [Fact]
    public void UndoToANewEmptyDeck_DropsTheFailedWritesWords()
    {
        var model = Open(Library(), save: (_, _) => throw new IOException("disk full"));
        model.ChooseCommander(Legend);
        model.Flush().Should().BeFalse();

        model.Undo();

        model.Flush().Should().BeTrue("nothing is left to write");
        model.SaveError.Should().BeNull();
    }

    [Fact]
    public void Undo_DoesNotTakeBackTheNameAnotherRunGave()
    {
        var model = Started(Library());
        new DeckLibrary(_folder).Rename(model.Deck.Id, "Given elsewhere");
        model.Add("Plains");
        model.Flush().Should().BeTrue();

        model.Undo();
        model.Flush().Should().BeTrue();
        model.Redo();
        model.Flush().Should().BeTrue();
        model.Undo();
        model.Flush().Should().BeTrue();

        Library().Decks.Should().ContainSingle().Which.Name.Should().Be("Given elsewhere");
    }

    // Project item 354089837: a pasted list added to the open deck, and a refused deck put right.

    private static DeckImportResult Pasted(string text) => DeckImport.Check(text);

    [Fact]
    public void ImportedCards_AddToTheCounts_InOneStepOfUndo_AndLeaveTheCommander()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.SetCount("Plains", 2);
        var before = model.Deck;

        var left = model.ImportCards(Pasted($"Commander\n1 {Bear}\n\nDeck\n3 Plains\n1 Swamp\n\nSideboard\n1 Forest"));

        left.Should().BeEmpty();
        model.Deck.Commanders.Should().Equal(Legend);
        model.Deck.Main.Should().BeEquivalentTo(new DeckListLine[]
            { new(1, Legend), new(5, "Plains"), new(1, Bear), new(1, "Swamp") });
        model.Deck.Sideboard.Should().Equal(new DeckListLine(1, "Forest"));
        model.Undo();
        model.Deck.Should().Be(before);
    }

    [Fact]
    public void ImportedCardsPastWhatADeckHolds_AreNamed_NotDropped()
    {
        var model = Open(Library());
        model.ChooseCommander(Legend);
        model.SetCount("Plains", 250);

        var left = model.ImportCards(Pasted("250 Swamp\n3 Forest"));

        model.CardCount.Should().Be(500);
        left.Should().Equal(new DeckListLine(1, "Swamp"), new DeckListLine(3, "Forest"));
    }

    [Fact]
    public void CardsImportedIntoADeckWithNoCommander_AreSaved_UnderTheListsName()
    {
        var model = Open(Library());

        model.ImportCards(Pasted("1 Plains"));
        model.Flush().Should().BeTrue();

        Library().Decks.Should().ContainSingle().Which.Name.Should().Be(DeckImport.DefaultName);
    }

    [Fact]
    public void CardsToFix_ComeFirst_InGroupsOfTheEnginesReason_WithACount()
    {
        _engine.Refuse(Legend, (Bear, $"{Bear}: colour identity {{G}} is outside"));
        _engine.NotWorking[Refused] = Why;
        _engine.NotWorking["Lightning Bolt"] = Why;
        var library = Library();
        var kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend],
            [new(1, Legend), new(2, "Plains"), new(1, Bear), new(2, Refused), new(1, "No Such Card")],
            [new(3, "Lightning Bolt")]), null);
        var model = Open(library, kept);
        Ready(model);
        _engine.Answered(model.Deck, [], [], new DeckListLine(1, "No Such Card"));
        model.Tick();

        var sections = model.Sections;

        sections.Where(s => s.Why != null).Select(s => (s.Why, s.Count)).Should().Equal(
            (Why, 5), ("colour identity {G} is outside", 1), (BuilderCopy.UnknownCard, 1));
        sections.Take(3).Should().OnlyContain(s => s.Why != null);
        sections.SelectMany(s => s.Rows).Should().HaveCount(6, "each line is listed once");
        sections.Single(s => s.Why == Why).Rows.Should().ContainSingle(r => r.Sideboard && r.Name == "Lightning Bolt");
    }

    [Fact]
    public void RemovingAGroup_TakesItsCardsOnly_InOneStepOfUndo()
    {
        var model = OpenRefused(out var before);

        model.RemoveCards(model.Sections.First(s => s.Why == Why));

        model.Deck.Main.Should().BeEquivalentTo(new DeckListLine[] { new(1, Legend), new(2, "Plains") });
        model.Deck.Sideboard.Should().BeEmpty();
        model.Notice.Should().BeNull("the commander is still there");
        model.Undo();
        model.Deck.Should().Be(before);
    }

    [Fact]
    public void RemovingAGroupWithTheCommander_SaysSo_AndClearsTheMark()
    {
        _engine.NotWorking[Legend] = Why;
        var model = OpenRefused(out _);
        var group = model.Sections.First(s => s.Why == Why);
        group.HoldsCommander.Should().BeTrue();

        model.RemoveCards(group);

        model.Deck.Commanders.Should().BeEmpty();
        model.ChoosingCommander.Should().BeTrue();
        model.Notice.Should().Contain(Legend);
    }

    [Fact]
    public void ACardToReplace_SearchesItsTypeAndManaValue_AmongTheCardsThatWork()
    {
        var model = OpenRefused(out _);
        model.WorksOnly = false;
        model.Search("xyz");

        model.FindReplacement(Refused).Should().BeTrue();
        Ready(model);

        model.Query.Should().BeEmpty();
        model.WorksOnly.Should().BeTrue();
        var card = model.Cards!.Find(Refused)!;
        model.Filter.Should().Be(new CardFilter(card.Types, ManaValues: 1 << card.ManaValue));
        model.Results.Should().NotContain(Refused).And.NotBeEmpty();
        model.FindReplacement("No Such Card").Should().BeFalse();
    }

    [Fact]
    public void ACardTheDeckHoldsUnderAnotherNameOfIt_IsKnown()
    {
        var library = Library();
        var kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend], [new(1, Legend), new(1, "Giant Killer")], []), null);
        var model = Open(library, kept);
        Ready(model);

        model.Sections.SelectMany(s => s.Rows).Single(r => r.Name == "Giant Killer").Card!.Name.Should().Be(Refused);
        model.FindReplacement("Giant Killer").Should().BeTrue();
    }

    // While the commander is chosen the list holds commanders only: no card is replaced from it.
    [Fact]
    public void WithNoCommanderYet_AReplacementIsNotSearchedFor()
    {
        var model = Open(Library());
        model.ImportCards(Pasted("1 Plains"));
        Ready(model);

        model.FindReplacement("Plains").Should().BeFalse();

        model.Refusal.Should().Be(BuilderCopy.ChooseCommanderFirst);
        model.Filter.Any.Should().BeFalse();
    }

    // A card a later version refuses at four seats and not at two, the deck moved between them.
    [Fact]
    public void ACardRefusedAtFourPlayersOnly_IsToFixThereOnly()
    {
        _engine.NotWorkingFrom[Refused] = 4;
        var library = Library();
        var kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend], [new(1, Legend), new(1, Refused)], []), null);
        var four = Open(library, kept);
        var two = new DeckBuilderModel(library, kept, 2, _engine, _time);
        Ready(four);
        Ready(two);

        four.Sections.Where(s => s.Why != null).Should().ContainSingle();
        two.Sections.Where(s => s.Why != null).Should().BeEmpty();
        four.Deck.Should().Be(kept, "nothing is changed by itself");
    }

    private DeckBuilderModel OpenRefused(out SavedDeck kept)
    {
        _engine.NotWorking[Refused] = Why;
        var library = Library();
        kept = library.Save(new SavedDeck("", "Hounds", "commander", [Legend],
            [new(1, Legend), new(2, "Plains"), new(2, Refused)], [new(1, Refused)]), null);
        var model = Open(library, kept);
        Ready(model);
        return model;
    }

    private const string Second = "Thalia, Guardian of Thraben";
    private const string Third = "Brimaz, King of Oreskos";
    private const string Lurrus = "Lurrus of the Dream-Den";

    // The engine takes Legend with Second or Third, and Second with Legend.
    private DeckBuilderModel WithOne()
    {
        _engine.Partners[Legend] = [Second, Third];
        _engine.Partners[Second] = [Legend, Third];
        _engine.CompanionCards = [Lurrus];
        var model = Open(Library());
        Ready(model);
        model.ChooseCommander(Legend);
        Ready(model);
        return model;
    }

    [Fact]
    public void TheSecondCommander_IsOfferedOnlyWhenTheEngineTakesOne_AndItsListHoldsThose()
    {
        _engine.Refuse(Legend, (Second, "outside the colours of the first"));
        var model = WithOne();

        model.CanAddSecond.Should().BeTrue();
        model.AddSecondCommander();
        Ready(model);

        model.Picking.Should().Be(Picking.SecondCommander);
        model.Results.Should().BeEquivalentTo([Second, Third], "the first one's colours do not keep a second one off the list");
        model.RowProblem(Second).Should().BeNull();

        model.ChooseSecondCommander(Second);
        Ready(model);

        model.Picking.Should().Be(Picking.Cards);
        model.Deck.Commanders.Should().Equal(Legend, Second);
        model.CardCount.Should().Be(2);
        model.CanAddSecond.Should().BeFalse("never three");
    }

    [Fact]
    public void NoCardThatWorks_MeansNoSecondButton_AndNoCompanionSlot()
    {
        _engine.NotWorking[Second] = _engine.NotWorking[Third] = _engine.NotWorking[Lurrus] = "Not yet.";

        var model = WithOne();

        model.CanAddSecond.Should().BeFalse();
        model.CanAddCompanion.Should().BeFalse();
    }

    [Fact]
    public void ChangingOneOfAPair_OffersWhatGoesWithTheOther_AndRemovingOneKeepsTheOther()
    {
        var model = WithOne();
        model.AddSecondCommander();
        Ready(model);
        model.ChooseSecondCommander(Second);
        Ready(model);

        model.ChangeCommander(Legend);
        Ready(model);
        model.PartnerFor.Should().Be(Second);
        model.Results.Should().BeEquivalentTo([Legend, Third]);
        model.ChooseSecondCommander(Third);
        Ready(model);
        model.Deck.Commanders.Should().Equal(Third, Second);
        model.Copies(Legend).Should().Be(1, "the old one stays as a card");

        model.RemoveOne(Third);
        Ready(model);

        model.Deck.Commanders.Should().Equal(Second);
        model.Picking.Should().Be(Picking.Cards);
    }

    [Fact]
    public void AChoiceGivenUp_OrUndoneUnderneath_GoesBackToTheCards()
    {
        var model = WithOne();
        model.AddSecondCommander();
        model.CancelPick();
        model.Picking.Should().Be(Picking.Cards);

        model.AddSecondCommander();
        model.Undo();

        model.Picking.Should().Be(Picking.Commander, "the deck has no commander again");
    }

    [Fact]
    public void TheCompanion_HasItsOwnSlot_AndOneCard()
    {
        var model = WithOne();

        model.CanAddCompanion.Should().BeTrue();
        model.ChooseACompanion();
        Ready(model);
        model.Results.Should().Equal(Lurrus);
        model.ChooseCompanion(Lurrus);
        Ready(model);

        model.Deck.Sideboard.Should().Equal(new DeckListLine(1, Lurrus));
        model.CardCount.Should().Be(1, "it is outside the deck");
        model.CanAddCompanion.Should().BeFalse();
        model.Sections.Should().Contain(s => s.Title == "Companion" && s.Rows[0].Name == Lurrus);

        model.RemoveFromSideboard(Lurrus);
        Ready(model);
        model.CanAddCompanion.Should().BeTrue();
    }

    // The slot's section is renamed by an answer alone: the screen draws again on the version.
    [Fact]
    public void ACompanionNamedAfterTheListIsShown_IsDrawnAsOne()
    {
        var answer = new TaskCompletionSource<IReadOnlySet<string>>();
        _engine.CompanionsAnswer = answer.Task;
        var model = Open(Library(), new SavedDeck("", "Companion", "commander", [Legend], [new(1, Legend)], [new(1, Lurrus)]));
        Ready(model);
        model.Sections.Should().Contain(s => s.Title == "Sideboard");
        var version = model.Version;

        answer.SetResult(new HashSet<string>([Lurrus]));
        model.Tick();

        model.Version.Should().NotBe(version);
        model.Sections.Should().Contain(s => s.Title == "Companion");
    }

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

        /// <summary>Cards a game refuses, with its words.</summary>
        public Dictionary<string, string> NotWorking { get; } = new(StringComparer.Ordinal);

        /// <summary>Cards a game of so many seats or more refuses.</summary>
        public Dictionary<string, int> NotWorkingFrom { get; } = new(StringComparer.Ordinal);

        /// <summary>No card's reason has arrived yet.</summary>
        public bool Hold { get; set; }

        public void Unconfirmed() => _playable = new PlayableCards(Playable(4)!.Names, false);

        public void AskReasons(IReadOnlyList<string> names, int seats) { }

        public bool TryReason(string name, int seats, out string? why)
        {
            why = Hold ? null : NotWorking.GetValueOrDefault(name)
                ?? (NotWorkingFrom.TryGetValue(name, out var from) && seats >= from ? "Not at this table." : null);
            return !Hold;
        }

        public void Refuse(string commander, params (string Card, string Why)[] cards) =>
            _notAllowed[commander] = cards.ToDictionary(c => c.Card, c => c.Why);

        public PlayableCards? Playable(int seats)
        {
            if (Loading) return null;
            if (Failure != null) return new PlayableCards(new HashSet<string>(), false, Failure);
            return _playable ??= new PlayableCards(Cards.Result.Search(new CardQuery()).Where(n => !NotWorking.ContainsKey(n))
                .ToHashSet(StringComparer.Ordinal), true);
        }

        public void Drop(string card) => _playable = new PlayableCards(Playable(4)!.Names.Where(n => n != card).ToHashSet(StringComparer.Ordinal), false);

        public void Retry(int seats) => Retries++;

        public Dictionary<string, string[]> Partners { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string[] CompanionCards { get; set; } = [];

        public Task<IReadOnlySet<string>> PartnersOf(string commander, CancellationToken cancel) =>
            Task.FromResult<IReadOnlySet<string>>(Partners.GetValueOrDefault(commander, []).ToHashSet());

        /// <summary>An answer not given yet, in place of <see cref="CompanionCards"/>.</summary>
        public Task<IReadOnlySet<string>>? CompanionsAnswer { get; set; }

        public Task<IReadOnlySet<string>> Companions(CancellationToken cancel) =>
            CompanionsAnswer ?? Task.FromResult<IReadOnlySet<string>>(CompanionCards.ToHashSet());

        public Task<IReadOnlyDictionary<string, string>> NotAllowedWith(IReadOnlyList<string> commanders) =>
            Task.FromResult(_notAllowed.GetValueOrDefault(string.Join('+', commanders)) ?? new Dictionary<string, string>());

        public void Ask(SavedDeck deck, int seats) => Asked.Add((deck.Main, seats));

        public void Answered(SavedDeck deck, string[] problems, RefusedImportCard[] refused, params DeckListLine[] unknown) =>
            Answer = new DeckAnswer(deck, 4, new DeckImportResult(deck.Main, deck.Sideboard, [], unknown, problems, refused, [], null), null);
    }
}
