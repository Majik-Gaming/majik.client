using FluentAssertions;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Client.Ui.Layout;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Xunit;

namespace Majik.Client.Ui.Tests;

/// <summary>#114: the ability menu of a permanent (one row per ability, its cost in a column, the
/// ability's own text, "from" for lent abilities, unavailable ones greyed with the engine's reason)
/// and where it opens (next to the card, always on screen).</summary>
public sealed class AbilityMenuTests
{
    private const string Grist = "Grist, the Hunger Tide";
    private const string GristText =
        "As long as Grist, the Hunger Tide isn't on the battlefield, it's a 1/1 Insect creature in addition to its other types.\n"
        + "+1: Create a 1/1 black and green Insect creature token, then mill a card. If an Insect card was milled this way, put a loyalty counter on Grist and repeat this process.\n"
        + "−2: You may sacrifice a creature. When you do, destroy target creature or planeswalker.\n"
        + "−5: Each opponent loses life equal to the number of creature cards in your graveyard.";

    private static PriorityPrompt Prompt(AbilityRefDto[] offered, UnavailableAbilityDto[]? unavailable) =>
        (PriorityPrompt)PromptClassifier.Classify(Make.Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [], offered, [], unavailable),
        });

    [Fact]
    public void Grist_ThreeLoyaltyRows_InPrintedOrder_WithTheirText_AndTheUnpayableOneGreyedWithTheEnginesReason()
    {
        var id = Guid.NewGuid();
        Guid plus = Guid.NewGuid(), minus2 = Guid.NewGuid(), minus5 = Guid.NewGuid();
        var grist = Make.Card(Grist, land: false, id: id) with
        {
            Abilities = [new AbilityDto("Loyalty", "+1", plus), new AbilityDto("Loyalty", "-2", minus2), new AbilityDto("Loyalty", "-5", minus5),
                new AbilityDto("Static", "static ability")],
        };
        var prompt = Prompt([new AbilityRefDto(id, plus, "Loyalty"), new AbilityRefDto(id, minus2, "Loyalty")],
            [new UnavailableAbilityDto(id, minus5, "Loyalty", "Not enough loyalty")]);

        var rows = AbilityMenu.For(prompt, grist, GristText);

        rows.Select(r => r.Cost).Should().Equal("+1", "−2", "−5");
        rows.Should().OnlyContain(r => r.IsLoyalty);
        rows[0].Text.Should().StartWith("Create a 1/1 black and green Insect creature token, then mill a card. If an Insect card")
            .And.EndWith("repeat this process.", "the whole ability, never cut to its first sentence");
        rows[1].Text.Should().Be("You may sacrifice a creature. When you do, destroy target creature or planeswalker.");
        rows.Select(r => r.Enabled).Should().Equal(true, true, false);
        rows[2].Reason.Should().Be("Not enough loyalty");
        rows[2].Command.Should().BeNull();
        rows[0].Command.Should().BeOfType<ActivateLoyaltyAbilityCommand>();
        rows.Select(r => r.Key).Should().Equal(1, 2, null);
        rows[0].Tag.Should().Be($"ability:{plus}|");
        rows[2].Tag.Should().NotStartWith("ability:", "a greyed row is never a target for the click driver");
    }

    [Fact]
    public void LentAbilities_ComeAfterTheCardsOwn_EachWithItsCostTextAndSource_NeverActivateCardName()
    {
        var id = Guid.NewGuid();
        Guid yawgSac = Guid.NewGuid(), yawgPro = Guid.NewGuid(), pump = Guid.NewGuid(), ping = Guid.NewGuid();
        var cauldron = Guid.NewGuid();
        AbilityDto Lent(Guid a, string text, string from) =>
            new("Activated", $"{text} (from {from})", a, text, text[..text.IndexOf(':')], from, Guid.NewGuid(), cauldron);
        var cub = Make.Card("Badgermole Cub", land: false, id: id) with
        {
            Abilities =
            [
                new AbilityDto("Triggered", "triggered ability"),
                Lent(yawgSac, "Pay 1 life, Sacrifice another creature: Put a -1/-1 counter on up to one target creature and draw a card.", "Yawgmoth, Thran Physician"),
                Lent(yawgPro, "{B}{B}, Discard a card: Proliferate.", "Yawgmoth, Thran Physician"),
                Lent(pump, "{4}: Put a +1/+1 counter on Badgermole Cub.", "Walking Ballista"),
                Lent(ping, "Remove a +1/+1 counter from Badgermole Cub: It deals 1 damage to any target.", "Walking Ballista"),
            ],
        };
        var prompt = Prompt([new AbilityRefDto(id, yawgSac, "Activated"), new AbilityRefDto(id, ping, "Activated")],
            [new UnavailableAbilityDto(id, yawgPro, "Activated", "Not enough mana"), new UnavailableAbilityDto(id, pump, "Activated", "Not enough mana")]);

        var rows = AbilityMenu.For(prompt, cub, "When this creature enters, earthbend 1.");

        rows.Should().HaveCount(4);
        rows.Select(r => r.From).Should().Equal("Yawgmoth, Thran Physician", "Yawgmoth, Thran Physician", "Walking Ballista", "Walking Ballista");
        rows.Select(r => r.Cost).Should().Equal("Pay 1 life, Sacrifice another creature", "{B}{B}, Discard a card", "{4}", "Remove a +1/+1 counter");
        rows[3].Text.Should().Be("It deals 1 damage to any target.");
        rows.Should().NotContain(r => r.Text.StartsWith("Activate", StringComparison.Ordinal));
        rows.Select(r => r.Enabled).Should().Equal(true, false, false, true);
        rows.Select(r => r.Key).Should().Equal(1, null, null, 2);
        rows[1].Reason.Should().Be("Not enough mana");
    }

    [Fact]
    public void OwnActivatedAbilities_ReadThePrintedLines_InOrder_ManaRowsFirst()
    {
        var id = Guid.NewGuid();
        Guid sac = Guid.NewGuid(), pro = Guid.NewGuid();
        var yawg = Make.Card("Yawgmoth, Thran Physician", land: false, id: id) with
        {
            Abilities = [new AbilityDto("Activated", "ActivatedAbility", sac), new AbilityDto("Activated", "ActivatedAbility", pro)],
        };
        var prompt = Prompt([new AbilityRefDto(id, pro, "Activated")], [new UnavailableAbilityDto(id, sac, "Activated", "Can't pay the cost")]);

        var rows = AbilityMenu.For(prompt, yawg,
            "Protection from Humans\nPay 1 life, Sacrifice another creature: Put a -1/-1 counter on up to one target creature and draw a card.\n{B}{B}, Discard a card: Proliferate. (Choose any number of permanents and/or players, then give each another counter of each kind already there.)");

        rows.Select(r => (r.Cost, r.Text, r.Enabled)).Should().Equal(
            ("Pay 1 life, Sacrifice another creature", "Put a -1/-1 counter on up to one target creature and draw a card.", false),
            ("{B}{B}, Discard a card", "Proliferate.", true));
        rows[0].Reason.Should().Be("Can't pay the cost");
        rows.Should().OnlyContain(r => r.From == null);
    }

    [Fact]
    public void ManaRows_AreTheOfferedColours_AsToday()
    {
        var id = Guid.NewGuid();
        var mana = new AbilityRefDto(id, Guid.Empty, "Mana");
        var land = Make.Card("Steam Vents", id: id) with { ProducedManaColors = "UR" };
        var rows = AbilityMenu.For(Prompt([mana], []), land, "({T}: Add {U} or {R}.)");
        rows.Select(r => r.Text).Should().Equal("Add {U}", "Add {R}");
        rows.Select(r => r.Tag).Should().Equal($"ability:{Guid.Empty}|U", $"ability:{Guid.Empty}|R");
        rows.Should().OnlyContain(r => r.IsMana && r.Enabled);
        AbilityMenu.ActsAtOnce(rows).Should().BeFalse("two colours: the menu asks which");
        AbilityMenu.ActsAtOnce(AbilityMenu.For(Prompt([mana], []), land with { ProducedManaColors = "R" }, null)).Should().BeTrue();
    }

    [Fact]
    public void AManaSourceThatMakesNoMana_SaysSo_AndOneClickOpensTheMenuInsteadOfTapping()
    {
        // CR 106.5, 605.2 (#344): a set that is empty now (Command Tower with no commander colours).
        // The permanent lists one mana ability per colour and one that adds nothing.
        var id = Guid.NewGuid();
        var mana = new AbilityRefDto(id, Guid.Empty, "Mana");
        var tower = Make.Card("Command Tower", id: id) with { ProducedManaColors = "", Abilities = ManaAbilities(6) };

        var rows = AbilityMenu.For(Prompt([mana], []), tower, "{T}: Add one mana of any color in your commander's color identity.");

        var row = rows.Should().ContainSingle().Which;
        row.Text.Should().Be("Tap for no mana");
        row.Enabled.Should().BeTrue();
        row.Command.Should().Be(new ActivateManaAbilityCommand(id, "0"), "\"0\" names the ability that adds no mana");
        row.Tag.Should().Be($"ability:{Guid.Empty}|0");
        AbilityMenu.ActsAtOnce(rows).Should().BeFalse("one click never taps a permanent for nothing");
        AbilityMenu.Opens(rows).Should().BeTrue();
    }

    [Fact]
    public void ALoneManaAbilityThatMakesNoManaNow_NeedsNoName_AndStillDoesNotActAtOnce()
    {
        // Gaea's Cradle with no creatures: one ability, so "" names it.
        var id = Guid.NewGuid();
        var cradle = Make.Card("Gaea's Cradle", id: id) with { Abilities = ManaAbilities(1) };

        var rows = AbilityMenu.For(Prompt([new AbilityRefDto(id, Guid.Empty, "Mana")], []), cradle, null);

        rows.Should().ContainSingle().Which.Command.Should().Be(new ActivateManaAbilityCommand(id, ""));
        AbilityMenu.ActsAtOnce(rows).Should().BeFalse();
    }

    [Fact]
    public void AOneColourSourceWithSeveralManaAbilities_NamesItsColour()
    {
        // Command Tower under Urborg with no commander colours: {B}, beside the ability that adds no
        // mana, so the engine refuses "" there. Still one click: only mana would be made.
        var id = Guid.NewGuid();
        var tower = Make.Card("Command Tower", id: id) with { ProducedManaColors = "B", Abilities = ManaAbilities(6) };

        var rows = AbilityMenu.For(Prompt([new AbilityRefDto(id, Guid.Empty, "Mana")], []), tower, null);

        var row = rows.Should().ContainSingle().Which;
        row.Text.Should().Be("Add {B}");
        row.Command.Should().Be(new ActivateManaAbilityCommand(id, "B"));
        row.Tag.Should().Be($"ability:{Guid.Empty}|B");
        AbilityMenu.ActsAtOnce(rows).Should().BeTrue();
    }

    private static AbilityDto[] ManaAbilities(int count) =>
        [.. Enumerable.Range(0, count).Select(_ => new AbilityDto("ManaAbility", "ManaAbility"))];

    [Fact]
    public void ManaOnlyPermanent_TapsOnOneClick_AndNoMenuOpens()
    {
        var id = Guid.NewGuid();
        var mana = new AbilityRefDto(id, Guid.Empty, "Mana");
        var forest = Make.Card("Forest", id: id) with { ProducedManaColors = "G", Abilities = [new AbilityDto("ManaAbility", "ManaAbility")] };
        var rows = AbilityMenu.For(Prompt([mana], []), forest, "({T}: Add {G}.)");
        rows.Should().ContainSingle().Which.IsMana.Should().BeTrue();
        AbilityMenu.ActsAtOnce(rows).Should().BeTrue("tapping a plain land for mana stays one click");
        AbilityMenu.Opens(rows).Should().BeFalse();
    }

    [Fact]
    public void AnyNonManaAbility_OfferedOrGreyed_OpensTheMenuEvenWithOneEnabledManaRow()
    {
        var id = Guid.NewGuid();
        Guid draw = Guid.NewGuid();
        var stone = Make.Card("Mind Stone", land: false, id: id) with
        {
            ProducedManaColors = "C",
            Abilities = [new AbilityDto("ManaAbility", "ManaAbility"), new AbilityDto("Activated", "ActivatedAbility", draw)],
        };
        var text = "{T}: Add {C}.\n{1}, {T}, Sacrifice this artifact: Draw a card.";
        var mana = new AbilityRefDto(id, Guid.Empty, "Mana");
        var greyedDraw = AbilityMenu.For(Prompt([mana], [new UnavailableAbilityDto(id, draw, "Activated", "Not enough mana")]), stone, text);
        greyedDraw.Should().HaveCount(2);
        greyedDraw[1].Cost.Should().Be("{1}, {T}, Sacrifice this artifact");
        AbilityMenu.ActsAtOnce(greyedDraw).Should().BeFalse("the menu shows why the other ability can't be used");
        AbilityMenu.Opens(greyedDraw).Should().BeTrue();

        var offeredDraw = AbilityMenu.For(Prompt([mana, new AbilityRefDto(id, draw, "Activated")], []), stone, text);
        AbilityMenu.ActsAtOnce(offeredDraw).Should().BeFalse();
        AbilityMenu.Opens(offeredDraw).Should().BeTrue();
    }

    [Fact]
    public void AnAnimatedLand_WithGreyedLentAbilities_OpensTheMenu_NotTapsForMana()
    {
        var id = Guid.NewGuid();
        Guid pump = Guid.NewGuid(), ping = Guid.NewGuid();
        var cauldron = Guid.NewGuid();
        AbilityDto Lent(Guid a, string text) =>
            new("Activated", text, a, text, text[..text.IndexOf(':')], "Walking Ballista", Guid.NewGuid(), cauldron);
        var land = Make.Card("Stomping Ground", id: id) with
        {
            ProducedManaColors = "RG",
            Abilities =
            [
                new AbilityDto("ManaAbility", "ManaAbility"),
                Lent(pump, "{4}: Put a +1/+1 counter on Stomping Ground."),
                Lent(ping, "Remove a +1/+1 counter from Stomping Ground: It deals 1 damage to any target."),
            ],
        };
        var one = land with { ProducedManaColors = "R" };
        var prompt = Prompt([new AbilityRefDto(id, Guid.Empty, "Mana")],
            [new UnavailableAbilityDto(id, pump, "Activated", "Not enough mana"), new UnavailableAbilityDto(id, ping, "Activated", "No +1/+1 counter")]);

        var rows = AbilityMenu.For(prompt, one, "({T}: Add {R} or {G}.)");

        rows.Should().HaveCount(3);
        rows.Count(r => r.IsMana && r.Enabled).Should().Be(1);
        rows.Where(r => !r.IsMana).Should().OnlyContain(r => !r.Enabled && r.From == "Walking Ballista");
        AbilityMenu.ActsAtOnce(rows).Should().BeFalse("greyed lent abilities still open the menu");
        AbilityMenu.Opens(rows).Should().BeTrue();
    }

    [Fact]
    public void AnAbilityWord_IsNotPartOfTheCost()
    {
        AbilityMenu.ShortCost("Threshold — {R}, {T}, Sacrifice this land", "Barbarian Ring").Should().Be("{R}, {T}, Sacrifice this land");
        AbilityMenu.ShortCost("Landfall — {2}, {T}", "Some Card").Should().Be("{2}, {T}");
        AbilityMenu.ShortCost("Metalcraft — {T}, Remove a +1/+1 counter from this creature", "Some Card").Should().Be("{T}, Remove a +1/+1 counter");
        AbilityMenu.ShortCost("{1}, {T}, Sacrifice this land", "Horizon Canopy").Should().Be("{1}, {T}, Sacrifice this land");
    }

    [Fact]
    public void IdenticalRows_AreToldApart()
    {
        var id = Guid.NewGuid();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var text = "{4}: Put a +1/+1 counter on Badgermole Cub.";
        AbilityDto Lent(Guid x) => new("Activated", text, x, text, "{4}", "Walking Ballista", Guid.NewGuid(), Guid.NewGuid());
        var cub = Make.Card("Badgermole Cub", land: false, id: id) with { Abilities = [Lent(a), Lent(b)] };
        var rows = AbilityMenu.For(Prompt([new AbilityRefDto(id, a, "Activated"), new AbilityRefDto(id, b, "Activated")], []), cub, null);
        rows.Select(r => (r.Cost, r.Text, r.From)).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public void AnOlderEngineWithNoUnavailableList_ListsOnlyTheOfferedAbilities()
    {
        var id = Guid.NewGuid();
        Guid plus = Guid.NewGuid(), minus = Guid.NewGuid();
        var grist = Make.Card(Grist, land: false, id: id) with
        {
            Abilities = [new AbilityDto("Loyalty", "+1", plus), new AbilityDto("Loyalty", "-2", minus)],
        };
        var rows = AbilityMenu.For(Prompt([new AbilityRefDto(id, plus, "Loyalty")], null), grist, GristText);
        rows.Should().ContainSingle().Which.Cost.Should().Be("+1");
    }

    [Theory]
    [InlineData(100, "right")]   // a card at the left edge: the menu opens on its right
    [InlineData(800, "right")]   // the middle
    [InlineData(1300, "left")]   // the right edge: it flips to the left
    public void MenuPlacement_BesideTheCard_PreferringTheRight_AlwaysOnScreen(float cardX, string side)
    {
        var window = new Box(0, 0, 1440, 900);
        var card = new Box(cardX, 600, 120, 168);
        var at = MenuPlacement.Place(window, card, 380, 260);
        var menu = new Box(at.X, at.Y, 380, 260);
        (menu.X >= MenuPlacement.Margin && menu.Right <= 1440 - MenuPlacement.Margin).Should().BeTrue();
        (menu.Y >= MenuPlacement.Margin && menu.Bottom <= 900 - MenuPlacement.Margin).Should().BeTrue();
        if (side == "right") menu.X.Should().Be(card.Right + MenuPlacement.Gap);
        else menu.Right.Should().Be(card.X - MenuPlacement.Gap);
        (menu.Bottom > card.Y && menu.Y < card.Bottom).Should().BeTrue("level with the card");
    }

    [Fact]
    public void MenuPlacement_TallerThanTheRoomBelow_ShiftsUp_AndAWindowTooSmallStillClamps()
    {
        var at = MenuPlacement.Place(new Box(0, 0, 1280, 720), new Box(500, 650, 100, 60), 380, 300);
        (at.Y + 300).Should().BeLessThanOrEqualTo(720 - MenuPlacement.Margin);
        var tiny = MenuPlacement.Place(new Box(0, 0, 300, 200), new Box(100, 50, 100, 100), 380, 300);
        tiny.X.Should().Be(MenuPlacement.Margin);
        tiny.Y.Should().Be(MenuPlacement.Margin);
    }


    [Fact]
    public void AFaceDownPermanent_HasATurnUpRow_ThatNeverActsAtOnce_AndSendsTheOfferedOption()
    {
        // CR 116.2b (engine #6129): a special action with the engine's price. One click never pays: the menu opens.
        var id = Guid.NewGuid();
        var card = Make.Card("Face-down permanent", land: false, id: id) with { IsFaceDown = true };
        var option = new TurnFaceUpOptionDto("a/1/f0", id, "Turn face up", "{1}{G}");
        var prompt = Make.Priority(turnUp: [option, new TurnFaceUpOptionDto("a/1/f1", Guid.NewGuid(), "Turn face up", "{3}")]);

        var rows = AbilityMenu.For(prompt, card, oracleText: null);

        var row = rows.Should().ContainSingle().Which;
        row.IsTurnUp.Should().BeTrue();
        row.Cost.Should().Be("{1}{G}", "the engine's price, never derived from the card");
        row.Text.Should().Be("Turn face up");
        row.Enabled.Should().BeTrue();
        row.Tag.Should().Be("turnup:a/1/f0");
        row.Command.Should().Be(new TurnFaceUpCommand(id, "a/1/f0"));
        row.Key.Should().Be(1);
        AbilityMenu.ActsAtOnce(rows).Should().BeFalse("turning a permanent up spends mana: the price is shown first");
        AbilityMenu.Opens(rows).Should().BeTrue();
    }

    [Fact]
    public void ACardWithNoTurnUpOption_HasNoTurnUpRow_AndAPermanentOfAnotherSeatNeverGetsOne()
    {
        var id = Guid.NewGuid();
        var theirs = Make.Card("Face-down permanent", land: false) with { IsFaceDown = true };
        var prompt = Make.Priority(turnUp: [new TurnFaceUpOptionDto("a/1/f0", id, "Turn face up", "{1}{G}")]);

        AbilityMenu.For(prompt, theirs, null).Should().BeEmpty("only an offered option makes a row: nothing is read from the card");
        AbilityMenu.For(Make.Priority(), Make.Card("Face-down permanent", land: false, id: id) with { IsFaceDown = true }, null).Should().BeEmpty();
    }
}
