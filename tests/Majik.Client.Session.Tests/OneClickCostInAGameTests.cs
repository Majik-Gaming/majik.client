using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Interaction;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>A cast or mana row whose cost takes another permanent says which before paying.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class OneClickCostInAGameTests
{
    [Fact]
    public async Task DeadlyDispute_OneCreatureAndAutomaticPayment_TheFirstClickSpendsNothing()
    {
        await using var game = PlacedGame.Start([
            ("Deadly Dispute", ZoneType.Hand), ("Savannah Lions", ZoneType.Battlefield),
            ("Swamp", ZoneType.Battlefield), ("Swamp", ZoneType.Battlefield),
        ]);
        var turn = game.Next();
        while (turn.Model is not PriorityPrompt)
        {
            await game.SubmitAsync(game.Passive(turn));
            turn = game.Next();
        }
        var card = turn.View.You.Hand.Single(c => c.Name == "Deadly Dispute");
        var rows = CardActions.For((PriorityPrompt)turn.Model, card, null);
        var row = rows.Should().ContainSingle().Which;
        if (CardActions.ActsAtOnce(rows))
        {
            await game.SubmitAsync(row.Command);
            turn = game.Next();
            if (turn.Model is PayManaPrompt { CanAutoPay: true })
            {
                await game.SubmitAsync(Intents.AutoPayMana());
                turn = game.Next();
            }
        }
        turn.View.You.Battlefield.Should().Contain(c => c.Name == "Savannah Lions");
        turn.View.You.Hand.Should().Contain(c => c.InstanceId == card.InstanceId);
        CardActions.ActsAtOnce(rows).Should().BeFalse();
        CastChoice.For((PriorityPrompt)turn.Model, card.InstanceId).Should().BeOfType<CastChoice.Ask>();
        row.Text.Should().ContainEquivalentOf("sacrifice an artifact or creature").And.Contain("Savannah Lions");
    }

    [Theory]
    [InlineData(OneClickPosition.Goblins, OneClickPosition.Prospector, "Sacrifice a Goblin")]
    [InlineData(OneClickPosition.Ship, OneClickPosition.Altar, "Sacrifice a creature")]
    public async Task ASacrificeForManaRow_SaysWhatGoes_AndNeverActsAtOnce(string position, string source, string cost)
    {
        var (started, _) = OneClickPosition.Start(position, 1);
        await using var session = started;
        var fallback = new SimplePromptAnswerer(AnswerPolicy.Passive);
        var stop = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        IReadOnlyList<AbilityMenuRow>? rows = null;

        while (rows == null && DateTime.UtcNow < stop)
        {
            if (!session.TryDequeue(out var message))
            {
                await session.WaitForMessageAsync(TimeSpan.FromMilliseconds(250));
                continue;
            }
            if (message is EndedMessage ended) throw new InvalidOperationException($"the game ended first: {ended.Outcome} {ended.FaultText}");
            if (message is not PromptMessage { Prompt: var prompt }) continue;
            var state = session.GetState()!;
            var model = PromptClassifier.Classify(prompt);
            var view = MatchViewBuilder.Build(state, prompt.PlayerId, model);
            if (model is PriorityPrompt p && view.You.Battlefield.FirstOrDefault(c => c.Name == source) is { } card
                && p.AbilitiesOf(card.InstanceId).Count > 0)
            {
                rows = AbilityMenu.For(p, card, CardInfoService.Shared.Get(source)?.OracleText);
                break;
            }
            var result = await session.SubmitAsync(fallback.Answer(prompt, state));
            if (!result.Accepted) throw new InvalidOperationException(result.RejectionReason);
        }

        rows.Should().NotBeNullOrEmpty();
        rows.Should().OnlyContain(r => r.IsMana && r.Cost == cost && r.SpendsOther);
        AbilityMenu.ActsAtOnce(rows!).Should().BeFalse();
    }
}
