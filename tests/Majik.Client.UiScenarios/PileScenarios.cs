using Majik.Client.Ui.Scenario;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>Twenty identical Treasure tokens drawn as one pile (the "treasure-pile" position): a cost of
/// {3}{U}{U} is paid by picking five of them, by clicks and by keys, and a pick can be undone.</summary>
public sealed class PileScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static readonly ScenarioOptions Position =
        new() { Position = "treasure-pile", Seed = 1, FullControl = true, Size = "1280x720" };

    private static readonly ScenarioOptions Large = Position with { Size = "1920x1080" };

    private static void CastGang(ClientApp app)
    {
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));
        app.Hand.Card("Air Elemental").Click();
        app.WaitForPrompt("PayMana");
    }

    // The engine names the token "Treasure Token" (CR 111.4); an older one, "Treasure".
    private static bool IsTreasure(string? name) => name?.StartsWith("Treasure", StringComparison.Ordinal) == true;

    private static List<ScreenNode> Treasures(ClientApp app, bool chosen) => app.Nodes()
        .Where(n => n.Visible && n.Kind == ScreenNodeKind.Card && n.Zone == "battlefield" && IsTreasure(n.Name) && (n.Glow == "Chosen") == chosen)
        .OrderBy(n => n.Rect.X).ToList();

    private static void Take(ClientApp app) => app.Board.Card(Treasures(app, chosen: false)[0].Id!.Value).Click();

    // The counts on the two piles: the rest, then the picked ones.
    private static void ShouldShow(ClientApp app, string rest, string picked)
    {
        Treasures(app, chosen: false).Select(n => n.Pile).Where(p => p.Length > 0).Should().Equal(rest);
        Treasures(app, chosen: true).Select(n => n.Pile).Where(p => p.Length > 0).Should().Equal(picked);
    }

    [UiScenarioFact]
    public void FiveOfTwentyTreasures_PayByClicks_AndAPickIsUndone()
    {
        using var app = Launch(Position);
        CastGang(app);

        for (var i = 0; i < 6; i++) Take(app);
        app.Button("Pay with 6 chosen").Should().BeEnabled();
        ShouldShow(app, "×14", "6 of 20");
        app.Plate("you").Hover(); // away from the pile, whose preview covers it
        app.Screen.Capture("treasure-pile-chosen");
        app.Layout.ShouldBeClean();

        // A click on a chosen one puts it back.
        app.Board.Card(Treasures(app, chosen: true)[0].Id!.Value).Click();
        app.Button("Pay with 5 chosen").Should().BeEnabled();
        ShouldShow(app, "×15", "5 of 20");

        app.Primary.Click();
        app.WaitForPrompt("Priority");
        app.State.Stack.Should().ContainSingle();
        app.State.You.Battlefield.Count(c => IsTreasure(c.Name)).Should().Be(15);
    }

    // The mouse stays where it is: the split must not slide the pile out from under it.
    [UiScenarioFact]
    public void ClicksInOnePlace_TakeOneEach_AndGiveOneBackEach()
    {
        using var app = Launch(Position);
        CastGang(app);

        app.Board.Card(Treasures(app, chosen: false)[0].Id!.Value).ClickAt(0.85f, 0.5f);
        for (var i = 0; i < 4; i++) app.ClickAgain();
        ShouldShow(app, "×15", "5 of 20");

        app.Board.Card(Treasures(app, chosen: true)[0].Id!.Value).ClickAt(0.15f, 0.5f);
        for (var i = 0; i < 3; i++) app.ClickAgain();
        ShouldShow(app, "×19", "1 of 20");
    }

    // The same picture on a large window: both piles, clear of the other rows.
    [UiScenarioFact]
    public void TheTwoPiles_AreLaidOutCleanly_AtFullHd()
    {
        using var app = Launch(Large);
        CastGang(app);

        for (var i = 0; i < 12; i++) Take(app);
        // The preview of the pile just clicked stands beside both halves.
        app.Screen.Capture("treasure-pile-preview-1080");
        ShouldShow(app, "×8", "12 of 20");
        app.Plate("you").Hover();
        app.Screen.Capture("treasure-pile-chosen-1080");
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void FiveOfTwentyTreasures_PayByKeysAlone()
    {
        using var app = Launch(Position);
        CastGang(app);

        // Tab to the pile once; each Enter takes the next one, the focus staying on the pile.
        app.Board.Card(Treasures(app, chosen: false)[0].Id!.Value).Focus();
        for (var i = 0; i < 5; i++) app.Keyboard.Enter();
        ShouldShow(app, "×15", "5 of 20");

        // And back: Tab to the chosen pile, Enter returns one.
        app.Board.Card(Treasures(app, chosen: true)[0].Id!.Value).Focus();
        app.Keyboard.Enter();
        ShouldShow(app, "×16", "4 of 20");

        app.Board.Card(Treasures(app, chosen: false)[0].Id!.Value).Focus();
        app.Keyboard.Enter();
        app.Button("Pay with 5 chosen").Focus();
        app.Keyboard.Enter();
        app.WaitForPrompt("Priority");
        app.State.You.Battlefield.Count(c => IsTreasure(c.Name)).Should().Be(15);
    }
}
