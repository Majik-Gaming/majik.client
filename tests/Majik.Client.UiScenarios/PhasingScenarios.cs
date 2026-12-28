using FluentAssertions;
using Majik.Client.Session.Scripting;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

public sealed class PhasingScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    [UiScenarioFact]
    public void DefiantAndItsTargetReturnAtTheSameKeys()
    {
        using var app = Launch(Options);
        var (ship, target) = PhaseOut(app);
        app.State.You.Battlefield.Should().NotContain(card => card.Id == ship || card.Id == target);
        app.Button("2 phased out").Click();
        app.FanPoints(0.5f).Select(card => card.Id).Should().BeEquivalentTo([ship, target]);
        app.FanPoints(0.5f).Should().OnlyContain(card => !card.Choosable);
        app.Layout.ShouldBeClean();
        app.Keyboard.Escape();

        for (var i = 0; i < 80 && !app.State.You.Battlefield.Any(card => card.Id == ship); i++)
        {
            var state = app.AcknowledgeReveals();
            if (state.PromptKind == "Choice" && state.PromptText?.StartsWith("Discard", StringComparison.Ordinal) == true)
                DiscardInHand(app, state);
            else
            {
                state.PromptKind.Should().BeOneOf("Priority", "Attackers", "Blockers");
                app.Primary.Click();
            }
            app.WaitForPrompt(timeoutS: 60);
        }

        app.State.You.Battlefield.Select(card => card.Id).Should().Contain([ship, target]);
        app.State.Log.Should().Contain(line => line.EndsWith("phase in", StringComparison.Ordinal));
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void TheResultScreenOpensTheFinalPhasedOutFan_AndClosesBackToTheResult()
    {
        using var app = Launch(Options);
        PhaseOut(app);
        app.Button("Concede").Click();
        app.Button("Really concede?").Click();
        app.WaitForScreen("GameOver");

        // The driver reports no fan over a finished match: the fan's own Close button shows it is up.
        app.Button("Review phased-out permanents").Click();
        app.Button("Close").Should().Exist();
        app.Keyboard.Escape();
        app.Button("Review phased-out permanents").Click();
        app.Button("Close").Click();
        app.Button("Review phased-out permanents").Click();
        app.Button("Close").Should().Exist();
    }

    private static ScenarioOptions Options => new() { Position = PhasingPosition.Table, Seed = 1, FullControl = true, Size = "1440x900" };

    private static (Guid Ship, Guid Target) PhaseOut(ClientApp app)
    {
        app.Mulligan.Keep();
        var initial = app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));
        var ship = initial.You.Hand.Single(card => card.Name == PhasingPosition.Ship);
        var target = initial.You.Battlefield.Single(card => card.Name == PhasingPosition.Creature);
        app.Hand.Card(ship.Id).Click();
        app.WaitUntilIdle();
        if (app.State.PromptKind == "PayMana") app.Button("Pay automatically").Click();
        app.PassUntil(s => s.PromptKind == "Targets");
        app.Board.Card(target.Id).Click();
        app.Primary.Click();
        app.PassUntil(s => s.Log.Any(line => line.EndsWith("phase out", StringComparison.Ordinal)));

        return (ship.Id, target.Id);
    }
}
