using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>A look and its choice are one screen (CR 701.20, 701.22, 701.25), played by clicks in real games
/// from placed positions: a question that shows the cards looked at has no notice on top of it, a look with no
/// question has its notice, and a public reveal keeps its own.</summary>
public sealed class LookScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private ClientApp Position(string position, string size) =>
        Launch(new ScenarioOptions { Position = position, Seed = 1, Size = size }, $"{position}-{size}");

    private static void ReachMain(ClientApp app)
    {
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));
    }

    private static void WaitForNotice(ClientApp app)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (app.Nodes().All(n => n.Tag != "reveal-ok"))
        {
            if (DateTime.UtcNow > deadline) throw app.Failed("no notice came up");
            app.WaitUntilIdle();
        }
    }

    // Nothing but the question is on screen: the notice's only button is OK.
    private static void NoNotice(ClientApp app)
    {
        app.Nodes().Should().NotContain(n => n.Tag == "reveal-ok");
        app.Layout.ShouldBeClean();
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void Surveil1_WithElegantParlor_IsOneScreen(string size)
    {
        using var app = Position("look-surveil", size);
        ReachMain(app);
        app.Hand.Card("Elegant Parlor").Click();
        app.WaitForPrompt("Surveil");

        NoNotice(app);
        app.Texts.Should().Contain("Surveil 1: put it into your graveyard or leave it on top");
        app.Log.Should().ContainLine("You look at Mountain");
        app.Screen.Capture($"look-surveil-{size}");
        app.Modal.Card("Mountain").Click();
        app.Modal.Button("Done").Click();
        app.WaitForPrompt("Priority");
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseSurveil", StringComparison.Ordinal));
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void Scry2_WithCrystalBall_IsOneScreen(string size)
    {
        using var app = Position("look-scry", size);
        ReachMain(app);
        app.Board.Card("Crystal Ball").Click();
        app.WaitForKind("Scry");

        NoNotice(app);
        app.Texts.Should().Contain("Scry 2: put each on the bottom of your library or leave it on top");
        app.Screen.Capture($"look-scry-{size}");
        app.Modal.Button("Done").Click();
        app.WaitForPrompt("Priority");
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseScry", StringComparison.Ordinal));
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void LookingAtTheTopFour_ToTakeACreature_IsOneScreen(string size)
    {
        using var app = Position("look-top", size);
        ReachMain(app);
        app.Board.Card("Brightwood Tracker").Click();
        app.WaitForKind("LibraryPick");

        NoNotice(app);
        app.Texts.Should().Contain("You look at 4 cards").And.NotContain("Search your library");
        app.Modal.Button("Take nothing").Should().BeEnabled();
        app.Screen.Capture($"look-top-{size}");
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void MishrasBauble_ShowsItsNoticeOnce_UntilClosed(string size)
    {
        using var app = Position("look-bauble", size);
        ReachMain(app);
        app.Board.Card("Mishra's Bauble").Click();
        WaitForNotice(app);

        app.Texts.Should().Contain("You look at your library");
        app.Log.Should().ContainLine("You look at Mountain");
        app.Layout.ShouldBeClean();
        app.Screen.Capture($"look-bauble-{size}");
        app.Modal.Row("reveal-ok").Click();
        app.WaitForPrompt("Priority");
        NoNotice(app);
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void APublicReveal_KeepsItsNotice(string size)
    {
        using var app = Position("look-reveal", size);
        ReachMain(app);
        app.Hand.Card("Thoughtseize").Click();
        app.WaitForKind("Targets");
        app.Plate("opponent").Click();
        app.Primary.Click();
        WaitForNotice(app);

        app.Texts.Should().Contain("Bot reveals from their hand");
        app.Screen.Capture($"look-reveal-{size}");
        app.Modal.Row("reveal-ok").Click();
        app.WaitForKind("Reveal");
        app.Screen.Capture($"look-reveal-choice-{size}");
        app.Texts.Should().Contain("Revealed");
    }
}
