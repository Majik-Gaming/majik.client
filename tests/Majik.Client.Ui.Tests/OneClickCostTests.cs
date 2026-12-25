using FluentAssertions;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Xunit;

namespace Majik.Client.Ui.Tests;

/// <summary>One click never spends another permanent: an ability whose cost takes one
/// (<see cref="AbilityDto.SpendsOtherPermanents"/>) opens the menu, even when it is the only row.
/// Mana, life and the permanent itself keep the one click.</summary>
public sealed class OneClickCostTests
{
    private static PriorityPrompt Prompt(params AbilityRefDto[] offered) =>
        (PriorityPrompt)PromptClassifier.Classify(Make.Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [], offered, [], null),
        });

    [Theory]
    [InlineData("Lumen-Class Frigate", "Station (Tap another creature you control: ...)", true)]
    [InlineData("Smuggler's Copter", "Crew 1", true)]
    [InlineData("Mind Stone", "{1}, {T}, Sacrifice this artifact: Draw a card.", false)]
    public void ALoneActivatedAbility(string name, string text, bool takesAnother)
    {
        var id = Guid.NewGuid();
        var ability = Guid.NewGuid();
        var card = Make.Card(name, land: false, id: id) with
        {
            Abilities = [new AbilityDto("Activated", "ActivatedAbility", ability, SpendsOtherPermanents: takesAnother)],
        };

        var rows = AbilityMenu.For(Prompt(new AbilityRefDto(id, ability, "Activated")), card, text);

        AbilityMenu.ActsAtOnce(rows).Should().Be(!takesAnother);
        AbilityMenu.Opens(rows).Should().Be(takesAnother);
    }

    [Theory]
    [InlineData("Ashnod's Altar", "Sacrifice a creature: Add {C}{C}.", true)]
    [InlineData("Lotus Petal", "{T}, Sacrifice this artifact: Add one mana of any color.", false)]
    [InlineData("Forest", "({T}: Add {G}.)", false)]
    public void ALoneManaAbility(string name, string text, bool takesAnother)
    {
        var id = Guid.NewGuid();
        var card = Make.Card(name, land: false, id: id) with
        {
            ProducedManaColors = "C",
            Abilities = [new AbilityDto("ManaAbility", "ManaAbility", SpendsOtherPermanents: takesAnother)],
        };

        var rows = AbilityMenu.For(Prompt(new AbilityRefDto(id, Guid.Empty, "Mana")), card, text);

        rows.Should().ContainSingle().Which.IsMana.Should().BeTrue();
        AbilityMenu.ActsAtOnce(rows).Should().Be(!takesAnother);
        rows[0].Cost.Should().Be(takesAnother ? "Sacrifice a creature" : "", "the row says what goes");
    }

    // A lent or added mana ability is not the printed line, and two printed lines can't be told apart.
    [Theory]
    [InlineData("Sacrifice a creature: Add {C}{C}.", true)]
    [InlineData("{T}: Add {C}.\nSacrifice a creature: Add {B}.", false)]
    [InlineData(null, false)]
    public void AManaCostThatCantBeTold_IsSaidInGeneralWords(string? text, bool added)
    {
        var id = Guid.NewGuid();
        var card = Make.Card("Altar", land: false, id: id) with
        {
            ProducedManaColors = "B",
            Abilities = [new AbilityDto("ManaAbility", "ManaAbility", SpendsOtherPermanents: true, Added: added)],
        };

        var rows = AbilityMenu.For(Prompt(new AbilityRefDto(id, Guid.Empty, "Mana")), card, text);

        rows.Should().ContainSingle().Which.Cost.Should().Be(AbilityMenu.SpendsOtherMana);
    }

    [Fact]
    public void AnOfferedAbilityTheSnapshotDoesNotName_IsAskedFirst()
    {
        var id = Guid.NewGuid();
        var rows = AbilityMenu.For(Prompt(new AbilityRefDto(id, Guid.NewGuid(), "Activated")),
            Make.Card("Unknown", land: false, id: id), null);

        AbilityMenu.ActsAtOnce(rows).Should().BeFalse("its cost is unknown");
    }

    // CR 702.49a: ninjutsu returns an unblocked attacker, another permanent.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHandCardsLoneAbility(bool takesAnother)
    {
        var id = Guid.NewGuid();
        var ability = Guid.NewGuid();
        var card = Make.Card("Ninja of the Deep Hours", land: false, id: id) with
        {
            Abilities = [new AbilityDto("Activated", "ActivatedAbility", ability, SpendsOtherPermanents: takesAnother)],
        };
        var rows = CardActions.For(Prompt(new AbilityRefDto(id, ability, "Activated")), card, "Ninjutsu {1}{U}");

        CardActions.ActsAtOnce(rows).Should().Be(!takesAnother);
    }

    [Fact]
    public void CastingACard_StaysOneClick()
    {
        var id = Guid.NewGuid();
        var rows = CardActions.For(Make.Priority(casts: [id]), Make.Card("Shock", land: false, id: id), null);

        CardActions.ActsAtOnce(rows).Should().BeTrue();
    }
}
