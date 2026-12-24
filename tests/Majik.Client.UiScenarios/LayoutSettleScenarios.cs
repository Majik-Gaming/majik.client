using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>What is drawn from the layout's rects (the glass behind the text blocks, the stack's
/// words, the combat line) follows the layout as it settles, with no new view from the game.</summary>
public sealed class LayoutSettleScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    // A change places the inlay once, and once or twice more while a wrapped line finds its height.
    private const int PlacementsPerChange = 3;

    [UiScenarioFact]
    public void TheInlayFollowsTheLog_AndASelectedAttackerLightsTheCombatLine()
    {
        using var app = Launch(new() { Position = "attack-table", Seed = 1, FullControl = true });
        for (var i = 0; i < 40 && app.WaitUntilIdle(60).PromptKind != "Attackers"; i++) app.Primary.Click();
        app.Prompt.Should().BeAttackers();
        var placed = Settled(app, "the attack prompt");
        app.State.CombatLineLit.Should().BeFalse();

        foreach (var (change, act) in new (string, Action)[]
        {
            ("the log hidden", () => app.Keyboard.Press("l")),
            ("the log shown", () => app.Keyboard.Press("l")),
            ("the log widened or narrowed", () => app.Button("‹›").Click()),
        })
        {
            act();
            var now = Settled(app, change);
            (now - placed).Should().BeInRange(1, PlacementsPerChange, change);
            placed = now;
        }

        app.Board.Card("Savannah Lions").Click();
        Settled(app, "an attacker selected").Should().BeInRange(placed + 1, placed + PlacementsPerChange);
        app.State.CombatLineLit.Should().BeTrue("attackers are declared, though the game has sent no new view");
    }

    // The placements made once the screen stands still: the glass is where its blocks are, and
    // nothing is placed again while nothing moves.
    private static int Settled(ClientApp app, string after)
    {
        app.WaitUntilIdle(60);
        app.Screen.Capture($"settle-{after.Replace(' ', '-')}"); // two frames
        var placed = app.State.InlayPlacements;
        app.State.GlassStale.Should().BeFalse($"after {after}");
        for (var i = 0; i < 10; i++) app.State.InlayPlacements.Should().Be(placed, $"nothing moves after {after}");
        return placed;
    }
}
