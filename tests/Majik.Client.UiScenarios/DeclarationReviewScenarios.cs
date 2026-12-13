using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

public sealed class DeclarationReviewScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    [UiScenarioFact]
    public void PalaceGuard_BlocksThree_RemovesTheMiddlePair_AndDividesDamage()
    {
        using var app = Launch(new ScenarioOptions { Position = "multi-block", Seed = 5571, Headless = true });
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Blockers");
        var guard = app.Board.Card("Palace Guard");
        var first = app.OpponentBoard.Card("Memnite");
        var middle = app.OpponentBoard.Card("Savannah Lions");
        var last = app.OpponentBoard.Card("Grizzly Bears");
        var pairs = $"Block[{guard.Node.Id}>{first.Node.Id},{guard.Node.Id}>{last.Node.Id}]";

        guard.Click();
        first.Click();
        middle.Click();
        last.Click();
        app.Texts.Should().Contain(t => t.Contains("0 slots left", StringComparison.Ordinal));
        middle.Should().Glow(Glow.Target);
        middle.Click();
        app.Texts.Should().Contain(t => t.Contains("1 slot left", StringComparison.Ordinal));
        app.Primary.Click();
        app.PassUntil(s => s.PromptKind == "DamageDivision");

        app.State.Commands.Single(c => c.StartsWith("DeclareBlockers ", StringComparison.Ordinal)).Should().EndWith(pairs);
        var recipients = app.Nodes().Where(n => n.Tag?.StartsWith("value:", StringComparison.Ordinal) == true);
        recipients.Select(n => n.Tag).Should().BeEquivalentTo(new[] { $"value:{first.Node.Id}", $"value:{last.Node.Id}" });
        app.Modal.Button("Deal damage").Click();
        app.WaitUntilIdle().You.Life.Should().Be(18);
    }

    [UiScenarioFact]
    public void Review_ShowsTheFreeAttackAndCanBeAnsweredByClick()
    {
        using var app = Launch(new ScenarioOptions { Position = "declaration-review", Seed = 5584 });
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Attackers");
        var juggernaut = app.Board.Card("Juggernaut");
        var jace = app.OpponentBoard.Card("Jace Beleren");
        for (var i = 0; i < 8; i++)
        {
            juggernaut.Click();
            app.Plate("opponent").Click();
            app.Primary.Click();
            app.WaitForPrompt("YesNo");
            app.Modal.Button("Don't pay").Click();
            app.WaitForPrompt("Attackers");
        }

        app.Prompt.Should().BeAttackers().WithHeadline("Review your attack");
        app.State.RejectionShown.Should().Contain("was not paid").And.Contain("Jace Beleren");
        juggernaut.Should().Glow(Glow.Attacking);
        var proposed = $"{juggernaut.Node.Id}>{jace.Node.Id}";

        app.Button("Clear").Click();
        app.Primary.Click();
        var refused = app.WaitUntilIdle();
        refused.RejectionShown.Should().Contain("508.1d").And.Contain("was not paid");
        app.Prompt.Should().BeAttackers();
        app.Layout.ShouldBeClean();
        app.Button("Restore proposal").Click();
        app.Call("drive-declaration-review");
        app.WaitUntilIdle().Commands.Last(c => c.StartsWith("DeclareAttackers ", StringComparison.Ordinal))
            .Should().Contain(proposed);
        app.Log.Should().ContainLine("Juggernaut attacks Jace Beleren");
    }

    [UiScenarioFact]
    public void Review_ShowsTheFreeBlockAndCanBeEditedByClick()
    {
        using var app = Launch(new ScenarioOptions { Position = "block-review", Seed = 5584 });
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Blockers");
        var memnite = app.Board.Card("Memnite");
        var courser = app.Board.Card("Centaur Courser");
        var breaker = app.OpponentBoard.Card("Breaker of Armies");
        var bear = app.OpponentBoard.Card("Runeclaw Bear");
        for (var i = 0; i < 8; i++)
        {
            memnite.Click();
            breaker.Click();
            courser.Click();
            bear.Click();
            app.Primary.Click();
            app.WaitForPrompt("YesNo");
            app.Modal.Button("Don't pay").Click();
            app.WaitForPrompt("Blockers");
        }

        app.Prompt.Should().BeBlockers().WithHeadline("Review your blocks");
        app.State.RejectionShown.Should().Contain("509.1f").And.Contain("Memnite");
        memnite.Should().Glow(Glow.Blocking);

        app.Button("Clear blocks").Click();
        app.Primary.Should().BeDisabled();
        app.Prompt.Should().BeBlockers();
        app.Button("Restore proposal").Click();
        courser.Click();
        bear.Click();
        app.Primary.Click();
        app.WaitForPrompt("YesNo");
        app.Modal.Button("Don't pay").Click();
        app.WaitForPrompt("Blockers");

        app.Prompt.Should().BeBlockers().WithHeadline("Review your blocks");
        app.Call("drive-declaration-review");
        app.WaitUntilIdle();
        app.Log.Should().ContainLine("Memnite blocks Breaker of Armies");
    }
}
