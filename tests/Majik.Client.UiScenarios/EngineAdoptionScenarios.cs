using Majik.Client.Ui.Scenario;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>#42: the prompts engine 7e1d2709 added, played by real mouse and keyboard input on
/// scripted boards (combat options #3702, hand and graveyard abilities #3716, cleanup discard
/// #3714, ability mana #3701, cast option kinds #3732, abilities as targets #3680).</summary>
public sealed class EngineAdoptionScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static ScenarioOptions On(string board) => new() { Board = board };

    private static bool Is(string command, string kind) => command.StartsWith(kind + " ", StringComparison.Ordinal);

    [UiScenarioFact]
    public void TurnUp_ClickThroughMenu_KeepBoardNode_AndShowOnlyTheRemainingCardAtGameEnd()
    {
        using var app = Launch(new ScenarioOptions { Board = "turn-face-up", Headless = true });
        var backs = app.Nodes().Where(n => n.Zone == "battlefield" && string.IsNullOrEmpty(n.Name)).ToList();
        backs.Single(n => n.Owner == "you").Glow.Should().Be("Playable");
        backs.Single(n => n.Owner == "opponent").Glow.Should().Be("None");
        backs.Select(n => n.Id).Should().OnlyHaveUniqueItems();
        app.Texts.Should().NotContain(t => t.Contains("Grizzly Bears", StringComparison.Ordinal));
        app.Call("drive-turn-up");
        app.WaitForScreen("GameOver").Commands.Should().ContainSingle().Which.Should().Contain("a/1/f0");
        app.Texts.Where(t => t.StartsWith("Face-down cards turned up", StringComparison.Ordinal))
            .Should().Equal("Face-down cards turned up at the end: Bot's Grizzly Bears.");
    }

    [UiScenarioFact]
    public void Attack_APlaneswalker_ByClickingIt_AndThePlayerByThePlate()
    {
        // CR 508.1b: each attacker chooses the player or a planeswalker they control.
        using var app = Launch(On(Boards.AttackPlaneswalker));
        app.Prompt.Should().BeAttackers();
        var spear = app.Board.Card("Monastery Swiftspear").Node.Id;
        var slick = app.Board.Card("Slickshot Show-Off").Node.Id;
        var chandra = app.OpponentBoard.Card("Chandra, Torch of Defiance").Node.Id;
        var bot = app.State.Opponent.Id;

        // In at the player (the first defender); clicked again, the attacker is moved alone.
        app.Board.Card("Monastery Swiftspear").Click();
        app.Board.Card("Monastery Swiftspear").Click();
        app.OpponentBoard.Card("Chandra, Torch of Defiance").Should().Glow(Glow.Target);
        app.Screen.ShouldMatchGolden("attack-planeswalker-armed");
        app.Layout.ShouldBeClean();
        app.OpponentBoard.Card("Chandra, Torch of Defiance").Click();
        app.Board.Card("Monastery Swiftspear").Should().Glow(Glow.Attacking);

        // The second attacker, by keyboard, at the player (still the chosen defender).
        app.Board.Card("Slickshot Show-Off").Focus();
        app.Keyboard.Enter();
        app.Prompt.Should().WithPrimary("Attack with 2");
        app.Keyboard.Space();
        app.State.Commands.Should().ContainSingle(c => Is(c, "DeclareAttackers")
            && c.Contains($"{spear}>{chandra}", StringComparison.Ordinal) && c.Contains($"{slick}>{bot}", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Attack_MustAttack_AndCantAttackAlone_KeepTheButtonOff_UntilLegal()
    {
        // CR 508.1c-d: Juggernaut attacks each combat if able; Mogg Flunkies can't attack alone.
        using var app = Launch(On(Boards.AttackRequirements));
        app.Prompt.Should().BeAttackers();
        app.Primary.Should().BeDisabled();
        app.Board.Card("Mogg Flunkies").Click();
        app.Primary.Should().BeDisabled();
        app.Screen.ShouldMatchGolden("attack-requirements-alone");
        app.Layout.ShouldBeClean();
        app.Board.Card("Juggernaut").Click();
        app.Prompt.Should().WithPrimary("Attack with 2");
        app.Primary.Should().BeEnabled();
        app.Keyboard.Escape();
        app.Primary.Should().BeDisabled(); // Juggernaut must attack
        app.Board.Card("Juggernaut").Focus();
        app.Keyboard.Enter();
        app.Prompt.Should().WithPrimary("Attack with 1");
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "DeclareAttackers"));
    }

    [UiScenarioFact]
    public void Block_OnlyLegalPairs_AndMenaceNeedsTwo()
    {
        // CR 509.1b: Serra Angel flies (no blocker offered); Insolent Neonate has menace (CR 702.110b).
        using var app = Launch(On(Boards.BlockMenace));
        app.Prompt.Should().BeBlockers().WithPrimary("No blocks");
        app.Board.Card("Grizzly Bears").Click();
        app.OpponentBoard.Card("Insolent Neonate").Should().Glow(Glow.Target);
        app.OpponentBoard.Card("Serra Angel").Should().Glow(Glow.Attacking);
        app.OpponentBoard.Card("Serra Angel").Click();
        app.Board.Card("Grizzly Bears").Should().Glow(Glow.Blocking); // the flier is not a legal pair: the Bears stay armed
        app.State.Commands.Should().BeEmpty();
        app.OpponentBoard.Card("Insolent Neonate").Click();
        app.Primary.Should().BeDisabled();
        app.Screen.ShouldMatchGolden("block-menace-one");
        app.Layout.ShouldBeClean();
        app.Board.Card("Monastery Swiftspear").Focus();
        app.Keyboard.Enter();
        app.OpponentBoard.Card("Insolent Neonate").Click();
        app.Prompt.Should().WithPrimary("Block with 2");
        app.Keyboard.Space();
        app.State.Commands.Should().ContainSingle(c => Is(c, "DeclareBlockers") && c.Split('>').Length == 3);
    }

    [UiScenarioFact]
    public void Block_AllAbleMustBlock_TheBreaker()
    {
        // CR 509.1c: "All creatures able to block Breaker of Armies do so."
        using var app = Launch(On(Boards.BlockMustBeBlocked));
        app.Prompt.Should().BeBlockers();
        app.Primary.Should().BeDisabled();
        app.Board.Card("Grizzly Bears").Click();
        app.OpponentBoard.Card("Breaker of Armies").Click();
        app.Primary.Should().BeDisabled();
        app.Board.Card("Monastery Swiftspear").Click();
        app.OpponentBoard.Card("Breaker of Armies").Click();
        app.Prompt.Should().WithPrimary("Block with 2");
        app.Screen.ShouldMatchGolden("block-must-be-blocked");
        app.Layout.ShouldBeClean();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "DeclareBlockers"));
    }

    [UiScenarioFact]
    public void Block_AtTheAttackersMaximum_AnotherBlockerNeedsTheFirstRemoved()
    {
        using var app = Launch(On(Boards.BlockMaximum));
        var troll = app.OpponentBoard.Card("Challenger Troll");
        var bears = app.Board.Card("Grizzly Bears");
        var swiftspear = app.Board.Card("Monastery Swiftspear");
        var trollId = troll.Node.Id;
        var bearsId = bears.Node.Id;
        var swiftspearId = swiftspear.Node.Id;
        app.Prompt.Should().BeBlockers();
        bears.Click();
        troll.Should().Glow(Glow.Target);
        troll.Click();
        swiftspear.Click();
        troll.Should().Glow(Glow.Attacking);
        app.State.Hint.Should().Be("No attacker can take another block from Monastery Swiftspear.");
        app.Layout.ShouldBeClean();
        troll.Click();
        app.Prompt.Should().WithPrimary("Block with 1");

        bears.Click();
        swiftspear.Click();
        troll.Should().Glow(Glow.Target);
        troll.Click();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "DeclareBlockers")
            && c.Contains($"{swiftspearId}>{trollId}", StringComparison.Ordinal)
            && !c.Contains($"{bearsId}>", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void HandAbility_CastOrCycle_AndAnAbilityOnlyCardActsAtOnce()
    {
        // Engine #3716: cycling (CR 702.29) from the hand shares the "How do you cast it?" sheet.
        using var app = Launch(On(Boards.HandAbility));
        app.Prompt.Should().BePriority();
        app.Hand.Card("Censor").Click();
        app.State.Commands.Should().BeEmpty("cast or cycle: the player is asked first");
        app.Modal.Row("cast:normal").Should().BeEnabled();
        app.Screen.ShouldMatchGolden("hand-ability-sheet");
        app.Layout.ShouldBeClean();
        app.Keyboard.Escape();
        app.Modal.Row("cast:normal").Should().NotExist();
        app.State.Commands.Should().BeEmpty();

        app.Hand.Card("Street Wraith").Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "ActivateAbility"), "only cycling is offered: one click cycles");
    }

    [UiScenarioFact]
    public void HandAbility_CycleByKeyboard()
    {
        using var app = Launch(On(Boards.HandAbility));
        app.Hand.Card("Censor").Focus();
        app.Keyboard.Enter();
        var cycle = app.Nodes().Single(n => n.Tag?.StartsWith("ability:", StringComparison.Ordinal) == true && n.Kind == ScreenNodeKind.Row);
        app.Modal.Row(cycle.Tag!).Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "ActivateAbility"));
    }

    [UiScenarioFact]
    public void ATapForNoMana_IsNeverOneClick_TheMenuSaysSoFirst()
    {
        // #344, CR 106.5: Command Tower with no commander colours.
        using var app = Launch(On(Boards.NoManaAbility));
        app.Prompt.Should().BePriority();
        var row = $"ability:{Guid.Empty}|0";
        app.Board.Card("Command Tower").Click();
        app.State.Commands.Should().BeEmpty("one click never taps a permanent for nothing");
        app.Modal.Row(row).Should().BeEnabled();
        app.Layout.ShouldBeClean();
        app.Keyboard.Escape();
        app.Modal.Row(row).Should().NotExist();
        app.State.Commands.Should().BeEmpty();

        app.Board.Card("Command Tower").Click();
        app.Modal.Row(row).Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "ActivateManaAbility") && c.Contains("Color = 0", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void GraveyardAbility_FromThePile_ByMouseAndKeyboard()
    {
        // Engine #3716: Seasoned Pyromancer's ability works from the graveyard (CR 113.6).
        using var app = Launch(On(Boards.GraveyardAbility));
        app.Pile("Grave").Click();
        app.Fan.Card("Seasoned Pyromancer").Should().Glow(Glow.Playable);
        app.Fan.Card("Consider").Should().Glow(Glow.None);
        app.Layout.ShouldBeClean();
        app.Fan.Card("Seasoned Pyromancer").Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "ActivateAbility"));
    }

    [UiScenarioFact]
    public void GraveyardAbility_ByKeyboard()
    {
        using var app = Launch(On(Boards.GraveyardAbility));
        app.Pile("Grave").Focus();
        app.Keyboard.Enter();
        app.Keyboard.Press("Right").Enter();
        app.State.Commands.Should().ContainSingle(c => Is(c, "ActivateAbility"));
        app.State.ModalOpen.Should().BeFalse("the fan closes when its card is used");
    }

    [UiScenarioFact]
    public void SplitCard_OffersItsHalvesAndFuse_WithTheEnginesLabels()
    {
        // Engine #3732 (not merged yet): unknown option kinds read the engine's label and cast by id.
        using var app = Launch(On(Boards.CastOptionsSplit));
        app.Hand.Card("Wear // Tear").Click();
        app.Modal.Row("cast:split-left").Should().BeEnabled();
        app.Modal.Row("cast:split-right").Should().BeEnabled();
        app.Screen.ShouldMatchGolden("cast-options-split");
        app.Layout.ShouldBeClean();
        app.Modal.Row("cast:fuse").Click();
        app.State.Commands.Should().ContainSingle(c => Is(c, "CastSpell") && c.Contains("fuse", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Target_AnAbilityOnTheStack()
    {
        // Engine #3680: a triggered ability is a legal target (StackCandidateDto.Kind).
        using var app = Launch(On(Boards.TargetAbilityOnStack));
        app.Prompt.Should().BeTargets();
        var trigger = app.Stack.Card("Goblin Guide trigger");
        trigger.Should().Glow(Glow.Target);
        var id = trigger.Node.Id;
        trigger.Click();
        app.Screen.ShouldMatchGolden("target-ability-on-stack");
        app.Layout.ShouldBeClean();
        if (!app.State.Commands.Any()) app.Keyboard.Space();
        app.State.Commands.Should().ContainSingle(c => Is(c, "ChooseTargets") && c.Contains($"{id}", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void TheTableTakesBackItsWidth_AfterALongButtonLabel()
    {
        // "Target Goblin Guide trigger" widens the right column. The next prompt gives the width
        // back, and the hidden hand has to move with the table, not stay over that player's lands.
        using (var wide = Launch(On(Boards.TargetAbilityOnStack)))
        {
            wide.Stack.Card("Goblin Guide trigger").Click();
            wide.Prompt.Should().WithPrimary("Target Goblin Guide trigger");
        }
        using var app = Launch(On(Boards.BlockMaximum));
        app.Prompt.Should().BeBlockers();
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void PayMana_ForAnAbility_LightsItsSource()
    {
        // Engine #3701: an activated ability's mana prompt has no stack entry; its source glows ember.
        using var app = Launch(On(Boards.PayManaAbility) with { AutoPayMana = false });
        app.Prompt.Should().BePayMana().WithHeadline("Grim Lavamancer");
        app.Board.Card("Grim Lavamancer").Should().Glow(Glow.Attacking);
        app.Screen.ShouldMatchGolden("pay-mana-ability");
        app.Layout.ShouldBeClean();
        app.Keyboard.Space();
        app.State.Commands.Should().ContainSingle(c => Is(c, "ChooseMana"));
    }

    [UiScenarioFact]
    public void CleanupDiscard_PickedInTheHand()
    {
        // CR 514.1 (engine #3714): nine cards, discard two, chosen in the hand on the board.
        using var app = Launch(On(Boards.CleanupDiscard));
        app.Prompt.Should().BeKind("Choice").WithHeadline("Discard 2");
        app.Modal.Row("cast:normal").Should().NotExist();
        app.Primary.Should().BeDisabled();
        var bolt = app.Hand.Card("Lightning Bolt").Node.Id;
        app.Hand.Card("Lightning Bolt").Click();
        app.Hand.Card("Lightning Bolt").Should().Glow(Glow.Chosen);
        app.Hand.Card("Preordain").Focus();
        app.Keyboard.Enter();
        app.Prompt.Should().WithPrimary("Discard 2");
        app.Screen.ShouldMatchGolden("cleanup-discard-two");
        app.Layout.ShouldBeClean();
        app.Keyboard.Space();
        app.State.Commands.Should().ContainSingle(c => Is(c, "Choice") && c.Contains($"{bolt}", StringComparison.Ordinal));
    }
}
