using Majik.Client.Ui.Scenario;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>
/// Scripted boards (the gallery's hand-made states and prompts): deterministic, so these carry
/// the exact assertions and the pixel goldens. The scripted engine accepts every answer (or
/// refuses the next one after <c>refuse-next</c>); the assertions read what the screen sent.
/// </summary>
public sealed class BoardScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static ScenarioOptions On(string board) => new() { Board = board };

    private static ScreenNode Only(IEnumerable<ScreenNode> nodes, Func<ScreenNode, bool> where) => nodes.Single(where);

    [UiScenarioFact]
    public void LibrarySearch_TwoPicksInARow_KeepOneFan_AndTheTakenCardLeaves()
    {
        using var app = Launch(On(Boards.LibrarySearch));
        var first = app.Call("fan");
        ((int)first["cards"]!).Should().Be(44);
        app.Layout.ShouldBeClean();

        // Esc does not decline a search; the first arrow step lands on the first choosable card.
        app.Keyboard.Escape();
        app.State.Commands.Should().BeEmpty();
        app.Call("search-again");
        app.Keyboard.Press("Right").Enter();
        app.State.Commands.Should().BeEmpty("a pick is confirmed, not sent at once");
        app.Keyboard.Space();
        app.WaitUntilIdle();

        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseLibraryPick", StringComparison.Ordinal));
        var second = app.Call("fan");
        ((string?)second["node"]).Should().Be((string?)first["node"], "the same fan stays up for the next pick");
        ((int)second["cards"]!).Should().Be(43);
        app.Button("Find nothing").Click();
        app.State.Commands.Should().HaveCount(2);
    }

    // The preview's name label is clipped, so it needs its full height for a second line: the audit
    // reports a name bar that draws fewer lines than it has.
    [UiScenarioFact]
    public void APreviewedName_OnTwoLines_IsShownWhole()
    {
        using var app = Launch(On("55e-creature-planeswalker-your-turn"));
        app.Board.Card("Kaito, Bane of Nightmares").Hover();
        app.State.Preview.Should().Be("Kaito, Bane of Nightmares");
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void Targets_ACreature_ThenThePlayer()
    {
        using var app = Launch(On(Boards.TargetWithStack));
        app.Prompt.Should().BeTargets().WithPrimary("Click a target");
        app.OpponentBoard.Card("Goblin Guide").Should().Glow(Glow.Target);
        app.Screen.ShouldMatchGolden("targets-fresh");

        app.OpponentBoard.Card("Goblin Guide").Click();
        // One target chosen: the big button names it; it still needs a confirm.
        app.OpponentBoard.Card("Goblin Guide").Should().Glow(Glow.Chosen);
        app.Prompt.Should().WithPrimary("Target Goblin Guide");
        app.State.Commands.Should().BeEmpty();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseTargets", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Refusal_IsShown_AndARetryIsAccepted()
    {
        using var app = Launch(On(Boards.TargetWithStack));
        app.Call("refuse-next", new System.Text.Json.Nodes.JsonObject { ["reason"] = "That target is not in the offered candidate pool (CR 601.2c)." });
        app.OpponentBoard.Card("Goblin Guide").Click();
        app.Primary.Click();
        app.WaitUntilIdle();
        app.Prompt.Should().BeTargets().ShowRejection("not in the offered candidate pool");
        app.Layout.ShouldBeClean();
        app.Screen.ShouldMatchGolden("targets-refused");

        // The scripted engine refuses only once: the same answer again is accepted.
        app.Primary.Click();
        app.State.Commands.Count(c => c.StartsWith("ChooseTargets", StringComparison.Ordinal)).Should().Be(2);
        app.State.Rejection.Should().BeNull();
    }

    [UiScenarioFact]
    public void Targets_EscClearsAPick_ThenTakesTheCastBack()
    {
        // CR 601.2: while a spell is being cast the engine offers to cancel it at each step.
        using var app = Launch(On(Boards.TargetCancel));
        app.Prompt.Should().BeTargets();
        app.Button("Cancel").Should().BeEnabled();
        app.OpponentBoard.Card("Goblin Guide").Click();
        app.Keyboard.Escape();
        // The first Esc only clears the pick (the pointer still rests on the card, so read the button).
        app.Prompt.Should().WithPrimary("Click a target");
        app.State.Commands.Should().BeEmpty();
        app.Layout.ShouldBeClean();
        app.Keyboard.Escape();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CancelCast", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void CastTakenBack_ShowsWhy_OnTheSamePriorityPrompt()
    {
        // CR 734.1: a reversed cast comes back as the same priority prompt with a notice.
        using var app = Launch(On(Boards.CastTakenBack));
        app.Prompt.Should().BeKind("Priority").ShowRejection("Taken back: Cannot cast Lightning Bolt");
        app.Hand.Card("Lightning Bolt").Should().Glow(Glow.Playable);
        app.Layout.ShouldBeClean();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("PassPriority", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void CastOptions_ForceOfNegation_AsksWhichWay_AndCastsByPitching()
    {
        // CR 601.2b / 118.9: two ways to cast it; the client asks, with the engine's labels.
        using var app = Launch(On(Boards.CastOptionsPitch));
        app.Prompt.Should().BeKind("Priority");
        app.Hand.Card("Force of Negation").Should().Glow(Glow.Playable);
        var opt = app.Hand.Card("Opt").Node.Id;
        app.Hand.Card("Force of Negation").Click();
        app.State.Commands.Should().BeEmpty("two ways to cast: the player is asked first");
        app.Modal.Row("cast:normal").Should().BeEnabled();
        app.Screen.ShouldMatchGolden("cast-options-menu");
        app.Layout.ShouldBeClean();
        // Esc closes the question; nothing is cast.
        app.Keyboard.Escape();
        app.Modal.Row("cast:normal").Should().NotExist();
        app.State.Commands.Should().BeEmpty();
        app.Hand.Card("Force of Negation").Click();
        app.Modal.Row($"cast:pitch:{opt}").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CastSpell", StringComparison.Ordinal) && c.Contains($"pitch:{opt}", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void CastOptions_OneWay_CastsAtOnce()
    {
        using var app = Launch(On(Boards.CastOptionsPitch));
        app.Hand.Card("Opt").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CastSpell", StringComparison.Ordinal) && c.Contains("normal", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Flashback_FromTheGraveyardPile_ByMouseAndKeyboard()
    {
        // CR 702.34: the graveyard pile glows with a count; opened in the fan the castable card is lit.
        using var app = Launch(On(Boards.FlashbackFromGraveyard));
        app.Prompt.Should().BeKind("Priority");
        app.Screen.ShouldMatchGolden("flashback-pile");
        app.Layout.ShouldBeClean();
        app.Pile("Grave").Click();
        app.Fan.Card("Lava Dart").Should().Glow(Glow.Playable);
        app.Fan.Card("Consider").Should().Glow(Glow.None).NotBeDimmed();
        app.Layout.ShouldBeClean();
        app.Fan.Card("Lava Dart").Click();
        app.WaitUntilIdle();
        app.State.Commands.Should().BeEmpty("flashback costs a Mountain");
        app.Modal.Row("cast:flashback").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CastSpell", StringComparison.Ordinal) && c.Contains("flashback", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Flashback_ThePileIsInTheTabRing()
    {
        using var app = Launch(On(Boards.FlashbackFromGraveyard));
        app.Pile("Grave").Focus();
        app.Keyboard.Enter();
        // The first arrow step lands on the first card that can be cast.
        app.Keyboard.Press("Right").Enter();
        app.WaitUntilIdle();
        app.State.Commands.Should().BeEmpty("flashback costs a Mountain");
        app.Modal.Row("cast:flashback").Should().BeEnabled();
        app.Keyboard.Enter();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CastSpell", StringComparison.Ordinal) && c.Contains("flashback", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void APile_OpensToLookThrough_AndClosesByEscOrAClickAway()
    {
        using var app = Launch(On(Boards.BrowseTheirGraveyard));
        app.Pile("Grave", "opponent").Click();
        ((string?)app.FanState["mode"]).Should().Be("Browse");
        app.Fan.Card("Lightning Bolt").Should().Glow(Glow.None).NotBeDimmed();
        app.Layout.ShouldBeClean();
        app.Fan.Card("Lightning Bolt").Click();
        app.State.Commands.Should().BeEmpty("nothing is chosen while looking");

        app.Keyboard.Escape();
        app.Fan.Card("Lightning Bolt").Should().NotExist();
        app.Pile("Grave", "opponent").Click();
        app.ClickAwayFromTheFan();
        app.Fan.Card("Lightning Bolt").Should().NotExist();
        app.State.Commands.Should().BeEmpty();
    }

    [UiScenarioFact]
    public void ATargetInAGraveyard_OpensTheFanByItself_AndIsClickedThenConfirmed()
    {
        // CR 601.2c / 602.2b: the legal targets are the prompt's; here one card in their graveyard.
        using var app = Launch(On(Boards.TargetTheirGraveyard));
        app.Prompt.Should().BeTargets();
        ((string?)app.FanState["mode"]).Should().Be("Pick");
        app.Fan.Card("Lightning Bolt").Should().Glow(Glow.Target);
        app.Fan.Card("Rift Bolt").Should().BeDimmed();
        app.Layout.ShouldBeClean();

        app.Fan.Card("Lightning Bolt").Click();
        app.Fan.Card("Lightning Bolt").Should().Glow(Glow.Playable);
        app.State.Commands.Should().BeEmpty("a target is confirmed, not sent at once");
        app.Button("Target Lightning Bolt").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseTargets", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void UpToTwoTargets_FromBothGraveyards_ToggleAndConfirm()
    {
        using var app = Launch(On(Boards.TargetTwoGraveyards));
        app.FanState["labels"]!.AsArray().Select(l => (string)l!).Should().Equal("Your graveyard", "Bot's graveyard");

        app.Fan.Card("Consider").Click();
        app.Fan.Card("Lightning Bolt").Click();
        app.Fan.Card("Consider").Should().Glow(Glow.Playable);
        app.Fan.Card("Lightning Bolt").Should().Glow(Glow.Playable);
        app.Button("Confirm 2 targets").Should().BeEnabled();
        app.Layout.ShouldBeClean();
        // A second click takes a card out again. Every card here can be chosen, so none glows for it.
        app.Fan.Card("Consider").Click();
        app.Fan.Card("Consider").Should().Glow(Glow.None).NotBeDimmed();
        app.Button("Target Lightning Bolt").Should().BeEnabled();
        app.Fan.Card("Consider").Click();
        app.State.Commands.Should().BeEmpty();
        app.Button("Confirm 2 targets").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseTargets", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ChooseUpToTwoCards_FromYourGraveyard_ByKeyboard()
    {
        using var app = Launch(On(Boards.ChooseTwoFromGraveyard));
        app.Keyboard.Press("Right").Enter();                     // Lava Dart
        app.Keyboard.Press("Right").Press("Right").Enter();      // past the Mountain: Expressive Iteration
        app.Fan.Card("Lava Dart").Should().Glow(Glow.Playable);
        app.Fan.Card("Expressive Iteration").Should().Glow(Glow.Playable);
        app.Button("Choose 2 cards").Should().BeEnabled();
        app.Layout.ShouldBeClean();
        app.Keyboard.Space();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("Choice", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ATargetOnTheTableOrInAGraveyard_KeepsTheBoardLive_BesideTheFan()
    {
        using var app = Launch(On(Boards.TargetBoardOrGraveyard));
        ((string?)app.FanState["mode"]).Should().Be("Beside");
        app.OpponentBoard.Card("Goblin Guide").Should().Glow(Glow.Target);
        app.Fan.Card("Lightning Bolt").Should().Glow(Glow.Target);
        app.Layout.ShouldBeClean();

        app.OpponentBoard.Card("Goblin Guide").Click();
        app.Prompt.Should().WithPrimary("Target Goblin Guide");
        app.Fan.Card("Lightning Bolt").Click();
        app.Prompt.Should().WithPrimary("Target Lightning Bolt");
        // The lit pile puts the fan away, and brings it back.
        app.Pile("Grave", "opponent").Click();
        app.Fan.Card("Lightning Bolt").Should().NotExist();
        app.Pile("Grave", "opponent").Click();
        app.Fan.Card("Lightning Bolt").Should().Glow(Glow.Playable);
        app.State.Commands.Should().BeEmpty();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseTargets", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ALandUnderTheFan_IsClickedOnceTheLitPilePutsTheCardsAway()
    {
        using var app = Launch(On(Boards.TargetLandOrGraveyard));
        ((string?)app.FanState["mode"]).Should().Be("Beside");
        app.State.Hint.Should().Contain("The lit pile puts the cards away");
        app.Pile("Grave", "opponent").Click();
        app.Fan.Card("Lightning Bolt").Should().NotExist();
        app.Board.Card("Spirebluff Canal").Click();
        app.Prompt.Should().WithPrimary("Target Spirebluff Canal");
        app.State.Commands.Should().BeEmpty();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseTargets", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ACardCastFromExile_IsClickedInItsPile()
    {
        using var app = Launch(On(Boards.CastFromExile));
        app.State.Hint.Should().Contain("lit Exile pile");
        app.Pile("Exile").Click();
        app.Fan.Card("Reckless Impulse").Should().Glow(Glow.Playable);
        app.Layout.ShouldBeClean();
        app.Fan.Card("Reckless Impulse").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CastSpell", StringComparison.Ordinal) && c.Contains("exile", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Flashback_CancelledAtTheTarget()
    {
        // Esc at the target takes the flashback cast back (CR 601.2; the engine returns the card).
        using var app = Launch(On(Boards.FlashbackCancel));
        app.Prompt.Should().BeTargets();
        app.Stack.Card("Lava Dart").Should().Exist();
        app.Screen.ShouldMatchGolden("flashback-targets");
        app.Keyboard.Escape();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CancelCast", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ATwoFacedCard_AsksFrontSpellOrBackLand_AndPlaysTheBackByItsOption()
    {
        // CR 712.8b / engine #3643: the back face is a cast option (BackFace, "back-face").
        using var app = Launch(On(Boards.CastOptionsBackFace));
        app.Hand.Card("Sink into Stupor").Click();
        app.State.Commands.Should().BeEmpty("two ways: the player is asked first");
        app.Modal.Row("cast:back-face").Should().BeEnabled();
        app.Screen.ShouldMatchGolden("cast-options-back-face");
        app.Layout.ShouldBeClean();
        app.Modal.Row("cast:back-face").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("CastSpell", StringComparison.Ordinal) && c.Contains("back-face", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ARevealedOpponentHandCard_IsFaceUpInPlace_HoverableAndReachableByTab()
    {
        // CR 701.20: the engine sends the revealed card in full in its hand position; it is a
        // face-up card among the backs, the preview shows it on hover, Tab reaches it.
        using var app = Launch(On(Boards.OppHandOneRevealed));
        var blaze = app.OpponentHand.Card("Searing Blaze");
        blaze.Should().Exist();
        app.Screen.ShouldMatchGolden("opp-hand-one-revealed");
        app.Layout.ShouldBeClean();
        blaze.Hover();
        app.State.Preview.Should().Be("Searing Blaze");
        blaze.Focus();
        blaze.Should().HaveFocus();
    }

    [UiScenarioFact]
    public void AWholeRevealedHand_ShowsEveryCard()
    {
        using var app = Launch(On(Boards.OppHandAllRevealed));
        foreach (var name in new[] { "Searing Blaze", "Skewer the Critics", "Boros Charm", "Lightning Helix", "Sacred Foundry" })
            app.OpponentHand.Card(name).Should().Exist();
        app.Screen.ShouldMatchGolden("opp-hand-all-revealed");
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void OwnSpellOnTheStack_StopsOnResolve_WhenSomethingIsCastable()
    {
        // CR 117.3c: priority comes back to the caster; with a card to respond with, the client
        // stops and says what passing does.
        using var app = Launch(On(Boards.OwnSpellOnStack));
        app.Prompt.Should().BeKind("Priority").WithPrimary("Resolve");
        app.Screen.ShouldMatchGolden("own-spell-on-stack");
        app.Layout.ShouldBeClean();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("PassPriority", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void SacrificeCost_PicksTheArtifact()
    {
        // Arcbound Ravager's "Sacrifice an artifact" asks which artifact (CR 602.2b, 118.3).
        using var app = Launch(On(Boards.SacrificeCost));
        app.Prompt.Should().BeKind("Choice");
        var frogmite = app.Modal.Card("Frogmite").Node;
        app.Modal.Card("Frogmite").Click();
        app.Layout.ShouldBeClean();
        app.Screen.ShouldMatchGolden("sacrifice-cost");
        app.Modal.Button("Confirm").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("Choice", StringComparison.Ordinal) && c.Contains(frogmite.Id.ToString()!, StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Blockers_AssignOne()
    {
        using var app = Launch(On(Boards.DeclareBlockers));
        app.Prompt.Should().BeBlockers().WithPrimary("No blocks");
        app.Board.Card("Monastery Swiftspear").Should().Glow(Glow.Playable);
        app.OpponentBoard.Card("Goblin Guide").Should().Glow(Glow.Attacking);

        app.Board.Card("Monastery Swiftspear").Click();
        app.OpponentBoard.Card("Goblin Guide").Should().Glow(Glow.Target);
        app.OpponentBoard.Card("Goblin Guide").Click();
        app.Board.Card("Monastery Swiftspear").Should().Glow(Glow.Blocking);
        app.Prompt.Should().WithPrimary("Block with 1");
        app.Layout.ShouldBeClean();
        app.Screen.ShouldMatchGolden("blockers-one-assigned");

        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("DeclareBlockers Block[", StringComparison.Ordinal) && c.Contains('>', StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ModalSpell_UnavailableModeCannotBeChosen()
    {
        using var app = Launch(On(Boards.ModeUnavailable));
        app.Prompt.Should().BeKind("Mode");
        var rows = app.Nodes().Where(n => n.Kind == ScreenNodeKind.Row && n.Tag!.StartsWith("mode:", StringComparison.Ordinal)).ToList();
        rows.Should().Contain(r => !r.Enabled).And.Contain(r => r.Enabled);
        var off = rows.First(r => !r.Enabled);
        var on = rows.First(r => r.Enabled);
        app.Modal.Row(off.Tag!).Should().BeDisabled();
        app.Layout.ShouldBeClean();
        app.Screen.ShouldMatchGolden("mode-unavailable");

        app.Modal.Row(on.Tag!).Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseMode", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Scry_MoveACardToTheBottom()
    {
        using var app = Launch(On(Boards.Scry));
        app.Prompt.Should().BeKind("Scry");
        var mountain = app.Modal.Card("Mountain").Node;
        app.Modal.Card("Mountain").Click();
        app.Layout.ShouldBeClean();
        app.Screen.ShouldMatchGolden("scry-mountain-moved");
        app.Modal.Button("Done").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseScry", StringComparison.Ordinal) && c.Contains(mountain.Id.ToString()!, StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void Surveil_PutACardInTheGraveyard()
    {
        using var app = Launch(On(Boards.Surveil));
        app.Prompt.Should().BeKind("Surveil");
        var top = app.Nodes().First(n => n.Zone == "modal" && n.Kind == ScreenNodeKind.Card);
        app.Modal.Card(top.Name).Click();
        app.Modal.Button("Done").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseSurveil", StringComparison.Ordinal) && c.Contains(top.Id.ToString()!, StringComparison.Ordinal));
        app.Layout.ShouldBeClean();
    }

    // Prompt kinds the via-UI games rarely reach, driven the same way (input events only).

    [UiScenarioFact]
    public void BottomCards_AfterAMulligan()
    {
        using var app = Launch(On(Boards.BottomCards));
        app.Prompt.Should().BeKind("BottomCards");
        app.Modal.Button("Put on bottom").Should().BeDisabled();
        var tiles = app.Nodes().Where(n => n.Zone == "modal" && n.Kind == ScreenNodeKind.Card).ToList();
        foreach (var tile in tiles)
        {
            if (app.Button("Put on bottom").Node.Enabled) break;
            app.Modal.Card(tile.Name).Click();
        }
        app.Modal.Button("Put on bottom").Should().BeEnabled();
        app.Layout.ShouldBeClean();
        app.Modal.Button("Put on bottom").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseCardsToBottom Bottom[", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ChooseX_StepUpAndConfirm()
    {
        using var app = Launch(On(Boards.ChooseX));
        app.Prompt.Should().BeKind("ChooseX");
        var before = app.Primary.Node.Name;
        app.Modal.Row("plus").Click();
        app.Primary.Node.Name.Should().NotBe(before);
        app.Layout.ShouldBeClean();
        app.Primary.Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseX", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void DamageDivision_AssignTheRest()
    {
        using var app = Launch(On(Boards.DamageDivision));
        app.Prompt.Should().BeKind("DamageDivision");
        var plus = app.Nodes().First(n => n.Kind == ScreenNodeKind.Row && n.Tag!.StartsWith("plus:", StringComparison.Ordinal)).Tag!;
        for (var i = 0; i < 10 && !app.Button("Deal damage").Node.Enabled; i++) app.Modal.Row(plus).Click();
        app.Modal.Button("Deal damage").Should().BeEnabled();
        app.Layout.ShouldBeClean();
        app.Modal.Button("Deal damage").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("ChooseDamageDivision", StringComparison.Ordinal) || c.StartsWith("DivideDamage", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void DamageDivision_TransferALargeAmountToTheLastRow_AndCorrectAfterRefusal()
    {
        using var app = Launch(On("combat-damage-many-recipients") with { Size = "1024x640" });
        app.Texts.Should().Contain(t => t.Contains("too little to a blocker", StringComparison.Ordinal));
        var amounts = app.Nodes().Where(n => n.Tag?.StartsWith("value:", StringComparison.Ordinal) == true).ToArray();
        amounts.Should().HaveCount(12);
        var first = app.Modal.Row(amounts[0].Tag!);
        var last = app.Modal.Row(amounts[^1].Tag!);
        first.Click();
        app.Type("0", replace: true);
        app.Texts.Should().Contain("120000 left to assign.");
        app.Modal.Button("Deal damage").Should().BeDisabled();
        last.Focus();
        app.Type("120001", replace: true);
        app.Modal.Button("Deal damage").Should().BeDisabled();
        app.Type("120000", replace: true);
        app.Modal.Button("Deal damage").Should().BeEnabled();
        app.Layout.ShouldBeClean();

        app.Call("refuse-next", new System.Text.Json.Nodes.JsonObject { ["reason"] = "The blocker needs lethal damage." });
        app.Modal.Button("Deal damage").Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.Texts.Should().Contain(t => t.Contains("The blocker needs lethal damage.", StringComparison.Ordinal));
        last.Focus();
        app.Type("119999", replace: true);
        first.Focus();
        app.Type("1", replace: true);
        app.Modal.Button("Deal damage").Click();
        app.State.Commands.Should().HaveCount(2);
        app.State.Commands[0].Should().Contain($"{amounts[0].Tag![6..]}=0").And.Contain($"{amounts[^1].Tag![6..]}=120000");
        app.State.Commands[1].Should().Contain($"{amounts[0].Tag![6..]}=1").And.Contain($"{amounts[^1].Tag![6..]}=119999");
    }

    [UiScenarioFact]
    public void DamageDivision_AutomatedDriverUsesTheAmountFieldsWithMouseAndKeyboard()
    {
        using var app = Launch(On("combat-damage-many-recipients") with { Size = "1024x640" });
        foreach (var input in new[] { "mouse", "keyboard" })
        {
            app.Call("board", new System.Text.Json.Nodes.JsonObject { ["name"] = "combat-damage-many-recipients" });
            var last = app.Nodes().Last(n => n.Tag?.StartsWith("value:", StringComparison.Ordinal) == true).Tag!;
            app.Call("drive-damage-division", new System.Text.Json.Nodes.JsonObject { ["recipient"] = 11, ["input"] = input });
            app.State.Commands.Should().ContainSingle().Which.Should().Contain($"{last[6..]}=120000");
        }
    }

    [UiScenarioFact]
    public void ActionButtons_ReusedForAnotherPrompt_KeepNothingOfTheLastOne()
    {
        // The big button and the small ones are reused from prompt to prompt, and a keycap shifts
        // its button's label with copies of the button's boxes. Pay mana after an attack used to keep
        // the attack's ember, and Yield in Cancel's place its off-centre label.
        using (var attack = Launch(On(Boards.AttackRequirements)))
        {
            attack.Board.Card("Mogg Flunkies").Click();
            attack.Board.Card("Juggernaut").Click();
            attack.Prompt.Should().WithPrimary("Attack with 2");
        }
        using (var pay = Launch(On(Boards.PayManaAbility) with { AutoPayMana = false }))
        {
            pay.Prompt.Should().BePayMana();
            pay.Screen.RegionShouldMatchGolden("pay-button-after-attack", pay.Primary);
        }
        using var priority = Launch(On(Boards.OwnSpellOnStack));
        priority.Screen.RegionShouldMatchGolden("yield-after-cancel", priority.Button("Yield  ·  F6"));
    }

    [UiScenarioFact]
    public void OrderTwoTriggers()
    {
        using var app = Launch(On(Boards.OrderTriggers));
        app.Prompt.Should().BeKind("OrderTriggers");
        app.Modal.Row("up:1").Click();
        app.Layout.ShouldBeClean();
        app.Screen.ShouldMatchGolden("order-triggers-moved-up");
        app.Modal.Button("Confirm order").Click();
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("OrderTriggers", StringComparison.Ordinal));
    }
}
