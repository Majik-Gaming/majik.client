using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>"Always choose this" (CR 603.5), played by clicks and keys in a real game: two Kor
/// Firewalkers and a Dragon's Claw (the "always-choose" position), so one Lightning Bolt leaves three
/// "you may gain 1 life" triggers waiting. Yes is remembered for the Firewalkers, no for the Claw,
/// and switching one off asks again.</summary>
public sealed class AlwaysChooseScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private const string Box = "always-choose";

    private static ScenarioOptions Position(string size) => new() { Position = "always-choose", Seed = 3, Size = size };

    private static void Start(ClientApp app)
    {
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));
    }

    // Bolt the opponent; stops at the first question, or back at priority with an empty stack.
    private static void Bolt(ClientApp app)
    {
        app.Hand.Card("Lightning Bolt").Click();
        app.WaitForPrompt("Targets");
        app.Plate("opponent").Click();
        app.Primary.Click();
        app.WaitForPrompt();
        Continue(app);
    }

    private static void Continue(ClientApp app)
    {
        for (var i = 0; i < 20; i++)
        {
            var s = app.State;
            switch (s.PromptKind)
            {
                case "YesNo": return;
                case "Priority" when s.Stack.Count == 0: return;
                case "OrderTriggers": app.Keyboard.Space(); break;
                case "Targets": app.Primary.Click(); break;
                default: app.Primary.Click(); break;
            }
            app.WaitForPrompt();
        }
    }

    private static bool Asks(ClientApp app, string card) => app.State.PromptText!.StartsWith(card, StringComparison.Ordinal);

    // Tick the box and answer, whichever of the two cards is asked first.
    private static List<string> AnswerAlways(ClientApp app, bool firstRun = true)
    {
        var asked = new List<string>();
        while (app.State.PromptKind == "YesNo")
        {
            var walker = Asks(app, "Kor Firewalker");
            asked.Add(walker ? "Kor Firewalker" : "Dragon's Claw");
            app.Modal.Row(Box).Click();
            app.Button(walker ? "Gain 1 life" : "Don't gain").Click();
            app.WaitForPrompt();
            Continue(app);
        }
        return asked;
    }

    [UiScenarioFact]
    public void Yes_AndNo_AreRemembered_PerAbility_AndCanBeSwitchedOff()
    {
        using var app = Launch(Position("1280x720"));
        Start(app);
        Bolt(app);
        app.Layout.ShouldBeClean();
        app.Screen.Capture("always-choose-question");

        AnswerAlways(app).Should().BeEquivalentTo(["Kor Firewalker", "Dragon's Claw"], "each ability is asked once");
        app.State.You.Life.Should().Be(22, "both Firewalkers gained, the Claw did not");
        app.State.Log.Where(l => l.Contains("(always choose)", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Contain("Kor Firewalker").And.Contain("Gain 1 life");
        app.Screen.Capture("always-choose-log");

        // The next spell: nothing is asked.
        Bolt(app);
        app.State.PromptKind.Should().Be("Priority");
        app.State.You.Life.Should().Be(24);
        app.State.Log.Count(l => l.Contains("(always choose)", StringComparison.Ordinal)).Should().Be(4);

        // Switch the Claw's answer off: it asks again, the Firewalkers still do not.
        app.Button("Auto 2  (R)").Click();
        app.Layout.ShouldBeClean();
        app.Screen.Capture("always-choose-answers");
        app.Modal.Row("off:Dragon's Claw").Click();
        app.Button("Close").Click();
        Bolt(app);
        app.State.PromptKind.Should().Be("YesNo");
        app.State.PromptText.Should().StartWith("Dragon's Claw");
        app.Button("Gain 1 life").Click();
        app.WaitForPrompt();
        Continue(app);
        app.State.You.Life.Should().Be(27);
        app.State.RejectionShown.Should().BeNullOrEmpty();
    }

    [UiScenarioFact]
    public void TheKeyboard_TicksTheBox_AndOpensTheList()
    {
        using var app = Launch(Position("1920x1080"));
        Start(app);
        Bolt(app);
        app.Screen.Capture("always-choose-question-1080");

        // Space and Enter on the focused box tick and untick it; neither answers the question.
        app.Modal.Row(Box).Focus();
        var sent = app.Commands.Count;
        app.Keyboard.Space();
        app.Keyboard.Enter();
        app.State.PromptKind.Should().Be("YesNo");
        app.Commands.Count.Should().Be(sent);

        app.Keyboard.Press("A");
        app.Screen.Capture("always-choose-ticked-1080");
        var walker = Asks(app, "Kor Firewalker");
        app.Button(walker ? "Gain 1 life" : "Don't gain").Focus();
        app.Keyboard.Enter();
        app.WaitForPrompt();
        Continue(app);
        while (app.State.PromptKind == "YesNo")
        {
            app.Button("Gain 1 life").Click();
            app.WaitForPrompt();
            Continue(app);
        }

        app.Keyboard.Press("R");
        app.Screen.Capture("always-choose-answers-1080");
        app.Layout.ShouldBeClean();
        app.Keyboard.Escape();
        app.State.ModalOpen.Should().BeFalse();
    }
}
