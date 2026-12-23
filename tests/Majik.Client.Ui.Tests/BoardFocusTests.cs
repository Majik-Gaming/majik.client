using System.Text.Json;
using Majik.Client.Presentation.Match;
using Majik.Client.Ui.Board;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>Table layout design (2026-12-08), "Which board is shown".</summary>
public class BoardFocusTests
{
    private static readonly Guid Bot = Make.Bot, Ann = Guid.NewGuid(), Cy = Guid.NewGuid();

    private static MatchView Four(Guid? active = null, string phase = "PreCombatMain", params StackItemView[] stack) =>
        Make.Table(Make.Player(Bot, "Bot"), Make.Player(Ann, "Ann"), Make.Player(Cy, "Cy"))
            with { ActivePlayerId = active ?? Make.Me, Phase = phase, Stack = stack };

    private static StackItemView Spell(Guid controller) => new(Guid.NewGuid(), "Spell", controller, "Lava Spike", false);

    private static Guid Shown(BoardFocus focus, MatchView view, FocusAsk? ask = null)
    {
        focus.Update(view, ask ?? new FocusAsk());
        return focus.Shown(view).Id;
    }

    private static EventDto Declared(Guid attacker, Guid? player, Guid? permanent = null) =>
        new(Guid.NewGuid(), "AttackersDeclaredEvent", DateTime.UnixEpoch, JsonSerializer.SerializeToElement(new
        {
            attackingPlayerId = attacker,
            attackers = new[] { new { attackerId = Guid.NewGuid(), defendingPlayerId = player, defendingPermanentId = permanent } },
        }), 1);

    [Fact]
    public void FollowsTheActivePlayer_AndKeepsTheBoardOnYourTurn()
    {
        var focus = new BoardFocus();
        Shown(focus, Four()).Should().Be(Bot, "the next opponent in turn order");
        Shown(focus, Four(active: Ann)).Should().Be(Ann);
        Shown(focus, Four(active: Cy)).Should().Be(Cy);
        Shown(focus, Four()).Should().Be(Cy, "on your turn the board already shown stays");
    }

    [Fact]
    public void ALook_Lasts_UntilTheRulesGiveAnotherAnswer()
    {
        var focus = new BoardFocus();
        Shown(focus, Four(active: Ann));
        focus.Look(Cy, Four(active: Ann));
        Shown(focus, Four(active: Ann)).Should().Be(Cy);
        Shown(focus, Four(active: Bot)).Should().Be(Bot);
    }

    [Fact]
    public void APin_BeatsTheTurn_UntilUnpinned_AndIsDroppedWhenThePlayerLeaves()
    {
        var focus = new BoardFocus();
        Shown(focus, Four(active: Ann));
        focus.TogglePin();
        focus.Pinned.Should().Be(Ann);
        Shown(focus, Four(active: Cy)).Should().Be(Ann);
        focus.TogglePin();
        Shown(focus, Four(active: Cy)).Should().Be(Cy, "unpinned, the board follows again at once");

        focus.TogglePin();
        var left = Four().WithPlayer(Cy, p => p with { HasLost = true });
        Shown(focus, left).Should().Be(Bot, "CR 800.4a: the player left");
        focus.Pinned.Should().BeNull();
    }

    [Fact]
    public void ABlockPrompt_ShowsTheAttacker_EvenOverAPin_AndThePinComesBack()
    {
        var focus = new BoardFocus();
        Shown(focus, Four(active: Ann));
        focus.TogglePin();
        Shown(focus, Four(active: Cy), new FocusAsk(Blocking: Cy, Asked: true, Held: true)).Should().Be(Cy);
        Shown(focus, Four(active: Cy)).Should().Be(Ann);
    }

    [Fact]
    public void WhoeverAttacksYou_BeatsASpellOnTheStack()
    {
        var focus = new BoardFocus();
        var view = Four(active: Ann, phase: "DeclareBlockers", Spell(Cy));
        focus.Observe([Declared(Ann, Make.Me)], view);
        Shown(focus, view, new FocusAsk(Asked: true)).Should().Be(Ann);
    }

    [Fact]
    public void AnAttackOnYourPlaneswalker_IsAnAttackOnYou_AndOneOnAnotherPlayerIsNot()
    {
        var walker = Make.Card("Chandra", land: false);
        var view = Four(active: Ann, phase: "DeclareBlockers", Spell(Cy)).WithPlayer(Make.Me, p => p with { NonLands = [walker] });
        var focus = new BoardFocus();
        focus.Observe([Declared(Ann, null, walker.InstanceId)], view);
        Shown(focus, view, new FocusAsk(Asked: true)).Should().Be(Ann);
        focus.Observe([Declared(Ann, Bot)], view);
        Shown(focus, view, new FocusAsk(Asked: true)).Should().Be(Cy);
    }

    [Fact]
    public void TheStacksController_IsShownOnlyWhenYouAreAskedToAct()
    {
        var focus = new BoardFocus();
        var view = Four(active: Ann, stack: Spell(Cy));
        Shown(focus, view).Should().Be(Ann, "bots casting among themselves do not move the board");
        Shown(focus, view, new FocusAsk(Asked: true)).Should().Be(Cy);
        Shown(focus, Four(active: Ann)).Should().Be(Ann);
    }

    [Fact]
    public void NothingMoves_WhileAChoiceIsHalfMade()
    {
        var focus = new BoardFocus();
        Shown(focus, Four(active: Ann));
        Shown(focus, Four(active: Cy), new FocusAsk(Held: true)).Should().Be(Ann);
        Shown(focus, Four(active: Cy)).Should().Be(Cy, "it follows once the choice is made");
    }

    [Fact]
    public void YourSpellStillBeingCast_IsAHalfMadeChoice()
    {
        var casting = Spell(Make.Me) with { IsBeingCast = true };
        TableFocus.Casting(Four(stack: casting)).Should().BeTrue("CR 601.2: its choices are still being made");
        TableFocus.Casting(Four(stack: Spell(Make.Me))).Should().BeFalse("it is cast and waits to resolve");
        TableFocus.Casting(Four(stack: Spell(Ann) with { IsBeingCast = true })).Should().BeFalse("not your choice");
    }
}
