using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Interaction;

namespace Majik.Client.Session.Tests;

/// <summary>A mana row whose cost takes another permanent says which, from the engine's own snapshot and
/// prompt and the printed card.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class OneClickCostInAGameTests
{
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
