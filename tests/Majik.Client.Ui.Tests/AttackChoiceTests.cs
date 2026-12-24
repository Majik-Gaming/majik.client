using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>Choose whom each creature attacks (CR 508.1b).</summary>
public class AttackChoiceTests
{
    private static readonly Guid Bot = Make.Bot, Ann = Guid.NewGuid(), Cy = Guid.NewGuid();
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    private static AttackersPrompt Attack(params AttackOptionDto[] options) =>
        (AttackersPrompt)PromptClassifier.Classify(Make.Dto(nameof(DeclareAttackersCommand)) with
        {
            EligibleAttackerIds = options.Select(o => o.AttackerId).ToList(),
            AttackOptions = options,
        });

    private static AttackOptionDto Any(Guid id) => new(id, [Bot, Ann, Cy], false, false);

    private static MatchView Four() => Make.Table(Make.Player(Bot, "Bot 1 — Burn"), Make.Player(Ann, "Bot 2 — Elves"), Make.Player(Cy, "Bot 3 — Zoo"));

    [Fact]
    public void TheFirstDefender_IsTheFirstInTurnOrder_AndEveryLegalOneIsListed()
    {
        var walker = Make.Card("Jace", land: false);
        var view = Four().WithPlayer(Ann, p => p with { NonLands = [walker] });
        var list = AttackDefenders.List(new AttackPlan(Attack(new AttackOptionDto(A, [walker.InstanceId, Cy, Bot], false, false))).Defenders, view);
        list.Select(d => d.Id).Should().Equal(Bot, Cy, walker.InstanceId);
        list.Select(d => d.Name).Should().Equal("Bot 1", "Bot 3", "Jace (Bot 2)");
    }

    [Fact]
    public void ACreature_GoesAtTheChosenDefender_AtOnce()
    {
        var plan = new AttackPlan(Attack(Any(A), Any(B)), Bot);
        plan.Next.Should().Be(Bot);
        plan.Pick(Ann).Should().BeTrue();
        plan.Toggle(A).Should().BeTrue();
        plan.DefenderOf(A).Should().Be(Ann);
        plan.Armed.Should().BeNull();
        plan.Pick(Cy);
        plan.Toggle(B);
        plan.DefenderOf(A).Should().Be(Ann, "choosing the next defender moves nobody already sent in");
        plan.DefenderOf(B).Should().Be(Cy);
    }

    [Fact]
    public void AnArmedAttacker_IsReAimedAlone_AndTheNextDefenderStays()
    {
        var plan = new AttackPlan(Attack(Any(A), Any(B)), Bot);
        plan.Toggle(A);
        plan.Toggle(B);
        plan.Toggle(A);
        plan.Armed.Should().Be(A);
        plan.Pick(Cy).Should().BeTrue();
        plan.DefenderOf(A).Should().Be(Cy);
        plan.DefenderOf(B).Should().Be(Bot);
        plan.Next.Should().Be(Bot);
        plan.Armed.Should().BeNull();
    }

    [Fact]
    public void All_SendsEveryCreatureAtTheChosenDefender()
    {
        var plan = new AttackPlan(Attack(Any(A), Any(B)), Bot);
        plan.Toggle(A);
        plan.Pick(Ann);
        plan.All();
        plan.Declarations.Should().BeEquivalentTo([new AttackerDeclarationDto(A, Ann), new AttackerDeclarationDto(B, Ann)]);
    }

    [Fact]
    public void Requirements_StillDecide()
    {
        // CR 701.15b: goaded by Bot, so another player while one can be attacked.
        var goaded = new AttackOptionDto(A, [Bot, Ann], true, false, RequirementsByDefender: [1, 2]);
        var cantBot = new AttackOptionDto(B, [Ann, Cy], false, false);
        var plan = new AttackPlan(Attack(goaded, cantBot), Bot);
        plan.All();
        plan.DefenderOf(A).Should().Be(Ann);
        plan.DefenderOf(B).Should().Be(Ann);
    }

    [Fact]
    public void WithOneDefender_NothingIsAsked()
    {
        var plan = new AttackPlan(Attack(new AttackOptionDto(A, [Bot], false, false)), Bot);
        plan.Pick(Bot).Should().BeFalse();
        plan.HasDefenderChoice.Should().BeFalse();
    }
}
