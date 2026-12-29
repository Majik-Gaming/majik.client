using Majik.Client.Session.Scripting;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

public sealed class PaymentCountsScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static readonly ScenarioOptions Position = new()
    {
        Position = PaymentCountsPosition.Name, FullControl = true, AutoPayMana = true, Size = "1280x720",
    };

    private static GameState Start(ClientApp app)
    {
        app.Mulligan.Keep();
        return app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));
    }

    [UiScenarioTheory]
    [InlineData(true, 3)]
    [InlineData(false, 1)]
    public void Converge_YouCanTakeTheProposedColorsOrChooseYourOwnSources(bool automatic, int colors)
    {
        using var app = Launch(Position);
        var before = Start(app);
        app.Hand.Card(PaymentCountsPosition.Converge).Click();

        app.WaitForPrompt().PromptKind.Should().Be("PayMana");
        app.Texts.Should().Contain(t => t.Contains("Counts the colors of mana you spend. Automatic payment gives 3.",
            StringComparison.Ordinal));
        if (automatic)
        {
            app.Layout.ShouldBeClean();
            app.Keyboard.Space();
        }
        else
        {
            var swamps = before.You.Battlefield.Where(c => c.Name == "Swamp").ToList();
            swamps.Should().HaveCount(3);
            foreach (var swamp in swamps) app.Board.Card(swamp.Id).Click();
            app.Texts.Should().Contain(t => t.Contains("Chosen 3:", StringComparison.Ordinal));
            app.Button("Pay with 3 chosen").Click();
        }

        app.WaitForPrompt("Priority");
        var after = app.PassUntil(s => s.Stack.Count == 0);
        after.You.Life.Should().Be(before.You.Life - colors);
        after.You.HandCount.Should().Be(before.You.HandCount - 1 + colors);
        after.RejectionShown.Should().BeNullOrEmpty();
    }

    [UiScenarioFact]
    public void AChosenDualLand_LeavesTheCountLabeledAsTheAutomaticProposal()
    {
        using var app = Launch(Position);
        var before = Start(app);
        app.Hand.Card(PaymentCountsPosition.Converge).Click();
        app.WaitForPrompt("PayMana");

        foreach (var name in new[] { "Swamp", "Island", PaymentCountsPosition.Dual })
            app.Board.Card(name).Click();

        app.Texts.Should().Contain(t => t.Contains("Automatic payment gives 3.", StringComparison.Ordinal));
        app.Texts.Should().Contain(t => t.Contains("Chosen 3:", StringComparison.Ordinal)
            && t.Contains(PaymentCountsPosition.Dual, StringComparison.Ordinal));
        app.Button("Pay with 3 chosen").Click();
        app.WaitForPrompt("Priority");
        var after = app.PassUntil(s => s.Stack.Count == 0);

        var colors = before.You.Life - after.You.Life;
        colors.Should().BeInRange(2, 3, "the engine chooses which color the dual land supplies");
        after.You.HandCount.Should().Be(before.You.HandCount - 1 + colors);
        Output.WriteLine($"The chosen sources paid with {colors} colors.");
    }

    // CR 601.2g: four mana floats for a cost of three, so the engine names no source.
    [UiScenarioFact]
    public void FloatingManaThatPaysEverything_OffersNoSourceToClick()
    {
        using var app = Launch(Position);
        var before = Start(app);
        foreach (var land in before.You.Battlefield.Where(c => c.Name == "Swamp").Append(before.You.Battlefield.First(c => c.Name == "Mountain")))
        {
            app.Board.Card(land.Id).Click();
            app.WaitForPrompt("Priority");
        }
        app.Hand.Card(PaymentCountsPosition.Converge).Click();

        app.WaitForPrompt("PayMana");
        app.State.Hint.Should().StartWith("Your floating mana pays this.");
        app.State.You.Battlefield.Should().OnlyContain(c => c.Highlight == "None");
        app.Board.Card("Forest").Click();
        app.Texts.Should().NotContain(t => t.Contains("chosen", StringComparison.OrdinalIgnoreCase)
            || t.Contains("click your lands", StringComparison.OrdinalIgnoreCase));
        app.Layout.ShouldBeClean();

        app.Keyboard.Space();
        app.WaitForPrompt("Priority");
        app.State.Stack.Should().ContainSingle();
        app.State.RejectionShown.Should().BeNullOrEmpty();
    }

    [UiScenarioFact]
    public void Sunburst_AsksWhatToSpendForX()
    {
        using var app = Launch(Position);
        Start(app);
        app.Hand.Card(PaymentCountsPosition.Sunburst).Click();
        app.WaitForPrompt("ChooseX");
        app.Modal.Row("plus").Click();
        app.Modal.Row("plus").Click();
        app.Modal.Button("X = 2").Click();

        app.WaitForPrompt().PromptKind.Should().Be("PayMana");
        app.Texts.Should().Contain(t => t.Contains("Automatic payment gives 2.", StringComparison.Ordinal));
        app.Keyboard.Space();
        app.WaitForPrompt("Priority");
        var after = app.PassUntil(s => s.Stack.Count == 0);
        after.You.Battlefield.Should().Contain(c => c.Name == PaymentCountsPosition.Sunburst);
        after.You.Battlefield.Where(c => c.IsLand && c.Tapped).Select(c => c.Name).Distinct().Should().HaveCount(2);
    }

    [UiScenarioTheory]
    [InlineData(PaymentCountsPosition.Adamant, 3)]
    [InlineData(PaymentCountsPosition.Ordinary, 1)]
    public void AnOrdinarySpellOrASatisfiedThreshold_PaysWithoutAQuestion(string spell, int redSources)
    {
        using var app = Launch(Position);
        Start(app);
        app.Hand.Card(spell).Click();
        if (spell == PaymentCountsPosition.Ordinary)
        {
            app.WaitForPrompt("Targets");
            app.Plate("opponent").Click();
            app.Primary.Click();
        }

        var paid = app.WaitForPrompt();
        paid.PromptKind.Should().Be("Priority");
        paid.Stack.Should().ContainSingle();
        paid.You.Battlefield.Count(c => c.Tapped && c.Name is ("Mountain" or PaymentCountsPosition.Dual))
            .Should().BeGreaterThanOrEqualTo(redSources);
    }
}
