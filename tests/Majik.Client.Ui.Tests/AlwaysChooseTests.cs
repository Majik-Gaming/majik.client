using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>"Always choose this": an answer is kept for the ability the engine names, and for no
/// other; it is forgotten when switched off.</summary>
public class AlwaysChooseTests
{
    private static YesNoPrompt Ask(string? key, string card = "Kor Firewalker", string question = "Kor Firewalker: gain 1 life?") =>
        (YesNoPrompt)PromptClassifier.Classify(new PromptDto(Guid.NewGuid(), Make.Me, [nameof(ChooseYesNoCommand)],
            YesNoView: new YesNoViewDto(question, SourceCardName: card, AbilityKey: key)));

    [Theory]
    [InlineData(true, "Gain 1 life")]
    [InlineData(false, "Don't gain")]
    public void TheAnswer_IsGivenAgain_ToTheSameAbilityOnly(bool yes, string words)
    {
        var always = new AlwaysChoose();

        always.Remember(Ask("walker"), yes);

        var answer = always.For(Ask("walker"))!;
        answer.Yes.Should().Be(yes);
        answer.Words.Should().Be(words);
        answer.Question.Should().Be("gain 1 life?");
        answer.LogLine.Should().Be($"Kor Firewalker: answered \"{words}\" for you (always choose)");
        always.For(Ask("another ability")).Should().BeNull();
        always.For(Ask(null)).Should().BeNull();
    }

    [Fact]
    public void APromptWithoutAKey_IsNeverRemembered()
    {
        var always = new AlwaysChoose();

        always.Remember(Ask(null), true);

        always.All.Should().BeEmpty();
    }

    [Fact]
    public void SwitchingOneOff_AsksThatOneAgain()
    {
        var always = new AlwaysChoose();
        always.Remember(Ask("walker"), true);
        always.Remember(Ask("claw", "Dragon's Claw", "Dragon's Claw: gain 1 life?"), false);

        always.Forget("claw");

        always.All.Should().ContainSingle().Which.Key.Should().Be("walker");
        always.For(Ask("claw")).Should().BeNull();
    }
}
