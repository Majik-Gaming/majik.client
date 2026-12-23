using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>CR 701.15b with the real engine: a goaded creature obeys two requirements by
/// attacking, so the prompt asks for two from one creature and the screen's plan must accept that
/// declaration. Here the player's own Vengeful Ancestor goads their Grizzly Bears.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class GoadedAttackInAGameTests
{
    [Fact]
    public async Task AGoadedCreature_CanBeDeclared_AndNoAttackIsRefused()
    {
        const string Ancestor = "Vengeful Ancestor";
        await using var game = PlacedGame.Start(
            [("Grizzly Bears", ZoneType.Battlefield), (Ancestor, ZoneType.Hand),
             ("Mountain", ZoneType.Battlefield), ("Mountain", ZoneType.Battlefield),
             ("Mountain", ZoneType.Battlefield), ("Mountain", ZoneType.Battlefield)]);
        var cast = false;

        while (true)
        {
            var m = game.Next();
            if (m.Model is not AttackersPrompt attack)
            {
                var command = game.Passive(m);
                if (!cast && m.View.You.Hand.FirstOrDefault(c => c.Name == Ancestor) is { } card
                    && m.Prompt.LegalActions?.CastableCardIds.Contains(card.InstanceId) == true)
                {
                    command = Intents.Cast(card.InstanceId);
                    cast = true;
                }
                else if (m.Model is TargetsPrompt)
                    command = Intents.Targets([m.View.You.Battlefield.Single(c => c.Name == "Grizzly Bears").InstanceId]);
                await game.SubmitAsync(command);
                continue;
            }
            var bears = m.View.You.Battlefield.Single(c => c.Name == "Grizzly Bears").InstanceId;
            attack.EligibleAttackerIds.Should().Equal(bears);
            attack.RequirementsToObey.Should().Be(2);
            var defender = m.State.Players.Single(p => p.Id != m.Prompt.PlayerId).Id;
            var plan = new AttackPlan(attack, defender);
            plan.Problem.Should().Be(new CombatProblem(CombatProblemKind.MustAttack, bears));
            (await game.Session.SubmitAsync(plan.Command())).Accepted.Should().BeFalse();
            plan.Toggle(bears).Should().BeTrue();
            plan.Problem.Should().BeNull();
            await game.SubmitAsync(plan.Command());
            break;
        }
    }
}
