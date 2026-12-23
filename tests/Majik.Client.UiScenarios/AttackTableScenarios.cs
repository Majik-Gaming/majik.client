using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>Four seats, a real engine game from a set start, played only by clicks and keys: choose
/// whom each creature attacks (CR 508.1b), and the board follows whose turn it is.</summary>
public sealed class AttackTableScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static readonly ScenarioOptions Table = new() { Position = "attack-table", Seed = 1, FullControl = true };

    [UiScenarioFact]
    public void Attack_TwoBots_ReAimOne_AndAttackWithAllAtAChosenBot() => AttackAt(Table);

    [UiScenarioFact]
    public void Attack_TwoBots_At1280() => AttackAt(Table with { Size = "1280x720" });

    [UiScenarioFact]
    public void Attack_TwoBots_At1920() => AttackAt(Table with { Size = "1920x1080" });

    private void AttackAt(ScenarioOptions options)
    {
        using var app = Launch(options);
        ToAttack(app);
        var bots = app.State.Others;
        app.State.Players.Should().Be(4);
        app.Prompt.Should().BeAttackers();
        // Every legal defender is a button; the first in turn order is the one chosen.
        foreach (var bot in bots) app.Button(bot.Name).Should().BeEnabled();
        app.State.Hint.Should().Contain($"attack {bots[0].Name}");
        app.Layout.ShouldBeClean();

        // Two creatures at two bots: by the button and by the number key.
        app.Board.Card("Savannah Lions").Click();
        app.Button(bots[1].Name).Click();
        app.Board.Card("Elite Vanguard").Click();
        app.Keyboard.Press("3");
        app.Board.Card("Silvercoat Lion").Click();
        app.State.PrimaryLabel.Should().StartWith("Attack with 3");

        // Re-aim one; the others stay.
        app.Board.Card("Savannah Lions").Click();
        app.Button(bots[2].Name).Click();
        app.Screen.Capture($"attack-three-{options.Size}");
        app.Layout.ShouldBeClean();

        // Looking at another board re-aims nobody.
        app.Button("Show board").Click();
        app.Screen.Capture($"attack-other-board-{options.Size}");

        // "Attack with all" names the chosen bot.
        app.Button(bots[1].Name).Click();
        app.Button($"Attack {bots[1].Name} with all").Click();
        app.Screen.Capture($"attack-all-{options.Size}");
        app.State.Hint.Should().Contain($"attack {bots[1].Name}");
        app.Board.Card("Savannah Lions").Click();
        app.Button(bots[0].Name).Click();
        app.Primary.Click();
        app.WaitUntilIdle(60);
        var declared = app.State.Commands.Single(c => c.StartsWith("DeclareAttackers", StringComparison.Ordinal));
        var lions = app.State.You.Battlefield.Single(c => c.Name == "Savannah Lions").Id;
        var others = app.State.You.Battlefield.Where(c => c.Name is "Elite Vanguard" or "Silvercoat Lion").Select(c => c.Id);
        declared.Should().Contain($"{lions}>{bots[0].Id}");
        foreach (var id in others) declared.Should().Contain($"{id}>{bots[1].Id}");
    }

    [UiScenarioFact]
    public void TheBoardFollowsEachBotsTurn_APinHolds_AndAnAttackOnYouShowsTheAttacker()
    {
        using var app = Launch(Table);
        ToAttack(app);
        var bots = app.State.Others;
        app.Primary.Click();

        var seen = new List<string>();
        var pinned = false;
        var blocked = false;
        for (var i = 0; i < 200 && seen.Count < 9; i++)
        {
            var s = app.WaitUntilIdle(60);
            if (s.PromptKind == "Blockers")
            {
                // The second bot attacks you: its board is up, over the pin.
                s.Shown.Should().Be(bots[1].Name);
                app.Screen.Capture("block-attacker-shown");
                blocked = true;
            }
            else if (s.PromptKind == "Priority" && !s.YourTurn && s.Stack.Count == 0)
            {
                if (!pinned) s.Shown.Should().Be(s.Active, "the board follows whose turn it is");
                else if (!blocked) s.Shown.Should().Be(bots[0].Name, "a pin holds");
                if (seen.Count == 0 || seen[^1] != s.Active) seen.Add(s.Active!);
                if (s.Active == bots[2].Name && !pinned && seen.Count >= 3)
                {
                    app.Screen.Capture("third-bots-turn");
                    app.Layout.ShouldBeClean();
                }
                // Second round: pin the first bot's board, by the button.
                if (seen.Count == 4 && !pinned)
                {
                    app.Button("Pin board (P)").Click();
                    app.State.Pinned.Should().Be(bots[0].Name);
                    app.Screen.Capture("pinned");
                    pinned = true;
                }
                if (seen.Count == 7 && pinned)
                {
                    app.Keyboard.Press("p");
                    app.State.Pinned.Should().BeNull();
                    app.State.Shown.Should().Be(s.Active, "unpinned, it follows again at once");
                    pinned = false;
                }
            }
            Step(app, s);
        }
        blocked.Should().BeTrue("the second bot attacks you");
        seen.Should().Contain(bots.Select(b => b.Name));
    }

    private static void ToAttack(ClientApp app)
    {
        for (var i = 0; i < 40; i++)
        {
            var s = app.WaitUntilIdle(60);
            if (s.PromptKind == "Attackers") return;
            Step(app, s);
        }
        throw app.Failed("no attack prompt came up");
    }

    // A pick in the hand keeps the same prompt until it is confirmed.
    private static void Step(ClientApp app, GameState s)
    {
        var pickOnly = s.PromptKind != "Mulligan" && !s.PrimaryEnabled;
        Answer(app, s);
        if (!pickOnly) app.WaitForPrompt(timeoutS: 60);
    }

    private static void Answer(ClientApp app, GameState s)
    {
        if (s.PromptKind == "Mulligan") app.Button("Keep hand").Click();
        else if (!s.PrimaryEnabled && s.You.Hand.Count > 0)
            // The cleanup discard (CR 514.1), picked in the hand.
            app.Hand.Card(s.You.Hand[0].Id).Click();
        else if (s.ModalOpen) throw app.Failed($"unexpected {s.PromptKind}: {s.PromptText}");
        else app.Primary.Click();
    }
}
