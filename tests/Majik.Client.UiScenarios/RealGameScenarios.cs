using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>
/// Flow tests on real seeded games (Prowess vs Burn; the bot's combat search gets a budget it
/// never exhausts, so a seed replays the same). They assert what happened and that the screen is
/// clean, not pixels: a real game's look drifts with engine data.
/// </summary>
public sealed class RealGameScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static readonly ScenarioOptions Game = new() { Deck = "Prowess", OpponentDeck = "Burn", Seed = 1 };

    [UiScenarioFact]
    public void OpeningHand_KeepOrMulligan()
    {
        using var app = Launch(Game);
        app.Prompt.Should().BeKind("Mulligan").WithHeadline("Keep this hand");
        app.Modal.Button("Keep hand").Should().BeEnabled();
        app.Modal.Button("Mulligan").Should().BeEnabled();
        app.Layout.ShouldBeClean();

        app.Mulligan.TakeMulligan();
        // CR 103.5: after a mulligan, a new hand of seven and another keep-or-mulligan decision.
        app.Prompt.Should().BeKind("Mulligan");
        app.State.You.HandCount.Should().Be(7);
        app.Mulligan.Keep();
        app.State.Commands.Should().Contain(c => c.StartsWith("Mulligan", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void PlayALand()
    {
        using var app = Launch(Game);
        app.Mulligan.Keep();
        var land = PlayUntilPlayable(app, c => c.IsLand && c.Name is "Mountain" or "Steam Vents" or "Fiery Islet" or "Thundering Falls");
        app.Hand.Card(land.Id).Should().Glow(Glow.Playable);

        app.Hand.Card(land.Id).Click();
        if (app.WaitForPrompt().PromptKind == "YesNo")
        {
            app.Button("Pay 2 life").Click(); // a shock land: pay 2 life, enter untapped
            app.WaitForPrompt();
        }

        app.State.You.Battlefield.Should().Contain(c => c.Id == land.Id);
        app.Board.Card(land.Id).Should().Exist();
        app.Hand.Card(land.Id).Should().NotExist();
        app.Log.Should().ContainLine(land.Name); // "You play X", or "X enters the battlefield" for a shock land
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void CastACreature_PayingAutomatically()
    {
        using var app = Launch(Game);
        app.Mulligan.Keep();
        var creature = PlayUntilPlayable(app, c => c.IsCreature);

        app.Hand.Card(creature.Id).Click();
        app.WaitUntilStackEmpty();

        app.State.You.Battlefield.Should().Contain(c => c.Id == creature.Id);
        app.Log.Should().ContainLine($"You cast {creature.Name}");
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void CastACreature_PayingByHand()
    {
        using var app = Launch(Game with { AutoPayMana = false });
        app.Mulligan.Keep();
        var creature = PlayUntilPlayable(app, c => c.IsCreature);

        app.Hand.Card(creature.Id).Click();
        app.WaitForPrompt("PayMana");
        app.Prompt.Should().BePayMana().WithHeadline($"for {creature.Name}");
        var lands = app.State.You.Battlefield.Where(c => c.IsLand && !c.Tapped).ToList();
        var pips = creature.ManaCost.Count(ch => ch == '{');
        foreach (var land in lands.Take(pips))
        {
            app.Board.Card(land.Id).Click();
            app.Board.Card(land.Id).Should().Glow(Glow.Chosen);
        }
        app.Button($"Pay with {Math.Min(pips, lands.Count)} chosen").Click();
        app.WaitUntilStackEmpty();

        app.State.You.Battlefield.Should().Contain(c => c.Id == creature.Id);
        app.State.Commands.Should().Contain(c => c.StartsWith("ChooseMana Mana[", StringComparison.Ordinal) && !c.Contains("Mana[]", StringComparison.Ordinal));
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void TargetedInstant_AtACreatureAndAtAPlayer()
    {
        using var app = Launch(Game);
        app.Mulligan.Keep();
        var bolt = PlayUntilPlayable(app, c => c.Name is "Lightning Bolt" or "Lava Dart", maxPrompts: 160);
        var life = app.State.Opponent.Life;

        // At the player: the opponent's plate is a target.
        app.Hand.Card(bolt.Id).Click();
        app.WaitForPrompt("Targets");
        app.Prompt.Should().BeTargets();
        app.Plate("opponent").Click();
        app.Primary.Click(); // confirm: "Target Bot"
        app.WaitUntilStackEmpty();
        app.State.Opponent.Life.Should().Be(life - Damage(bolt));
        app.Log.Should().ContainLine(bolt.Name);

        // At a creature, when the bot has one and we have another Bolt.
        var s = app.State;
        if (s.Opponent.Battlefield.FirstOrDefault(c => c.IsCreature) is { } creature && s.You.Hand.FirstOrDefault(c => c.Name == "Lightning Bolt" && c.IsPlayable) is { } second)
        {
            app.Hand.Card(second.Id).Click();
            app.WaitForPrompt("Targets");
            app.OpponentBoard.Card(creature.Id).Should().Glow(Glow.Target);
            app.OpponentBoard.Card(creature.Id).Click();
            app.Primary.Click();
            app.WaitUntilStackEmpty();
            app.State.Opponent.Graveyard.Should().Contain(creature.Name);
        }
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void Cancel_AtTheTargetPrompt_AndAtPayment()
    {
        using var app = Launch(Game with { AutoPayMana = false });
        app.Mulligan.Keep();
        var bolt = PlayUntilPlayable(app, c => c.Name is "Lightning Bolt" or "Lava Dart", maxPrompts: 160);

        // The engine asks for targets and payment in its own order (Lava Dart: payment first).
        var cancels = 0;
        app.Hand.Card(bolt.Id).Click();
        if (app.WaitForPrompt().PromptKind == "Targets")
        {
            // Nothing chosen yet: Esc takes the cast back (CR 601.2: the cast is not finished).
            app.Keyboard.Escape();
            app.WaitForPrompt("Priority");
            app.Hand.Card(bolt.Id).Should().Exist();
            app.State.Stack.Should().BeEmpty();
            cancels++;
            app.Hand.Card(bolt.Id).Click();
            app.WaitForPrompt("Targets");
            app.Plate("opponent").Click();
            app.Primary.Click();
            app.WaitForPrompt("PayMana");
        }
        app.Prompt.Should().BeKind("PayMana");
        app.Cancel.Click();
        app.WaitForPrompt("Priority");
        app.Hand.Card(bolt.Id).Should().Exist();
        cancels++;
        app.State.Commands.Count(c => c.StartsWith("CancelCast", StringComparison.Ordinal)).Should().BeGreaterThanOrEqualTo(cancels);
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void Attackers_One_All_None()
    {
        // A placed position: a seeded game does not promise two creatures before the bot wins.
        using var app = Launch(new ScenarioOptions { Position = "attackers", Seed = 1 });
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Attackers");
        app.Prompt.Should().BeAttackers();
        var attackers = app.State.You.Battlefield.Where(c => c.IsCreature && c.IsPlayable).ToList();
        attackers.Should().HaveCount(2);
        app.Board.Card(attackers[0].Id).Should().Glow(Glow.Playable);

        // One: click it (ember), then click it again to take it back (none), then all.
        app.Board.Card(attackers[0].Id).Click();
        app.Board.Card(attackers[0].Id).Should().Glow(Glow.Attacking);
        app.Board.Card(attackers[0].Id).Click();
        app.Board.Card(attackers[0].Id).Should().Glow(Glow.Playable);
        foreach (var a in attackers) app.Board.Card(a.Id).Click();
        foreach (var a in attackers) app.Board.Card(a.Id).Should().Glow(Glow.Attacking);
        app.Layout.ShouldBeClean();
        app.Primary.Click();
        app.WaitForPrompt(timeoutS: 60);
        app.State.Commands.Last(c => c.StartsWith("DeclareAttackers", StringComparison.Ordinal))
            .Should().Contain(attackers[0].Id.ToString());
    }

    [UiScenarioFact]
    public void RespondToTheBotsSpell()
    {
        using var app = Launch(Game);
        app.Mulligan.Keep();
        // Pass until the bot puts a spell on the stack and we get priority over it.
        GameState s = app.State;
        for (var i = 0; i < 120; i++)
        {
            s = app.AcknowledgeReveals();
            if (s.PromptKind == "Priority" && s.Stack.Count > 0) break;
            if (s.Ended != null) break;
            if (s.PromptKind == "Choice") DiscardInHand(app, s);
            else app.Primary.Click();
            app.WaitForPrompt(timeoutS: 60);
        }
        s.Stack.Should().NotBeEmpty("the bot casts a spell within the first turns");
        app.Prompt.Should().BePriority().WithPrimary("Pass");
        app.Stack.Top.Should().Exist();
        app.Layout.ShouldBeClean();
        var before = s.Stack.Count;
        if (s.You.Hand.FirstOrDefault(c => c.IsPlayable && !c.IsLand) is { } response)
        {
            app.Hand.Card(response.Id).Click();
            app.WaitUntilIdle(30);
            app.State.Stack.Count.Should().BeGreaterThanOrEqualTo(before, "our response goes on top of the bot's spell (or asks for its choices first)");
        }
        else
        {
            app.Primary.Click();
            app.WaitForPrompt(timeoutS: 60);
        }
    }

    /// <summary>#188: format, players and who goes first chosen by clicks, then the first turn of a
    /// four-player Commander game against three bots.</summary>
    [UiScenarioFact]
    public void FourSeatCommander_AgainstThreeBots_ReachesTheFirstTurn()
    {
        using var app = Launch(new ScenarioOptions { DeckSelect = true });
        app.Button("Format: Modern").Click();
        app.Button("Commander").Click();
        app.Button("4").Click();
        app.Button("Me").Click();
        app.Layout.ShouldBeClean();

        app.Button("Start game").Click();
        app.WaitForScreen("Match", 90);
        app.Mulligan.Keep(); // waits for the next prompt: your own first turn, since you go first

        var s = app.WaitUntilIdle(60);
        s.Players.Should().Be(4);
        s.Turn.Should().Be(1);
        s.YourTurn.Should().BeTrue();
        s.You.Life.Should().Be(40); // CR 903.7
        s.Opponent.Life.Should().Be(40);
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void Concede_ShowsGameOver()
    {
        using var app = Launch(Game);
        app.Mulligan.Keep();
        app.WaitUntilIdle(120); // the bot may take its first turn before we hold priority
        app.Button("Concede").Click();
        // It asks once more ("Really concede?") before it acts.
        app.Button("Really concede?").Should().Exist();
        app.Button("Really concede?").Click();
        app.WaitForScreen("GameOver");
        app.State.Screen.Should().Be("GameOver");
        app.Layout.ShouldBeClean();
    }
}
