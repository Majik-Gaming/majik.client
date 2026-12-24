using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>
/// "Get precon decks" (#355566487) by clicks and typing. The lists are invented here, in MTGJSON's
/// format, and served from a folder: no scenario reaches the network and no real deck is in one.
/// </summary>
public sealed class PreconScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private const string Hounds = "Invented Hounds", Bogles = "Invented Bogles", Broken = "Invented Trouble";

    private sealed record Card(string Name, int Count);

    private sealed record Deck(string File, string Name, string Code, string Released, string Commander, params Card[] Main);

    private static Deck Simple(string name, string legend, string land, string code = "AAA", string released = "2024-01-02") =>
        new(name.Replace(" ", "")[..Math.Min(100, name.Replace(" ", "").Length)] + "_" + code, name, code, released, legend, new Card(land, 99));

    private static readonly Deck[] Lists =
    [
        Simple(Hounds, "Isamaru, Hound of Konda", "Plains", released: "2024-03-01"),
        Simple(Bogles, "Yargle and Multani", "Swamp", released: "2024-02-01"),
        // Two names no card has. (A card a game refuses changes with the engine: PreconCopyTests.)
        new("InventedTrouble_AAA", Broken, "AAA", "2024-01-01", "Lady Orca",
            new("Mountain", 97), new("Zzyzx of Nowhere", 1), new("Qwyjibo Behemoth", 1)),
    ];

    private sealed class Site : IDisposable
    {
        public string Source { get; } = Directory.CreateTempSubdirectory("majik-scenario-precon-site-").FullName;
        public string Cache { get; } = Directory.CreateTempSubdirectory("majik-scenario-precon-cache-").FullName;

        public Site(params Deck[] decks)
        {
            Write("DeckList.json", JsonSerializer.Serialize(new
            {
                data = decks.Select(d => new { code = d.Code, fileName = d.File, name = d.Name, releaseDate = d.Released, type = "Commander Deck" }),
            }));
            foreach (var d in decks) Write(d);
        }

        /// <summary>Publish another list for a deck.</summary>
        public void Write(Deck d) => Write(d.File + ".json", JsonSerializer.Serialize(new
        {
            data = new
            {
                name = d.Name,
                commander = new[] { new { name = d.Commander, count = 1 } },
                mainBoard = d.Main.Select(c => new { name = c.Name, count = c.Count }),
            },
        }));

        /// <summary>The deck files are asked for again.</summary>
        public void ForgetCache()
        {
            foreach (var file in Directory.GetFiles(Cache).Where(f => Path.GetFileName(f) != "added.json")) File.Delete(file);
        }

        /// <summary>The site is slow: the answer for a file does not come before <see cref="Answer"/>.</summary>
        public void Hold(string file) => File.WriteAllText(Path.Combine(Source, file + ".hold"), "");

        public void Answer(string file) => File.Delete(Path.Combine(Source, file + ".hold"));

        /// <summary>What was downloaded and kept, half-written files too.</summary>
        public int Kept => Directory.Exists(Cache) ? Directory.GetFiles(Cache).Length : 0;

        private void Write(string file, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            File.WriteAllBytes(Path.Combine(Source, file), bytes);
            File.WriteAllText(Path.Combine(Source, file + ".sha256"), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        public ScenarioOptions Options(string size = "1440x900") =>
            new() { DeckSelect = true, PreconSourceDir = Source, PreconCacheDir = Cache, Size = size };

        public void Dispose()
        {
            foreach (var folder in new[] { Source, Cache })
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { /* the client still holds it; the temp folder is cleared later */ }
        }
    }

    private static string Screen(ClientApp app) => string.Join('\n', app.Texts);

    private static void Open(ClientApp app)
    {
        app.Button("Get precon decks").Click();
        app.WaitUntilIdle(60);
    }

    private static void Add(ClientApp app, string name)
    {
        app.Button($"Add {name} (AAA)").Click();
        app.WaitUntilIdle(60);
    }

    [UiScenarioFact]
    public void GetAPrecon_AddIt_AndStartAFourSeatCommanderGame()
    {
        using var site = new Site(Lists);
        using var app = Launch(site.Options());

        Open(app);
        Screen(app).Should().Contain("Deck lists come from MTGJSON (mtgjson.com), MIT licence, Copyright 2018 - Present, Zach Halpern.")
            .And.Contain("Nothing about you or your decks is sent");
        app.Layout.ShouldBeClean();
        app.Type("hounds", replace: true); // the search box has the focus
        app.WaitUntilIdle();
        app.Button($"Add {Bogles} (AAA)").Should().NotExist();
        Add(app, Hounds);
        Screen(app).Should().Contain($"Added {Hounds}. All 100 cards can be played in a game of 2 players.");
        app.Button("Open in the deck builder").Should().NotExist();
        app.Layout.ShouldBeClean();
        app.Button("Choose this deck").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Hounds}").Should().Exist();

        Open(app);
        Add(app, Bogles);
        Screen(app).Should().Contain($"Added {Bogles}. All 100 cards can be played in a game of 2 players.");
        app.Button("Close").Click();
        app.WaitUntilIdle(60);

        app.Button("4").Click();
        app.WaitUntilIdle(60);
        app.Button("Change").Click();
        app.WaitUntilIdle();
        app.Button("For bot 1").Click();
        app.Button($"Bot tile {Bogles}").Click();
        app.WaitUntilIdle();
        app.Button("Done").Click();
        app.WaitUntilIdle();
        Screen(app).Should().Contain($"Bot 1 · {Bogles}");
        app.Button("Me").Click();
        app.Button("Start game").Click();
        app.WaitForScreen("Match", 90);
        app.Mulligan.Keep();
        var game = app.WaitUntilIdle(60);
        game.Players.Should().Be(4);
        game.You.Life.Should().Be(40); // CR 903.7
        Screen(app).Should().Contain(Bogles);
    }

    [UiScenarioFact]
    public void ADeckWithCardsNobodyCanPlay_SaysHowMany_AndTheyAreUnderToFix()
    {
        using var site = new Site(Lists);
        using var app = Launch(site.Options());
        Open(app);
        Add(app, Broken);
        Screen(app).Should().Contain($"Added {Broken}. 98 of 100 cards can be played in a game of 2 players. The other 2 are under \"To fix\" in the deck builder.")
            .And.Contain("Zzyzx of Nowhere").And.Contain("Qwyjibo Behemoth");
        Output.WriteLine(app.Screen.Capture("precon-not-ready"));
        app.Layout.ShouldBeClean();
        // A deck no game can start with is not offered to play, only to mend.
        app.Button("Choose this deck").Should().NotExist();
        app.Button("Open in the deck builder").Should().HaveFocus();
        app.Button("Close").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Broken}").Click();
        app.WaitUntilIdle(60);
        app.Button("Start game").Should().BeDisabled();

        Open(app);
        Add(app, Broken);
        Screen(app).Should().Contain($"Already in My decks as {Broken}.");
        app.Button("Choose this deck").Should().NotExist();
        app.Button("Open in the deck builder").Click();
        app.WaitForScreen("DeckBuilder", 60);
        app.WaitUntilIdle(60);
        Screen(app).Should().Contain("To fix").And.Contain("Zzyzx of Nowhere").And.Contain("Qwyjibo Behemoth");
    }

    [UiScenarioFact]
    public void TheSameDeckTwice_IsNotCopied_AndAChangedOneOnlyWhenAsked()
    {
        using var site = new Site(Lists);
        using var app = Launch(site.Options());
        Open(app);
        Add(app, Hounds);
        app.Button("Close").Click();
        app.WaitUntilIdle(60);
        Open(app);
        Screen(app).Should().Contain("In My decks");
        Add(app, Hounds);
        Screen(app).Should().Contain($"Already in My decks as {Hounds}.");
        app.Button("Choose this deck").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Hounds}").Should().Exist();
        Screen(app).Should().NotContain($"{Hounds} 2");

        app.Button("View deck list").Click();
        app.WaitUntilIdle();
        app.Button("Rename").Click();
        app.WaitUntilIdle();
        app.Type("My own pack", replace: true);
        app.Button("Save name").Click();
        app.WaitUntilIdle(60);

        // The same cards under another name are the same deck.
        Open(app);
        Add(app, Hounds);
        Screen(app).Should().Contain("Already in My decks as My own pack.");
        app.Button("Close").Click();
        app.WaitUntilIdle(60);

        // Another list of the same precon: asked, and the player's deck is left as it is.
        site.Write(Simple(Hounds, "Isamaru, Hound of Konda", "Mountain", released: "2024-03-01"));
        site.ForgetCache();
        Open(app);
        Add(app, Hounds);
        Screen(app).Should().Contain("You already have My own pack. Add another copy?");
        app.Button("Cancel").Should().HaveFocus();
        app.Layout.ShouldBeClean();
        app.Button("Cancel").Click();
        app.WaitUntilIdle();
        Screen(app).Should().NotContain("Add another copy?");
        app.Button("Close").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Hounds}").Should().NotExist();

        Open(app);
        Add(app, Hounds);
        app.Button("Add a copy").Click();
        app.WaitUntilIdle(60);
        app.Button("Close").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Hounds}").Should().Exist();
        app.Button("Tile My own pack").Should().Exist();
    }

    [UiScenarioFact]
    public void ADamagedDownload_SaysSo_AndNothingIsSaved()
    {
        using var site = new Site(Lists);
        var deck = Lists[0].File + ".json";
        File.WriteAllText(Path.Combine(site.Source, deck + ".sha256"), new string('0', 64));
        File.Delete(Path.Combine(site.Source, Lists[1].File + ".json"));
        using var app = Launch(site.Options());
        Open(app);
        Add(app, Hounds);
        Screen(app).Should().Contain("The download arrived damaged: it does not match its checksum.");
        app.Layout.ShouldBeClean();
        Add(app, Bogles);
        Screen(app).Should().Contain("MTGJSON answered with an error (404).");
        app.Button("Choose this deck").Should().NotExist();
        app.Button("Close").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Hounds}").Should().NotExist();
        Directory.GetFiles(site.Cache).Should().ContainSingle("only the list of decks was saved");
    }

    [UiScenarioFact]
    public void NoList_SaysSo_AndTryAgainAsksAgain()
    {
        using var site = new Site(Lists);
        var index = Path.Combine(site.Source, "DeckList.json");
        File.Move(index, index + ".away");
        using var app = Launch(site.Options());
        Open(app);
        Screen(app).Should().Contain("MTGJSON answered with an error (404).");
        app.Layout.ShouldBeClean();
        File.Move(index + ".away", index);
        app.Button("Try again").Click();
        app.WaitUntilIdle(60);
        app.Button($"Add {Hounds} (AAA)").Should().Exist();
    }

    // ── A slow site ─────────────────────────────────────────────────────

    [UiScenarioFact]
    public void LeavingWhileADeckIsOnItsWay_AddsNothingLate()
    {
        using var site = new Site(Lists);
        using var app = Launch(site.Options());
        var hounds = Lists[0].File + ".json";
        foreach (var leave in new Action[] { () => app.Button("Close").Click(), () => app.Keyboard.Escape() })
        {
            Open(app);
            site.Hold(hounds);
            app.Button($"Add {Hounds} (AAA)").Click();
            Screen(app).Should().Contain($"Getting {Hounds}...");
            app.Layout.ShouldBeClean();
            leave();
            app.WaitUntilIdle(60); // the box is gone and so is its request
            app.Button("Get precon decks").Should().Exist();
            site.Answer(hounds);
            Thread.Sleep(500);
            app.Button($"Tile {Hounds}").Should().NotExist();
            Screen(app).Should().NotContain($"Added {Hounds}");
            site.Kept.Should().Be(1, "only the list of decks was saved");
        }

        // It is asked for afresh, and the player may go straight to a game while one is on its way.
        Open(app);
        Add(app, Hounds);
        app.Button("Choose this deck").Click();
        app.WaitUntilIdle(60);
        Open(app);
        site.Hold(Lists[1].File + ".json");
        app.Button($"Add {Bogles} (AAA)").Click();
        app.Button("Close").Click();
        app.WaitUntilIdle(60);
        app.Button("Start game").Click();
        app.WaitForScreen("Match", 90);
        site.Answer(Lists[1].File + ".json");
        app.Mulligan.Keep();
        app.WaitUntilIdle(60);
        Screen(app).Should().NotContain(Bogles);
        site.Kept.Should().Be(3, "the list, one deck and which deck came from it");
    }

    [UiScenarioFact]
    public void AnotherDeckWhileOneIsOnItsWay_AddsOnlyTheSecond()
    {
        using var site = new Site(Lists);
        using var app = Launch(site.Options());
        Open(app);
        site.Hold(Lists[0].File + ".json");
        app.Button($"Add {Hounds} (AAA)").Click();
        Add(app, Bogles);
        Screen(app).Should().Contain($"Added {Bogles}.");
        site.Answer(Lists[0].File + ".json");
        Thread.Sleep(500);
        Screen(app).Should().Contain($"Added {Bogles}.").And.NotContain($"Added {Hounds}").And.NotContain($"Getting {Hounds}");
        app.Button("Choose this deck").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Bogles}").Should().Exist();
        app.Button($"Tile {Hounds}").Should().NotExist();
    }

    [UiScenarioFact]
    public void QuittingWhileADeckIsOnItsWay_EndsCleanly_AndSavesNothing()
    {
        using var site = new Site(Lists);
        var decks = Directory.CreateTempSubdirectory("majik-scenario-precon-decks-").FullName;
        using (var app = Launch(site.Options() with { DecksDir = decks }))
        {
            Open(app);
            site.Hold(Lists[0].File + ".json");
            app.Button($"Add {Hounds} (AAA)").Click();
        }
        var (exit, output) = Client.QuitAndWait(TimeSpan.FromSeconds(30));
        exit.Should().Be(0);
        output.Should().NotContain(line => line.Contains("[precons]", StringComparison.Ordinal)
            || line.Contains("ObjectDisposedException", StringComparison.Ordinal));
        site.Kept.Should().Be(1);
        Directory.GetFiles(decks).Should().BeEmpty();
        Directory.Delete(decks, recursive: true);
    }

    // ── What the player is told ─────────────────────────────────────────

    [UiScenarioFact]
    public void WithNoWayToTheSite_TheScreenSaysSo_AndNothingIsAskedOfIt()
    {
        using var app = Launch(new ScenarioOptions { DeckSelect = true }); // no folder stands for the site
        Open(app);
        Screen(app).Should().Contain("MTGJSON could not be reached.");
        app.Button("Try again").Should().HaveFocus();
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void AnOldCopy_IsUsedWithItsDate_WhenTheSiteGivesNoNewer()
    {
        using var site = new Site(Lists);
        using var app = Launch(site.Options("1280x720"));
        Open(app);
        Add(app, Hounds);
        app.Button("Close").Click();
        app.WaitUntilIdle(60);
        foreach (var file in Directory.GetFiles(site.Cache)) File.SetLastWriteTime(file, DateTime.Now.AddDays(-40));
        foreach (var file in Directory.GetFiles(site.Source)) File.Delete(file);
        var day = DateTime.Now.AddDays(-40).ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

        Open(app);
        var old = $"MTGJSON answered with an error (404). This is the copy saved on {day}.";
        Screen(app).Should().Contain(old);
        app.Layout.ShouldBeClean();
        Output.WriteLine(app.Screen.Capture("precon-old-list"));
        Add(app, Hounds);
        Screen(app).Should().Contain(old).And.Contain($"Already in My decks as {Hounds}. All 100 cards can be played in a game of 2 players.");
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void TheCheckIsForThePlayersChosen_AndAReadyMarkItRefusesGoes()
    {
        // A deck of a name on the ready list, with a card no game takes: the list here is invented.
        var ready = new Deck("InventedArmy_BLC", "Animated Army", "BLC", "2024-01-01", "Lady Orca",
            new("Mountain", 98), new("Zzyzx of Nowhere", 1));
        using var site = new Site([.. Lists, ready]);
        using var app = Launch(site.Options());
        Open(app);
        Add(app, Hounds);
        app.Button("Choose this deck").Click();
        app.WaitUntilIdle(60);
        app.Button("4").Click();
        app.WaitUntilIdle(60);
        Open(app);
        app.Texts.Should().Contain("Ready");
        Add(app, Bogles);
        Screen(app).Should().Contain($"Added {Bogles}. All 100 cards can be played in a game of 4 players.");
        app.Button("Add Animated Army (BLC)").Click();
        app.WaitUntilIdle(60);
        Screen(app).Should().Contain("Added Animated Army. 99 of 100 cards can be played in a game of 4 players.");
        app.Texts.Should().NotContain("Ready");
        app.Button("Add Animated Army (BLC)").Click();
        app.WaitUntilIdle(60);
        Screen(app).Should().Contain("Already in My decks as Animated Army. 99 of 100 cards can be played");
        app.Button("Open in the deck builder").Should().Exist();
    }

    [UiScenarioTheory]
    [InlineData("1024x640")]
    [InlineData("1280x720")]
    public void OddAndLongWords_AreShownAsTheyAre(string size)
    {
        var odd = "[b]Invented[/b] " + new string('W', 180);
        var deck = new Deck("Odd_AAA", odd, "AAA", "2024-01-01", "Lady Orca", new("Mountain", 96),
            new("[url=x]" + new string('Q', 150), 1), new("[i]Qwyjibo[/i]", 1), new("Zzyzx", 1));
        using var site = new Site(deck);
        using var app = Launch(site.Options(size));
        Open(app);
        BoxIsClean(app, size);
        app.Button($"Add {odd} (AAA)").Click();
        app.WaitUntilIdle(60);
        Output.WriteLine(app.Screen.Capture($"precon-odd-{size}"));
        Screen(app).Should().Contain("[b]Invented[/b]").And.Contain("97 of 100 cards can be played").And.Contain("[i]Qwyjibo[/i]");
        BoxIsClean(app, size);
        site.Write(deck with { Main = [new("Mountain", 99)] });
        site.ForgetCache();
        app.Button($"Add {odd} (AAA)").Click();
        app.WaitUntilIdle(60);
        Screen(app).Should().Contain("Add another copy?");
        BoxIsClean(app, size);
    }

    // At the smallest window the panel beside the decks runs off the bottom, with or without the
    // new button (#354206614): there only what the audit says of the precon box counts.
    private static void BoxIsClean(ClientApp app, string size)
    {
        if (size != "1024x640")
        {
            app.Layout.ShouldBeClean();
            return;
        }
        app.WaitUntilIdle();
        app.Call("audit", new System.Text.Json.Nodes.JsonObject { ["name"] = app.TestName })["findings"]!.AsArray()
            .Select(f => f!.ToJsonString()).Where(f => f.Contains("PreconDecks", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    // As many decks as MTGJSON lists today, with names as long as the index may hold.
    [UiScenarioTheory]
    [InlineData("1024x640")]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    [InlineData("3440x1440")]
    public void AFullList_FitsTheWindow_AndWorksByKeyboard(string size)
    {
        var many = Enumerable.Range(1, 205)
            .Select(i => Simple($"Invented Deck {i:000}", "Isamaru, Hound of Konda", "Plains", code: "BBB",
                released: $"{2000 + i % 24}-01-02"))
            .Append(Simple("Invented " + new string('W', 180), "Isamaru, Hound of Konda", "Plains", released: "2030-01-02"))
            .ToArray();
        using var site = new Site(many);
        using var app = Launch(site.Options(size));
        // At the smallest window the panel beside the decks runs off the bottom, with or without
        // this button (#354206614): there only the precon box is audited.
        if (size != "1024x640") app.Layout.ShouldBeClean(); // deck select with the new button
        app.Button("Get precon decks").Should().Exist();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        app.Button("Get precon decks").Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle(60);
        Output.WriteLine($"206 rows listed in {watch.ElapsedMilliseconds} ms");
        Screen(app).Should().Contain("WWWW").And.NotContain("could not be read");
        BoxIsClean(app, size);
        Output.WriteLine(app.Screen.Capture($"precon-list-{size}"));
        app.Type("deck 057", replace: true);
        app.WaitUntilIdle();
        app.Button("Add Invented Deck 056 (BBB)").Should().NotExist();
        app.Keyboard.Tab(); // the box's clear button
        app.Button("Add Invented Deck 057 (BBB)").Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle(60);
        Screen(app).Should().Contain("Added Invented Deck 057. All 100 cards can be played in a game of 2 players.");
        app.Button("Choose this deck").Should().HaveFocus();
        BoxIsClean(app, size);
        Output.WriteLine(app.Screen.Capture($"precon-ready-{size}"));
        app.Keyboard.Escape();
        app.WaitUntilIdle();
        app.Button("Choose this deck").Should().NotExist();
        app.Button("Get precon decks").Should().Exist();
    }
}
