using System.Reflection;
using System.Text.Json.Serialization;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Tests;

public sealed class PromptCommandCoverageTests
{
    // These commands are secondary actions on an existing prompt. The primary command
    // determines the prompt model. Pass itself identifies PriorityPrompt.
    private static readonly IReadOnlyDictionary<Type, string> SecondaryActions = new Dictionary<Type, string>
    {
        [typeof(PlayLandCommand)] = nameof(PriorityPrompt),
        [typeof(UnlockDoorCommand)] = nameof(PriorityPrompt),
        [typeof(TurnFaceUpCommand)] = nameof(PriorityPrompt),
        [typeof(CastSpellCommand)] = nameof(PriorityPrompt),
        [typeof(ActivateManaAbilityCommand)] = nameof(PriorityPrompt),
        [typeof(ActivateAbilityCommand)] = nameof(PriorityPrompt),
        [typeof(ActivateLoyaltyAbilityCommand)] = nameof(PriorityPrompt),
        [typeof(CancelCastCommand)] = "Back out of a cast at an existing casting prompt",
    };

    [Fact]
    public void EveryWireCommand_HasAPromptModelOrIsASecondaryAction()
    {
        var wire = typeof(GameCommand).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(attribute => attribute.DerivedType).ToArray();
        wire.Should().Contain(SecondaryActions.Keys, "exceptions must still be wire commands");

        var missing = wire.Where(type => !SecondaryActions.ContainsKey(type))
            .Where(type => PromptClassifier.Classify(Sample(type.Name)) is UnknownPrompt)
            .Select(type => type.Name);
        missing.Should().BeEmpty("each new primary wire command needs a prompt model and an on-screen answer");
    }

    private static PromptDto Sample(string kind) => new(Guid.NewGuid(), Guid.NewGuid(), [kind],
        BottomCount: 1,
        ScryView: [],
        SurveilView: [],
        RevealView: new RevealView([], new HashSet<Guid>(), false, "Choose a card"),
        ChoiceView: new ChoiceViewDto("PickOne", 1, 1),
        DamageDivisionView: new DamageDivisionViewDto("Arc Lightning", 3, []),
        CardNameView: new CardNameViewDto("Choose a card name", ["Lightning Bolt"], true, "Pithing Needle"));
}
