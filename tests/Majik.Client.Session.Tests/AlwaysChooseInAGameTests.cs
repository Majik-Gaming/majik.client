using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>"Always choose this" against the real engine: three "you may gain 1 life" triggers waiting
/// at once (CR 603.3b), each answered once.</summary>
public class AlwaysChooseInAGameTests
{
    [Fact]
    public async Task EachAbility_IsAskedOnce_AndItsAnswerRepeats()
    {
        await using var game = PlacedGame.Start(
            [
                ("Kor Firewalker", ZoneType.Battlefield), ("Kor Firewalker", ZoneType.Battlefield),
                ("Dragon's Claw", ZoneType.Battlefield), ("Mountain", ZoneType.Battlefield), ("Mountain", ZoneType.Battlefield),
                ("Lightning Bolt", ZoneType.Hand), ("Lightning Bolt", ZoneType.Hand),
            ]);
        var always = new AlwaysChoose();
        var asked = new List<string>();
        var answered = 0;
        var casts = 0;
        var life = 0;

        while (true)
        {
            var m = game.Next();
            life = m.View.You.Life;
            if (m.Model is YesNoPrompt question)
            {
                if (always.For(question) is { } remembered)
                {
                    answered++;
                    await game.SubmitAsync(new ChooseYesNoCommand(remembered.Yes) { PlayerId = m.Prompt.PlayerId });
                    continue;
                }
                var yes = question.SourceCardName == "Kor Firewalker";
                asked.Add(question.SourceCardName!);
                always.Remember(question, yes);
                await game.SubmitAsync(new ChooseYesNoCommand(yes) { PlayerId = m.Prompt.PlayerId });
                continue;
            }
            if (m.Model is PriorityPrompt priority && m.View.IsYourTurn && m.View.Stack.Count == 0 && casts == 2) break;
            if (m.Model is PriorityPrompt p && m.View.IsYourTurn && m.View.Stack.Count == 0
                && m.View.You.Hand.FirstOrDefault(c => c.Name == "Lightning Bolt" && p.CastableCardIds.Contains(c.InstanceId)) is { } bolt)
            {
                casts++;
                await game.SubmitAsync(new CastSpellCommand(bolt.InstanceId, [], null, null) { PlayerId = m.Prompt.PlayerId });
                continue;
            }
            if (m.Model is TargetsPrompt)
            {
                await game.SubmitAsync(new ChooseTargetsCommand([m.View.Others[0].Id]) { PlayerId = m.Prompt.PlayerId });
                continue;
            }
            await game.SubmitAsync(game.Passive(m));
        }

        asked.Should().BeEquivalentTo(["Kor Firewalker", "Dragon's Claw"]);
        answered.Should().Be(4, "the other three triggers of the two Bolts repeat an answer");
        life.Should().Be(24, "each Firewalker gained twice and the Claw never");
    }
}
