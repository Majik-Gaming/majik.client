using System.Text.Json.Nodes;
using Majik.Client.UiScenarios.Driver;
using Majik.Client.Ui.Scenario;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>Which floating mana pays (CR 601.2h), played by clicks and keys in a real game: a
/// Treasure token, two Forests and Grizzly Bears (the "floating-mana" position). The player takes red
/// from the Treasure and green from both Forests, so one mana is left over and which is theirs.</summary>
public sealed class FloatingManaScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    // Full control, so the client does not pass for you and empty the pool before it is read.
    private static readonly ScenarioOptions Position =
        new() { Position = "floating-mana", Seed = 5, FullControl = true, Size = "1280x720" };
    private const int Red = 3, Green = 4;

    // Treasure red, two Forests, cast: the window of the floating-mana choice.
    private static void CastBears(ClientApp app)
    {
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));
        var forests = app.State.You.Battlefield.Where(c => c.Name == "Forest").Select(c => c.Id).ToList();
        // The engine names the token "Treasure Token" (CR 111.4); an older one, "Treasure".
        app.Board.Card(app.State.You.Battlefield.First(c => c.Name.StartsWith("Treasure", StringComparison.Ordinal)).Name).Click();
        var red = app.Nodes().Single(n => n.Tag is { } t && t.StartsWith("ability:", StringComparison.Ordinal)
            && t.EndsWith("|R", StringComparison.Ordinal)).Tag!;
        app.Modal.Row(red).Click();
        app.WaitForPrompt("Priority");
        foreach (var forest in forests)
        {
            app.Board.Card(forest).Click();
            app.WaitForPrompt("Priority");
        }
        app.State.You.Pool.Should().Equal(0, 0, 0, 1, 2, 0);
        app.Hand.Card("Grizzly Bears").Click();
        app.WaitForPrompt("PayMana");
        app.State.ModalOpen.Should().BeTrue("the window stops the payment, also with auto-pay on");
        app.Texts.Should().Contain("Which mana do you spend?");
    }

    private static void ShouldHaveCast(ClientApp app, int red, int green)
    {
        app.WaitForPrompt("Priority");
        app.State.Stack.Should().ContainSingle();
        app.State.You.Pool.Should().Equal(0, 0, 0, red, green, 0);
    }

    // S1: setting on, mouse. Without the window the client answers this prompt by itself.
    [UiScenarioFact]
    public void WithAutoPayOn_ThePickerStops_AndMinusOnTheTreasureKeepsItsMana()
    {
        using var app = Launch(Position);
        CastBears(app);
        app.Layout.ShouldBeClean();
        app.Screen.Capture("floating-mana-picker");

        // The engine proposes to spend the Treasure's red mana; keep it instead.
        app.Modal.Row("minus:0").Click();
        app.Modal.Button("Pay").Click();

        ShouldHaveCast(app, red: 1, green: 0);
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseMana Mana[;", StringComparison.Ordinal) && c.Contains("={1}", StringComparison.Ordinal));
    }

    // S2: setting off, the same window, and no words about clicking lands.
    [UiScenarioFact]
    public void WithAutoPayOff_TheSamePicker_WithNoTextAboutLands()
    {
        using var app = Launch(Position with { AutoPayMana = false });
        CastBears(app);

        app.Texts.Should().NotContain(t => t.Contains("click your lands", StringComparison.OrdinalIgnoreCase)
            || t.Contains("Choose your mana sources", StringComparison.OrdinalIgnoreCase));
        app.Button("Pay").Should().BeEnabled();
        app.Screen.Capture("floating-mana-picker-manual");
    }

    // S3: keyboard only. Space at once pays the engine's proposal.
    [UiScenarioFact]
    public void Space_PaysTheProposal()
    {
        using var app = Launch(Position);
        CastBears(app);

        app.Keyboard.Space();

        ShouldHaveCast(app, red: 0, green: 1); // the engine's proposal spends the Treasure's mana
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseMana Mana[]", StringComparison.Ordinal));
    }

    // S3: keyboard only. Tab and Enter change it first.
    [UiScenarioFact]
    public void TabAndEnter_ChangeTheChoice_ThenPay()
    {
        using var app = Launch(Position);
        CastBears(app);

        app.Modal.Row("minus:0").Focus();
        app.Keyboard.Enter();
        app.Button("Pay").Focus();
        app.Keyboard.Enter();

        ShouldHaveCast(app, red: 1, green: 0);
    }

    // The driver of the click-driven games (debug/UiDriver) answers the window by the same presses.
    [UiScenarioFact]
    public void TheClickDriver_AnswersThePicker_ByMouse() => DriverAnswers("mouse");

    [UiScenarioFact]
    public void TheClickDriver_AnswersThePicker_ByKeyboard() => DriverAnswers("keyboard");

    private void DriverAnswers(string input)
    {
        using var app = Launch(Position, $"TheClickDriver.{input}");
        CastBears(app);

        app.Call("drive-floating-mana", new JsonObject { ["input"] = input });

        ShouldHaveCast(app, red: 1, green: 0);
    }

    // S4: Esc takes the cast back; the mana stays floating (CR 734.1).
    [UiScenarioFact]
    public void Escape_ReturnsTheCard_AndKeepsTheMana()
    {
        using var app = Launch(Position);
        CastBears(app);

        app.Keyboard.Escape();

        app.WaitForPrompt("Priority");
        app.State.You.Hand.Select(c => c.Name).Should().Contain("Grizzly Bears");
        app.State.You.Pool.Should().Equal(0, 0, 0, 1, 2, 0);
    }

    // S5: setting on, lands only: no window and no stop at the payment.
    [UiScenarioFact]
    public void WithLandsOnly_ThePickerNeverAppears()
    {
        using var app = Launch(Position);
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));

        app.Hand.Card("Grizzly Bears").Click();

        app.WaitForPrompt("Priority");
        app.State.Stack.Should().ContainSingle();
        app.State.ModalOpen.Should().BeFalse();
    }

    // S6: two quick presses of Pay send one command.
    [UiScenarioFact]
    public void TwoPressesOfPay_SendOneCommand()
    {
        using var app = Launch(Position);
        CastBears(app);

        app.Keyboard.Space();
        app.Keyboard.Space();

        app.WaitForPrompt("Priority");
        app.State.Commands.Count(c => c.StartsWith("ChooseMana ", StringComparison.Ordinal)).Should().Be(1);
        app.State.RejectionShown.Should().BeNullOrEmpty();
    }
}
