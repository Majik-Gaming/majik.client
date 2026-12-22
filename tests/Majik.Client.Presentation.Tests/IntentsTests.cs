using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Tests;

public class IntentsTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    [Fact]
    public void PriorityIntents()
    {
        Intents.Pass().Should().Be(new PassPriorityCommand());
        Intents.PlayLand(A).Should().Be(new PlayLandCommand(A));
        var cast = Intents.Cast(A).Should().BeOfType<CastSpellCommand>().Subject;
        cast.CardInstanceId.Should().Be(A);
        cast.TargetInstanceIds.Should().BeEmpty();
        cast.XValue.Should().BeNull();
        cast.PlayerId.Should().Be(Guid.Empty, "the session stamps the viewer");
    }

    [Fact]
    public void Activate_MapsEachAbilityKindToItsCommand()
    {
        var ability = Guid.NewGuid();
        Intents.Activate(new AbilityRefDto(A, Guid.Empty, "Mana"), "G").Should().Be(new ActivateManaAbilityCommand(A, "G"));
        Intents.Activate(new AbilityRefDto(A, Guid.Empty, "Mana")).Should().Be(new ActivateManaAbilityCommand(A, ""));
        Intents.Activate(new AbilityRefDto(A, ability, "Activated")).Should().Be(new ActivateAbilityCommand(A, ability));
        Intents.Activate(new AbilityRefDto(A, ability, "Loyalty")).Should().Be(new ActivateLoyaltyAbilityCommand(A, ability));
        FluentActions.Invoking(() => Intents.Activate(new AbilityRefDto(A, ability, "Static"))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void OpeningHandIntents()
    {
        Intents.Keep().Should().Be(new MulliganCommand(true));
        Intents.Mulligan().Should().Be(new MulliganCommand(false));
        Intents.PutOnBottom([A, B]).Should().BeOfType<ChooseCardsToBottomCommand>().Which.CardInstanceIds.Should().Equal(A, B);
    }

    [Fact]
    public void CastingIntents()
    {
        Intents.Targets([A, B]).Should().BeOfType<ChooseTargetsCommand>().Which.TargetInstanceIds.Should().Equal(A, B);
        Intents.ChooseX(3).Should().Be(new ChooseXCommand(3));
        Intents.ChooseMode(new ModeOptionDto(2, "third")).Should().Be(new ChooseModeCommand(2));
        Intents.AutoPayMana().Should().BeOfType<ChooseManaCommand>().Which.SourceInstanceIds.Should().BeEmpty();
        var plan = Intents.PayFloating([new UnitAssignmentDto("u1", "{G}")]).Should().BeOfType<ChooseManaCommand>().Subject;
        plan.SourceInstanceIds.Should().BeEmpty();
        plan.Plan!.Activations.Should().BeEmpty();
        plan.Plan.Assignments.Should().Equal(new UnitAssignmentDto("u1", "{G}"));
        Intents.PayMana([A]).Should().BeOfType<ChooseManaCommand>().Which.SourceInstanceIds.Should().Equal(A);
        Intents.CancelCast().Should().Be(new CancelCastCommand());
        Intents.OrderTriggers([B, A]).Should().BeOfType<OrderTriggersCommand>().Which.StackObjectIdsInOrder.Should().Equal(B, A);
    }

    [Fact]
    public void CombatIntents()
    {
        var defender = Guid.NewGuid();
        Intents.NoAttack().Should().BeOfType<DeclareAttackersCommand>().Which.Attackers.Should().BeEmpty();
        Intents.Attack([A, B], defender).Should().BeOfType<DeclareAttackersCommand>().Which.Attackers
            .Should().Equal(new AttackerDeclarationDto(A, defender), new AttackerDeclarationDto(B, defender));
        Intents.Attack([new AttackerDeclarationDto(A, B)]).Should().BeOfType<DeclareAttackersCommand>().Which.Attackers
            .Should().Equal(new AttackerDeclarationDto(A, B));
        Intents.NoBlock().Should().BeOfType<DeclareBlockersCommand>().Which.Blockers.Should().BeEmpty();
        Intents.Block([new BlockerDeclarationDto(A, B)]).Should().BeOfType<DeclareBlockersCommand>().Which.Blockers
            .Should().Equal(new BlockerDeclarationDto(A, B));
    }

    [Fact]
    public void LibraryIntents()
    {
        var scry = Intents.Scry([A], [B]).Should().BeOfType<ChooseScryCommand>().Subject;
        scry.ToBottomInstanceIds.Should().Equal(A);
        scry.TopOrderInstanceIds.Should().Equal(B);
        var surveil = Intents.Surveil([B], [A]).Should().BeOfType<ChooseSurveilCommand>().Subject;
        surveil.ToGraveyardInstanceIds.Should().Equal(B);
        surveil.TopOrderInstanceIds.Should().Equal(A);
        Intents.LibraryPick(A).Should().Be(new ChooseLibraryPickCommand(A));
        Intents.LibraryPick(null).Should().Be(new ChooseLibraryPickCommand(null));
        Intents.Reveal(A).Should().Be(new ChooseFromRevealedCommand(A));
        Intents.Reveal(null).Should().Be(new ChooseFromRevealedCommand(null));
    }

    [Fact]
    public void ChoiceIntents_EchoThePromptKind()
    {
        var raw = new PromptDto(Guid.NewGuid(), Guid.NewGuid(), [nameof(ChoiceCommand)])
        {
            ChoiceView = new ChoiceViewDto("PickN", 0, 2), ChoiceOptions = [new ChoiceOptionDto(A, "Card", "a")],
        };
        var prompt = (ChoicePrompt)PromptClassifier.Classify(raw);

        var pick = Intents.Choose(prompt, [A]).Should().BeOfType<ChoiceCommand>().Subject;
        pick.Kind.Should().Be("PickN");
        pick.SelectedInstanceIds.Should().Equal(A);

        var yes = Intents.ChooseYesNo(prompt with { Kind = "YesNo" }, true).Should().BeOfType<ChoiceCommand>().Subject;
        yes.Kind.Should().Be("YesNo");
        yes.YesNo.Should().BeTrue();
        Intents.YesNo(false).Should().Be(new ChooseYesNoCommand(false));
    }

    [Fact]
    public void DivideDamage()
    {
        Intents.DivideDamage([new DamageDivisionAllocationDto(A, 2), new DamageDivisionAllocationDto(B, 1)])
            .Should().BeOfType<ChooseDamageDivisionCommand>().Which.Allocations
            .Should().Equal(new DamageDivisionAllocationDto(A, 2), new DamageDivisionAllocationDto(B, 1));
    }


    [Fact]
    public void TurnFaceUp_EchoesTheOptionTheEngineOffered_AsASpecialActionNotAnAbility()
    {
        var option = new TurnFaceUpOptionDto("a/1/f0", A, "Turn face up", "{1}{G}");

        var command = Intents.TurnFaceUp(option).Should().BeOfType<TurnFaceUpCommand>().Subject;

        command.Should().Be(new TurnFaceUpCommand(A, "a/1/f0"));
        command.PlayerId.Should().Be(Guid.Empty, "the session stamps the viewer");
        FluentActions.Invoking(() => Intents.TurnFaceUp(null!)).Should().Throw<ArgumentNullException>();
    }
}
