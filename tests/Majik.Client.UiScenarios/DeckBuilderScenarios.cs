using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;
using Majik.Client.Session;
using Majik.Client.Session.Decks;

namespace Majik.Client.UiScenarios;

/// <summary>
/// The deck builder by real clicks and keys, against the engine's own answers: a deck built from
/// nothing and played, changed, and never lost.
/// </summary>
public sealed class DeckBuilderScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private const string Legend = "Isamaru, Hound of Konda";

    private static string Folder() => Directory.CreateTempSubdirectory("majik-scenario-builder-").FullName;

    private static string Screen(ClientApp app) => string.Join('\n', app.Texts);

    private ClientApp Open(string folder, string size = "1440x900",
        [System.Runtime.CompilerServices.CallerMemberName] string test = "") =>
        Launch(new ScenarioOptions { DeckSelect = true, DecksDir = folder, Size = size }, test);

    private static void Commander(ClientApp app)
    {
        app.Button("Format: Modern").Click();
        app.WaitUntilIdle();
        app.Button("Commander").Click();
        app.WaitUntilIdle(60);
    }

    private static void Builder(ClientApp app, string button = "New deck")
    {
        app.Button(button).Click();
        app.WaitForScreen("DeckBuilder");
        app.WaitUntilIdle(180); // the pool's cards are checked once a run
    }

    private static void Search(ClientApp app, string text)
    {
        app.Button("Search cards").Click();
        app.Type(text, replace: true);
        app.WaitUntilIdle(60);
    }

    private static void Add(ClientApp app, string card)
    {
        Search(app, card);
        app.Button($"Card {card}").Click();
        app.WaitUntilIdle(60);
    }

    private static string Saved(string folder) => File.ReadAllText(Directory.GetFiles(folder, "*.json").Single());

    private void Finish(string folder) => DeleteFolders(folder);

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void ADeck_IsBuiltFromNothingByMouse_AndPlayedAtOnce(string size)
    {
        var folder = Folder();
        using (var app = Open(folder, size))
        {
            Commander(app);
            Builder(app);
            app.Layout.ShouldBeClean();
            Screen(app).Should().Contain("Choose your commander").And.Contain("Commander · 2 players");
            Add(app, Legend);
            app.Layout.ShouldBeClean();
            Screen(app).Should().Contain("Not ready").And.Contain("1 / 100");
            Add(app, "Swords to Plowshares");
            Search(app, "Plains");
            app.Button("Card Plains").Click();
            app.WaitUntilIdle(60);
            app.Button("Count Plains").Click();
            app.Type("98");
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100").And.Contain("Ready to play with 2 players");
            app.Layout.ShouldBeClean();
            Output.WriteLine(app.Screen.Capture($"builder-ready-{size}"));
            app.Button("Done").Click();
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            app.Button($"Tile {Legend}").Should().Exist();
            app.Button("Start game").Click();
            app.WaitForScreen("Match", 90);
            app.Mulligan.Keep();
        }
        Saved(folder).Should().Contain("\"count\": 98").And.Contain("Swords to Plowshares");
        Finish(folder);
    }

    [UiScenarioFact]
    public void ADeck_IsBuiltByKeyboardAlone()
    {
        var folder = Folder();
        using (var app = Open(folder, "1280x720"))
        {
            app.Button("Format: Modern").Focus();
            app.Keyboard.Enter();
            app.WaitUntilIdle();
            app.Button("Commander").Focus();
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            app.Button("New deck").Focus();
            app.Keyboard.Enter();
            app.WaitForScreen("DeckBuilder");
            app.WaitUntilIdle(180);

            // The search box has the focus from the start.
            app.Type("isamaru hound");
            app.WaitUntilIdle(60);
            app.Keyboard.Press("Down").Enter();
            app.WaitUntilIdle(60);
            app.Type("plains", replace: true);
            app.WaitUntilIdle(60);
            app.Keyboard.Press("Down").Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("2 / 100");
            app.Keyboard.Press("Plus").Press("Plus");
            app.WaitUntilIdle(60);
            app.Keyboard.Press("Minus");
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("3 / 100").And.Contain("in deck: 2");

            // Tab reaches the deck (one stop), the arrows its rows.
            app.Button($"Commander {Legend}").Focus();
            app.Keyboard.Press("Down");
            app.Type("99");
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100").And.Contain("Ready to play");
            app.Button("Done").Focus();
            app.Keyboard.Enter();
            app.WaitForScreen("DeckSelect");
        }
        Saved(folder).Should().Contain("\"count\": 99");
        Finish(folder);
    }

    private void Paste(ClientApp app, string list)
    {
        app.Button("Import a deck list").Click();
        app.WaitUntilIdle();
        app.Type(list);
        app.WaitUntilIdle(60);
    }

    /// <summary>A card of those filters that works and fits the legend's deck: the first listed.</summary>
    private static string Replacement(string refused)
    {
        var cards = CardBrowser.Shared.GetAwaiter().GetResult();
        var banned = PoolAnswers.Shared.NotAllowedWith([Legend]).GetAwaiter().GetResult();
        var card = cards.Find(refused)!;
        var filter = new CardFilter(card.Types, ManaValues: 1 << Math.Clamp(card.ManaValue, 0, CardFilter.ManaValueBuckets - 1));
        return cards.Search(new CardQuery("", Except: banned, Filter: filter)).First(n => DeckSupport.Unsupported([n]).Count == 0);
    }

    /// <summary>A pasted list the dialog can't use: opened in the builder, its refused and unknown
    /// cards first with their reasons, one replaced by search, and the deck played.</summary>
    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void APastedDeck_WithCardsRefusedAndUnknown_IsOpened_PutRight_AndPlayed(string size)
    {
        var (refused, why) = RefusedArtifact();
        var replacement = Replacement(refused);
        var folder = Folder();
        using (var app = Open(folder, size))
        {
            Commander(app);
            Paste(app, $"Commander\n1 {Legend}\n\nDeck\n97 Plains\n1 {refused}\n1 No Such Card\nnot a card line\n\nMaybeboard\n1 Shock\n");
            app.Button("Use this deck").Should().BeDisabled();
            app.Layout.ShouldBeClean();
            Output.WriteLine(app.Screen.Capture($"paste-dialog-{size}"));
            app.Button("Open in the deck builder").Click();
            app.WaitUntilIdle(60);
            // What does not go in is named before anything is made of the list.
            Screen(app).Should().Contain("1 line was not read").And.Contain("not a card line").And.Contain("1 Shock");
            app.Layout.ShouldBeClean();
            Output.WriteLine(app.Screen.Capture($"paste-not-taken-{size}"));
            // Escape goes back to the list, which is still there.
            app.Keyboard.Escape();
            app.WaitUntilIdle(60);
            app.Button("Open in the deck builder").Click();
            app.WaitUntilIdle(60);
            Directory.GetFiles(folder, "*.json").Should().BeEmpty();
            app.Button("Open the rest").Click();
            app.WaitForScreen("DeckBuilder");
            app.WaitUntilIdle(180);

            Screen(app).Should().Contain("To fix").And.Contain(why).And.Contain("unknown card").And.Contain("No Such Card")
                .And.Contain("100 / 100").And.Contain("Not ready");
            app.Layout.ShouldBeClean();
            Output.WriteLine(app.Screen.Capture($"builder-to-fix-{size}"));

            // A click on the card asks for one of its type and mana value.
            app.Button($"Replace {refused}").Click();
            app.WaitUntilIdle(60);
            app.Button($"Card {replacement}").Should().Exist();
            app.Layout.ShouldBeClean();

            app.Button($"Remove {why}").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("99 / 100").And.NotContain(why);
            app.Button("Undo").Click(); // the group came out in one step
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100").And.Contain(why);
            app.Button("Redo").Click();
            app.WaitUntilIdle(60);

            app.Button($"Card {replacement}").Click();
            app.WaitUntilIdle(60);
            app.Button("Remove unknown card").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().NotContain("To fix").And.Contain("99 / 100");
            app.Button("Clear filters").Click();
            Search(app, "Plains");
            app.Button("Card Plains").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100").And.Contain("Ready to play");
            app.Layout.ShouldBeClean();
            app.Button("Done").Click();
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            app.Button("Start game").Click();
            app.WaitForScreen("Match", 90);
            app.Mulligan.Keep();
        }
        Saved(folder).Should().Contain(replacement).And.NotContain(refused).And.NotContain("No Such Card");
        Finish(folder);
    }

    /// <summary>A saved deck the engine now refuses: greyed with the reason, "Edit deck" leads to
    /// the list to fix, and looking at it writes nothing.</summary>
    [UiScenarioFact]
    public void ASavedDeck_RefusedNow_OpensWithTheCardFirst_AndNeedsNoEditToBeKept()
    {
        var (refused, why) = RefusedArtifact();
        var folder = Folder();
        var path = Path.Combine(folder, "hounds.json");
        File.WriteAllText(path,
            $$"""{"version":1,"name":"Hounds","format":"commander","commanders":["{{Legend}}"],"main":[{"count":1,"name":"{{Legend}}"},{"count":98,"name":"Plains"},{"count":1,"name":"{{refused}}"}]}""");
        var before = File.ReadAllBytes(path);
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("can't be played yet");
            Builder(app, "Edit deck");
            Screen(app).Should().Contain("To fix").And.Contain(why);
            app.Texts.ToList().FindIndex(t => t == refused).Should()
                .BeLessThan(app.Texts.ToList().FindIndex(t => t.StartsWith("Lands", StringComparison.Ordinal)));
            app.Button("Decks").Click();
            app.WaitForScreen("DeckSelect");
        }
        File.ReadAllBytes(path).Should().Equal(before);
        Finish(folder);
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void CardsPastedIntoTheOpenDeck_AreAdded_InOneStep_AndTheCommanderStays(string size)
    {
        var folder = Folder();
        Keep(folder, """,{"count":1,"name":"Swords to Plowshares"}""");
        using (var app = Open(folder, size))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            app.Layout.ShouldBeClean();
            app.Button("Import cards").Click();
            app.WaitUntilIdle();
            app.Type("Commander\n1 Yoshimaru, Ever Faithful\n\nDeck\n1 Swords to Plowshares\n2 Plains\nnot a card line\n");
            app.Layout.ShouldBeClean();
            app.Button("Add to the deck").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("not a card line");
            app.Layout.ShouldBeClean();
            app.Button("Add the rest").Click();
            app.WaitUntilIdle(60);
            // 22 cards and the four pasted; the second Swords is the engine's to refuse.
            Screen(app).Should().Contain("26 / 100").And.Contain("Swords to Plowshares: 2 copies");
            app.Button($"Commander {Legend}").Should().Exist();
            app.Layout.ShouldBeClean();
            Output.WriteLine(app.Screen.Capture($"builder-imported-{size}"));
            app.Button("Undo").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("22 / 100").And.NotContain("Yoshimaru, Ever Faithful");
        }
        Finish(folder);
    }

    /// <summary>A list checked as Modern is saved as a Commander deck: said before it is opened.</summary>
    [UiScenarioFact]
    public void APastedModernList_SaysItWillBeACommanderDeck_BeforeItIsOpened()
    {
        var folder = Folder();
        using (var app = Open(folder, "1280x720"))
        {
            Paste(app, "4 Lightning Bolt\n56 Mountain\n");
            Screen(app).Should().Contain("saves this list as a Commander deck, not a Modern one");
            app.Layout.ShouldBeClean();
            app.Keyboard.Escape();
        }
        Finish(folder);
    }

    /// <summary>A refused commander is a card to fix; once another is chosen it is an ordinary row of
    /// that group, with a count to change.</summary>
    [UiScenarioFact]
    public void ARefusedCommander_ReplacedByAnother_BecomesAnOrdinaryCardToFix()
    {
        var (refused, _) = RefusedArtifact();
        var folder = Folder();
        File.WriteAllText(Path.Combine(folder, "hounds.json"),
            $$"""{"version":1,"name":"Hounds","format":"commander","commanders":["{{refused}}"],"main":[{"count":1,"name":"{{refused}}"},{"count":98,"name":"Plains"}]}""");
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            app.Button($"Commander {refused}").Click();
            app.WaitUntilIdle(60);
            Add(app, Legend);
            app.Button($"Commander {Legend}").Should().Exist();
            app.Button($"Count {refused}").Should().Exist();
            app.Layout.ShouldBeClean();
        }
        Finish(folder);
    }

    private static string Keep(string folder, string extra = "")
    {
        var path = Path.Combine(folder, "hounds.json");
        File.WriteAllText(path,
            $$"""{"version":1,"name":"Hounds","format":"commander","commanders":["{{Legend}}"],"main":[{"count":1,"name":"{{Legend}}"},{"count":20,"name":"Plains"}{{extra}}]}""");
        return path;
    }

    [UiScenarioFact]
    public void ASavedDeck_IsEdited_AndDeckSelectHoldsTheChange()
    {
        var folder = Folder();
        // Cards the engine does not take in this deck, and one nobody knows: shown, marked, removable.
        Keep(folder, """,{"count":1,"name":"Consider"},{"count":1,"name":"No Such Card"}""");
        using (var app = Open(folder))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            Screen(app).Should().Contain("23 / 100").And.Contain("Consider").And.Contain("No Such Card").And.Contain("Not ready");
            app.Layout.ShouldBeClean();
            app.Button("Remove one Consider").Click();
            app.WaitUntilIdle(60);
            app.Button("Remove one No Such Card").Click();
            app.WaitUntilIdle(60);
            Add(app, "Swords to Plowshares");
            app.Button("Decks").Click();
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            app.Button("View deck list").Click();
            app.WaitUntilIdle();
            Screen(app).Should().Contain("Swords to Plowshares");
        }
        Saved(folder).Should().Contain("Swords to Plowshares").And.NotContain("Consider").And.NotContain("No Such Card");
        Finish(folder);
    }

    [UiScenarioFact]
    public void ALastChange_IsNotLost_ByLeavingOrClosingAtOnce()
    {
        var folder = Folder();
        Keep(folder);
        using (var app = Open(folder))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            app.Button("Add one Plains").Click();
            app.Button("Decks").Click(); // inside the save delay
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            Saved(folder).Should().Contain("\"count\": 21");
            Builder(app, "Edit deck");
            // Escape gives up a count half typed, and stays.
            app.Button("Count Plains").Click();
            app.Type("7", replace: true);
            app.Keyboard.Escape();
            app.WaitUntilIdle(60);
            app.State.Screen.Should().Be("DeckBuilder");
            Screen(app).Should().Contain("22 / 100");
            app.Type("33", replace: true); // and not entered
        }
        Client.QuitAndWait(TimeSpan.FromSeconds(60)); // and the window goes
        Saved(folder).Should().Contain("\"count\": 33");
        Finish(folder);
    }

    /// <summary>From the format the game starts in, the button says what it makes; the deck brings
    /// its format with it, and leaving with nothing built changes nothing.</summary>
    [UiScenarioFact]
    public void FromAnotherFormat_ANewCommanderDeck_IsOneClickAway()
    {
        var folder = Folder();
        using var app = Open(folder, "1280x720");
        app.WaitUntilIdle(60);
        app.Layout.ShouldBeClean();
        Builder(app, "New Commander deck");
        app.Button("Decks").Click();
        app.WaitForScreen("DeckSelect");
        app.WaitUntilIdle(60);
        app.Button("Format: Modern").Should().Exist();
        Builder(app, "New Commander deck");
        Add(app, Legend);
        app.Button("Done").Click();
        app.WaitForScreen("DeckSelect");
        app.WaitUntilIdle(60);
        app.Button("Format: Commander").Should().Exist();
        app.Button($"Tile {Legend}").Should().Exist();
        app.Button("Edit deck").Should().Exist();
    }

    [UiScenarioTheory]
    [InlineData(3)]
    [InlineData(5)]
    public void ADeck_IsBuiltForThatManyPlayers_AndStarts(int players)
    {
        var folder = Folder();
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button(players.ToString(System.Globalization.CultureInfo.InvariantCulture)).Click();
            app.WaitUntilIdle(60);
            Builder(app);
            Screen(app).Should().Contain($"Commander · {players} players");
            Add(app, Legend);
            Search(app, "Plains");
            app.Button("Card Plains").Click();
            app.WaitUntilIdle(60);
            app.Button("Count Plains").Click();
            app.Type("99");
            app.Button("Done").Click(); // the count is taken without Enter
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            Screen(app).Should().Contain($"Ready to play with {players} players");
            app.Layout.ShouldBeClean();
            app.Button("Done").Click();
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            app.Button("Start game").Click();
            app.WaitForScreen("Match", 90);
            app.Mulligan.Keep();
        }
        Finish(folder);
    }

    private const string Akiri = "Akiri, Line-Slinger", Bruse = "Bruse Tarl, Boorish Herder";

    [UiScenarioFact]
    public void APairOfCommanders_IsBuiltByMouse_AndBothStartInTheCommandZone_AtFourSeats()
    {
        var folder = Folder();
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button("4").Click();
            app.WaitUntilIdle(60);
            Builder(app);
            Add(app, Akiri);
            app.Button("Add a second commander").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("Choose your second commander").And.Contain($"together with {Akiri}");
            app.Layout.ShouldBeClean();
            Add(app, Bruse);
            Screen(app).Should().Contain("2 / 100").And.NotContain("Choose your second commander");
            app.Layout.ShouldBeClean();
            Search(app, "Plains");
            app.Button("Card Plains").Click();
            app.WaitUntilIdle(60);
            app.Button("Count Plains").Click();
            app.Type("98");
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("Ready to play with 4 players");
            app.Layout.ShouldBeClean();
            Output.WriteLine(app.Screen.Capture("builder-pair"));
            app.Button("Done").Click();
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            app.Button("Start game").Click();
            app.WaitForScreen("Match", 90);
            app.Mulligan.Keep();
            var game = app.WaitUntilIdle(60);
            game.Players.Should().Be(4);
            game.You.Command.Select(c => c.Name).Should().BeEquivalentTo(Akiri, Bruse);
        }
        Saved(folder).Should().Contain(Akiri).And.Contain(Bruse);
        Finish(folder);
    }

    [UiScenarioFact]
    public void APairOfCommanders_IsBuiltAndChangedByKeyboard()
    {
        var folder = Folder();
        File.WriteAllText(Path.Combine(folder, "pair.json"),
            $$"""{"version":1,"name":"Pair","format":"commander","commanders":["{{Akiri}}"],"main":[{"count":1,"name":"{{Akiri}}"},{"count":98,"name":"Plains"}]}""");
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button("Tile Pair").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");

            TabTo(app, "Add a second commander");
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            // The search box has the focus.
            app.Type("bruse tarl");
            app.WaitUntilIdle(60);
            app.Keyboard.Press("Down").Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100");

            // Enter on one of the two asks for another to go with the other; Escape keeps it.
            // The deck column is one Tab stop; the arrows move between its rows.
            TabTo(app, $"Commander {Akiri}");
            app.Keyboard.Press("Down").Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain($"together with {Akiri}");
            app.Keyboard.Press("Escape");
            app.WaitUntilIdle(60);
            Screen(app).Should().NotContain("Choose your second commander");
            app.Button($"Commander {Bruse}").Should().Exist();
        }
        Saved(folder).Should().Contain(Bruse);
        Finish(folder);
    }

    // Tab goes round the screen: the button is one of its stops.
    private static void TabTo(ClientApp app, string button)
    {
        for (var i = 0; i < 60 && !app.Button(button).Node.Focused; i++) app.Keyboard.Tab();
        app.Button(button).Node.Focused.Should().BeTrue();
    }

    /// <summary>Filters by mouse and keyboard, and a card the engine refuses: found, said why, not
    /// added, taken out of a saved deck, which then plays. Without a renderer (no picture is
    /// compared; the gallery has the layout).</summary>
    [UiScenarioFact]
    public void ARefusedCard_IsFoundAndSaidWhy_NotAdded_AndTheDeckPlaysWithoutIt()
    {
        // Asked of the engine, so that no card's being proved breaks this.
        var (refused, why) = RefusedArtifact();
        var folder = Folder();
        File.WriteAllText(Path.Combine(folder, "hounds.json"),
            $$"""{"version":1,"name":"Hounds","format":"commander","commanders":["{{Legend}}"],"main":[{"count":1,"name":"{{Legend}}"},{"count":98,"name":"Plains"},{"count":1,"name":"{{refused}}"}]}""");
        using (var app = Launch(new ScenarioOptions { DeckSelect = true, DecksDir = folder, Size = "1280x720", Headless = true }))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            Screen(app).Should().Contain("Not ready").And.Contain(why);
            app.Button($"Add one {refused}").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain($"{refused} can't be added").And.Contain("100 / 100");

            app.Button("Enchantment").Click();
            Search(app, $"\"{refused}\"");
            Screen(app).Should().Contain("No card matches");
            app.Button("Works in the game").Focus();
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("No card matches"); // an artifact, and still filtered out
            app.Button("Clear filters").Click();
            app.WaitUntilIdle(60);
            app.Button($"Card {refused}").Should().Exist();

            // By keyboard: a type on, along the row to another (any of the two), then all cleared.
            app.Button("Creature").Focus();
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("No card matches");
            app.Keyboard.Press("Right").Press("Right").Press("Right").Enter();
            app.WaitUntilIdle(60);
            app.Button($"Card {refused}").Should().Exist();
            app.Button("Works in the game").Focus();
            app.Keyboard.Press("Right").Press("Right").Enter(); // "Clear filters", the row's third
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("1 card");

            app.Button($"Remove one {refused}").Click();
            app.WaitUntilIdle(60);
            app.Button("Add one Plains").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("Ready to play");
            app.Button("Done").Click();
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            app.Button("Start game").Click();
            app.WaitForScreen("Match", 90);
            app.Mulligan.Keep();
        }
        Saved(folder).Should().Contain("\"count\": 99").And.NotContain(refused);
        Finish(folder);
    }

    /// <summary>The first artifact, no creature or enchantment, that is colourless, may be in the
    /// legend's deck, is found alone by its name and that a game of two refuses, with the engine's
    /// reason.</summary>
    private static (string Name, string Why) RefusedArtifact()
    {
        var cards = CardBrowser.Shared.GetAwaiter().GetResult();
        var banned = PoolAnswers.Shared.NotAllowedWith([Legend]).GetAwaiter().GetResult();
        var artifacts = cards.Search(new CardQuery("", Except: banned, Filter: new CardFilter(CardTypes.Artifact)))
            .Where(n => cards.Find(n) is { Types: CardTypes.Artifact, ColorIdentity: "" }
                && cards.Search(new CardQuery($"\"{n}\"")).Count == 1);
        foreach (var name in artifacts)
            if (DeckSupport.Unsupported([name]) is [var card]) return (card.Name, card.Why);
        throw new InvalidOperationException("No artifact is refused: this scenario needs another kind of card.");
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void ADeck_IsEdited_Undone_Duplicated_Renamed_CopiedAsText_ImportedAndPlayed(string size)
    {
        var folder = Folder();
        using (var app = Open(folder, size))
        {
            Commander(app);
            Builder(app);
            app.Layout.ShouldBeClean();
            app.Button("Undo").Exists.Should().BeTrue();
            Add(app, Legend);
            Add(app, "Swords to Plowshares");
            Search(app, "Plains");
            app.Button("Card Plains").Click();
            app.WaitUntilIdle(60);
            app.Button("Count Plains").Click();
            app.Type("98");
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100");

            // By key and by button, and back again.
            app.Button("Remove one Swords to Plowshares").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("99 / 100");
            app.Button("Done").Focus();
            app.Keyboard.Press("Z", ctrl: true);
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100");
            app.Keyboard.Press("Y", ctrl: true);
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("99 / 100");
            app.Button("Undo").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100").And.Contain("Ready to play");
            app.Button("Redo").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("99 / 100");
            app.Button("Undo").Click();
            app.WaitUntilIdle(60);

            // In the search box Ctrl+Z is the box's, not the deck's.
            Search(app, "swamp");
            app.Keyboard.Press("Z", ctrl: true);
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("100 / 100");

            app.Button("Duplicate").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain($"You are now changing \"{Legend} copy\"");
            app.Layout.ShouldBeClean();
            // The copy is edited; the original is not.
            app.Button("Remove one Swords to Plowshares").Click();
            app.WaitUntilIdle(60);
            app.Button("Add one Plains").Click();
            app.WaitUntilIdle(60);

            app.Button("Rename").Click();
            app.WaitUntilIdle(60);
            app.Type("Not this", replace: true);
            app.Keyboard.Escape();
            app.WaitUntilIdle(60);
            app.State.Screen.Should().Be("DeckBuilder");
            app.Button("Rename").Click();
            app.WaitUntilIdle(60);
            app.Type("Hounds Two", replace: true);
            app.Keyboard.Press("Z", ctrl: true).Press("Y", ctrl: true); // the box's own typing
            app.Keyboard.Enter();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("Hounds Two").And.NotContain("Not this").And.Contain("100 / 100");
            app.Layout.ShouldBeClean();

            app.Button("Copy as text").Click();
            app.WaitUntilIdle(60);
            app.Button("Copied").Should().Exist();
            var text = app.Clipboard;
            text.Should().Be($"Commander\n1 {Legend}\n\nDeck\n99 Plains\n");
            app.Layout.ShouldBeClean();
            Output.WriteLine(app.Screen.Capture($"builder-copied-{size}"));

            app.Button("Done").Click();
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
            app.Button("Import a deck list").Click();
            app.WaitUntilIdle();
            app.Type(text);
            app.WaitUntilIdle(60);
            app.Button("Use this deck").Click();
            app.WaitUntilIdle(60);
            app.Button("Start game").Click();
            app.WaitForScreen("Match", 90);
            app.Mulligan.Keep();
        }
        // The text was the copy's own cards, so the import found that deck and made no third one.
        var files = Directory.GetFiles(folder, "*.json").Select(File.ReadAllText).ToList();
        files.Should().HaveCount(2);
        files.Should().ContainSingle(f => f.Contains("\"Hounds Two\"") && f.Contains("\"count\": 99") && !f.Contains("Swords"));
        files.Should().ContainSingle(f => f.Contains($"\"{Legend}\",") && f.Contains("\"count\": 98") && f.Contains("Swords"));
        Finish(folder);
    }

    [UiScenarioFact]
    public void ASavedDeck_IsCopiedAndDuplicatedFromItsList_AndABuiltInDeckIsChangedAsACopy()
    {
        var folder = Folder();
        Keep(folder);
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            app.Button("View deck list").Click();
            app.WaitUntilIdle(60);
            app.Layout.ShouldBeClean();
            app.Button("Copy as text").Click();
            app.WaitUntilIdle(60);
            app.Clipboard.Should().Contain($"1 {Legend}").And.Contain("20 Plains");
            app.Button("Copied").Should().Exist();
            app.Button("Duplicate").Click();
            app.WaitUntilIdle(60);
            app.Button("Tile Hounds copy").Should().Exist();

            var builtIn = BuiltInDecks.CommanderNames[0];
            app.Button($"Tile {BuiltInDecks.Label(builtIn)}").Click();
            app.WaitUntilIdle(60);
            app.Button("View deck list").Click();
            app.WaitUntilIdle(60);
            app.Layout.ShouldBeClean();
            app.Button("Change a copy").Click();
            app.WaitForScreen("DeckBuilder");
            app.WaitUntilIdle(180);
            Screen(app).Should().Contain($"{BuiltInDecks.Label(builtIn)} copy").And.Contain("100 / 100");
            app.Layout.ShouldBeClean();
            app.Button("Decks").Click();
            app.WaitForScreen("DeckSelect");
        }
        Directory.GetFiles(folder, "*.json").Should().HaveCount(3);
        Finish(folder);
    }

    [UiScenarioFact]
    public void Copied_IsNotSaidOfADeckThatHasChanged()
    {
        var folder = Folder();
        new DeckLibrary(folder).Save(new SavedDeck("", "Sided", "commander", [Legend],
            [new(1, Legend), new(2, "Plains")], [new(2, "Forest")]), null);
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button("Tile Sided").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            app.Button("Copy as text").Click();
            app.WaitUntilIdle(60);
            app.Button("Copied").Should().Exist();

            app.Button("Remove one Forest").Click(); // the sideboard alone changes
            app.WaitUntilIdle(60);

            app.Button("Copy as text").Should().Exist();
        }
        Finish(folder);
    }

    [UiScenarioFact]
    public void Escape_ClearsTheSearch_BeforeItLeaves()
    {
        var folder = Folder();
        using var app = Open(folder);
        Commander(app);
        Builder(app);
        app.Type("isamaru");
        app.WaitUntilIdle(60);
        app.Keyboard.Escape();
        app.WaitUntilIdle(60);
        app.State.Screen.Should().Be("DeckBuilder");
        Screen(app).Should().NotContain("1 card can be your commander");
        app.Keyboard.Escape();
        app.WaitForScreen("DeckSelect");
    }

    [UiScenarioFact]
    public void ThousandsOfCards_AreScrolled_WithAHandfulOfRows()
    {
        var folder = Folder();
        using var app = Open(folder, "1280x720");
        Commander(app);
        Builder(app);
        Add(app, Legend);
        Search(app, "");
        app.Keyboard.Press("Down");
        for (var i = 0; i < 5; i++) app.Keyboard.Press("PageDown");
        app.Keyboard.Press("End");
        app.WaitUntilIdle(60);
        var rows = (int)app.Call("rows")["rows"]!;
        rows.Should().BeInRange(1, 40);
        Screen(app).Should().MatchRegex(@"\d{4} cards");
        app.Layout.ShouldBeClean();
    }

    /// <summary>Another screen may take the builder's place while the name is being typed (no
    /// button does; the gallery and this driver do): the name is kept and nothing is thrown.</summary>
    [UiScenarioFact]
    public void TheBuilder_IsLeft_WhileItsNameIsBeingTyped_WithNothingThrown()
    {
        var folder = Folder();
        Keep(folder);
        using (var app = Open(folder, "1280x720"))
        {
            Commander(app);
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            Builder(app, "Edit deck");
            app.Button("Rename").Click();
            app.WaitUntilIdle(60);
            app.Type("Hounds Two", replace: true);
            app.Call("decks", timeout: TimeSpan.FromSeconds(90));
            app.WaitForScreen("DeckSelect");
            app.WaitUntilIdle(60);
        }
        var (_, lines) = Client.QuitAndWait(TimeSpan.FromSeconds(60)); // all it printed
        lines.Should().NotContain(line => line.StartsWith("ERROR:", StringComparison.Ordinal));
        Saved(folder).Should().Contain("\"Hounds Two\"");
        Finish(folder);
    }

    [UiScenarioFact]
    public void AWriteThatFails_IsSaid_AndLeavingAsks()
    {
        // The decks folder is a file, so nothing can be written under it.
        var folder = Folder();
        var file = Path.Combine(folder, "not-a-folder");
        File.WriteAllText(file, "");
        using (var app = Open(file))
        {
            Commander(app);
            Builder(app);
            Add(app, Legend);
            app.Button("Decks").Click();
            app.WaitUntilIdle(60);
            Screen(app).Should().Contain("This deck is not saved").And.Contain("Not saved:");
            app.Layout.ShouldBeClean();
            app.Button("Stay").Click();
            app.WaitUntilIdle(60);
            app.State.Screen.Should().Be("DeckBuilder");
            app.Button("Done").Click();
            app.WaitUntilIdle(60);
            app.Button("Leave without saving").Click();
            app.WaitForScreen("DeckSelect");
        }
        Finish(folder);
    }
}
