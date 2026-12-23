using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>
/// The player's own decks, by clicks and typing: kept across a restart of the program, renamed,
/// deleted, and given to each bot seat. The lists are made here: a legend and basic lands.
/// </summary>
public sealed class MyDeckScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static string List(string name, string legend, string land) =>
        $"About\nName {name}\n\nCommander\n1 {legend}\n\nDeck\n99 {land}";

    private static string Screen(ClientApp app) => string.Join('\n', app.Texts);

    private static void Import(ClientApp app, string list)
    {
        app.Button("Import a deck list").Click();
        app.WaitUntilIdle();
        app.Type(list, replace: true);
        app.WaitUntilIdle(60); // the typed list is checked by itself
        app.Button("Use this deck").Click();
        app.WaitUntilIdle(60);
    }

    private ClientApp Open(string folder, [System.Runtime.CompilerServices.CallerMemberName] string test = "") =>
        Launch(new ScenarioOptions { DeckSelect = true, DecksDir = folder }, test);

    private static string Folder() => Directory.CreateTempSubdirectory("majik-scenario-decks-").FullName;

    [UiScenarioFact]
    public void ADeck_IsThereAfterARestart_AndCanBeRenamedAndDeleted()
    {
        var folder = Folder();
        using (var app = Open(folder))
        {
            Import(app, List("Hounds", "Isamaru, Hound of Konda", "Plains"));
            app.Button("Tile Hounds").Should().Exist();
        }
        Client.QuitAndWait(TimeSpan.FromSeconds(30));
        File.WriteAllText(Path.Combine(folder, "later.json"), """{"version":99}""");
        // A deck with nothing in it yet is a deck, not a broken file.
        File.WriteAllText(Path.Combine(folder, "empty.json"), """{"version":1,"name":"Unfinished","format":"commander","main":[]}""");

        using (var app = Open(folder))
        {
            Screen(app).Should().Contain("1 saved deck file can't be read: later.json. It is left as it is.");
            app.Layout.ShouldBeClean();
            app.Button("Tile Unfinished").Click();
            app.WaitUntilIdle(60);
            app.Button("Start game").Should().BeDisabled();
            app.Button("Tile Hounds").Click();
            app.WaitUntilIdle(60);
            app.Button("View deck list").Click();
            app.WaitUntilIdle();
            app.Layout.ShouldBeClean();
            app.Button("Rename").Click();
            app.WaitUntilIdle();
            app.Type("Konda's pack", replace: true);
            app.Button("Save name").Click();
            app.WaitUntilIdle(60);
            app.Button("Tile Konda's pack").Should().Exist();
            app.Button("Tile Hounds").Should().NotExist();
        }
        Client.QuitAndWait(TimeSpan.FromSeconds(30));

        using (var app = Open(folder))
        {
            app.Button("Tile Konda's pack").Click();
            app.WaitUntilIdle(60);
            app.Button("View deck list").Click();
            app.WaitUntilIdle();
            app.Button("Delete").Click();
            app.WaitUntilIdle();
            Screen(app).Should().Contain("Konda's pack will be deleted from this computer.");
            app.Button("Delete the deck").Click();
            app.WaitUntilIdle(60);
            app.Button("Tile Konda's pack").Should().NotExist();
        }
        Directory.GetFiles(folder).Select(Path.GetFileName).Should().BeEquivalentTo("later.json", "empty.json");
        File.ReadAllText(Path.Combine(folder, "later.json")).Should().Be("""{"version":99}""");
        Directory.Delete(folder, recursive: true);
    }

    [UiScenarioFact]
    public void EachBot_IsGivenItsOwnDeck_AndPlaysIt()
    {
        using var app = Launch(new ScenarioOptions { DeckSelect = true });
        Import(app, List("Hounds", "Isamaru, Hound of Konda", "Plains"));
        Import(app, List("Bogles", "Yargle and Multani", "Swamp"));
        Import(app, List("Goblins", "Lady Orca", "Mountain"));
        app.Button("4").Click();
        app.WaitUntilIdle(60);

        app.Button("Change").Click();
        app.WaitUntilIdle();
        app.Button("For bot 1").Click();
        app.Button("Bot tile Hounds").Click();
        app.WaitUntilIdle();
        app.Button("Bot tile Bogles").Click(); // the picker has gone on to bot 2
        app.WaitUntilIdle();
        app.Button("Bot tile Goblins").Click(); // and to bot 3, after which it closes
        app.WaitUntilIdle();

        Screen(app).Should().Contain("Bot 1 · Hounds").And.Contain("Bot 2 · Bogles").And.Contain("Bot 3 · Goblins");
        app.Layout.ShouldBeClean();
        app.Button("Me").Click();
        app.Button("Start game").Click();
        app.WaitForScreen("Match", 90);
        app.Mulligan.Keep();
        var game = app.WaitUntilIdle(60);
        game.Players.Should().Be(4);
        Screen(app).Should().Contain("Hounds").And.Contain("Bogles");
    }

    [UiScenarioFact]
    public void ASavedDeck_IsChosenByKeyboard()
    {
        using var app = Launch(new ScenarioOptions { DeckSelect = true });
        Import(app, List("Hounds", "Isamaru, Hound of Konda", "Plains"));
        app.Button("View deck list").Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.Button("Rename").Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.Type("Kept by keys", replace: true);
        app.Keyboard.Enter();
        app.WaitUntilIdle(60);
        app.Button("Tile Kept by keys").Should().Exist();
    }

    // A player with many decks: every one is listed and checked, the last can be reached and chosen
    // by mouse and by keyboard, and given to a bot. No deck at all: the built-in ones still play.
    [UiScenarioTheory]
    [InlineData("1280x720", 40)]
    [InlineData("1920x1080", 40)]
    [InlineData("1440x900", 1)]
    [InlineData("1280x720", 1)]
    [InlineData("1280x720", 0)]
    public void DeckSelect_WorksWithAnyNumberOfDecks(string size, int count)
    {
        var folder = Folder();
        for (var i = 1; i <= count; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"d{i:00}.json"),
                $$"""{"version":1,"name":"Deck {{i:00}}","format":"commander","commanders":["Isamaru, Hound of Konda"],"main":[{"count":1,"name":"Isamaru, Hound of Konda"},{"count":99,"name":"Plains"}]}""");
        }
        // One the engine refuses, with a long reason and two commanders to name.
        if (count > 0)
        {
            File.WriteAllText(Path.Combine(folder, "refused.json"),
                """{"version":1,"name":"A refused one","format":"commander","commanders":["Rograkh, Son of Rohgahh","Prava of the Steel Legion"],"main":[{"count":1,"name":"Rograkh, Son of Rohgahh"},{"count":1,"name":"Prava of the Steel Legion"},{"count":1,"name":"Consider"},{"count":97,"name":"Mountain"}]}""");
        }
        var files = Directory.GetFiles(folder).Length;
        var last = $"Deck {count:00}";
        using (var app = Launch(new ScenarioOptions { DeckSelect = true, DecksDir = folder, Size = size }))
        {
            app.Button("Format: Modern").Click();
            app.WaitUntilIdle();
            app.Button("Commander").Click();
            app.WaitUntilIdle(60);
            app.Button("5").Click(); // checked again for this table
            app.WaitUntilIdle(60);
            Screen(app).Should().NotContain("Checking the deck").And.Contain($"Showing all {files + 2} decks");
            if (count > 0) Screen(app).Should().Contain($"{files + 1} of {files + 2} available");
            app.Layout.ShouldBeClean();
            if (count > 0)
            {
                app.Button($"Tile {last}").Focus(); // the list scrolls to it
                app.WaitUntilIdle();
                app.Keyboard.Enter();
                app.WaitUntilIdle();
                app.Button("Change").Click();
                app.WaitUntilIdle();
                app.Button("For bot 4").Click();
                app.Button($"Bot tile {last}").Focus();
                app.WaitUntilIdle();
                app.Layout.ShouldBeClean();
                app.Keyboard.Enter();
                app.WaitUntilIdle();
                Screen(app).Should().Contain($"Bot 4 · {last}").And.Contain("Bot 1 · A mix of decks");
                app.Button("Tile A refused one").Focus();
                app.WaitUntilIdle();
                app.Button("Tile A refused one").Click();
                app.WaitUntilIdle();
                app.Button("Start game").Should().BeDisabled();
                Output.WriteLine(app.Screen.Capture($"decks-{count}-refused-{size}"));
                app.Layout.ShouldBeClean(); // the reason, five players and a line for each bot
                app.Button($"Tile {last}").Focus();
                app.Keyboard.Enter();
                app.WaitUntilIdle();
            }
            app.Layout.ShouldBeClean();
            app.Button("Start game").Click();
            app.WaitForScreen("Match", 90);
            app.Mulligan.Keep();
            app.WaitUntilIdle(60).Players.Should().Be(5);
        }
        Client.QuitAndWait(TimeSpan.FromSeconds(30));
        Directory.GetFiles(folder).Should().HaveCount(files);
        Directory.Delete(folder, recursive: true);
    }
}
