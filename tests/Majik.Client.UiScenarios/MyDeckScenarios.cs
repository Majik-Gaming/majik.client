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
}
