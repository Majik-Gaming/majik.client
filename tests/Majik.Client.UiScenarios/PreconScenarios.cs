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
        new(name.Replace(" ", "") + "_" + code, name, code, released, legend, new Card(land, 99));

    private static readonly Deck[] Lists =
    [
        Simple(Hounds, "Isamaru, Hound of Konda", "Plains", released: "2024-03-01"),
        Simple(Bogles, "Yargle and Multani", "Swamp", released: "2024-02-01"),
        // A card nobody has, and one a game refuses (Rograkh's ability is not proved).
        new("InventedTrouble_AAA", Broken, "AAA", "2024-01-01", "Lady Orca",
            new("Mountain", 97), new("Zzyzx of Nowhere", 1), new("Rograkh, Son of Rohgahh", 1)),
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
            foreach (var d in decks)
                Write(d.File + ".json", JsonSerializer.Serialize(new
                {
                    data = new
                    {
                        name = d.Name,
                        commander = new[] { new { name = d.Commander, count = 1 } },
                        mainBoard = d.Main.Select(c => new { name = c.Name, count = c.Count }),
                    },
                }));
        }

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
        Screen(app).Should().Contain($"Added {Hounds}. All 100 cards can be played.");
        app.Layout.ShouldBeClean();
        app.Button("Choose this deck").Click();
        app.WaitUntilIdle(60);
        app.Button($"Tile {Hounds}").Should().Exist();

        Open(app);
        Add(app, Bogles);
        Screen(app).Should().Contain($"Added {Bogles}. All 100 cards can be played.");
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
}
