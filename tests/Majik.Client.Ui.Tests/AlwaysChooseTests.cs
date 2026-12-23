using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session;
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

    // An online guest can be asked the next question before the last answer's result arrives.
    [Fact]
    public void WhileAnAnswerIsInFlight_TheNextIsHeld_ThenSentOnce()
    {
        var session = new SlowSession();
        var match = new MatchViewModel(session, new Make.Cards());
        var always = new AlwaysChoose();
        always.Remember(Ask("walker"), true);
        var first = (YesNoPrompt)session.Next(match, Ask("walker"));

        always.Answer(match, first).Should().Be(AutoAnswer.Sent);
        var second = (YesNoPrompt)session.Next(match, Ask("walker"));
        always.Answer(match, second).Should().Be(AutoAnswer.Wait);
        session.Sent.Should().ContainSingle();
        match.Log.Should().ContainSingle(l => l.Text.Contains("(always choose)"));

        Settle(session, match);
        always.Answer(match, second).Should().Be(AutoAnswer.Sent);
        always.Answer(match, second); // a refresh while it is in flight
        session.Sent.Should().HaveCount(2);

        // A question that was replaced is never answered.
        Settle(session, match);
        session.Next(match, Ask("claw"));
        always.Answer(match, second).Should().Be(AutoAnswer.Sent);
        session.Sent.Should().HaveCount(2);
    }

    // The result arrives, and the view model applies it (on a later pump when it came from another thread).
    private static void Settle(SlowSession session, MatchViewModel match)
    {
        session.Confirm();
        SpinWait.SpinUntil(() => { match.Pump(); return !match.IsSubmitting; }, TimeSpan.FromSeconds(30)).Should().BeTrue();
    }

    private sealed class SlowSession : IGameSession
    {
        private readonly Queue<SessionMessage> _queue = new();
        private TaskCompletionSource<SubmitResult>? _pending;

        public List<GameCommand> Sent { get; } = [];
        public Guid ViewerId => Make.Me;
        public GameStateDto? GetState() => null;
        public bool TryDequeue(out SessionMessage message) => _queue.TryDequeue(out message!);

        public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default)
        {
            Sent.Add(command);
            _pending = new();
            return _pending.Task;
        }

        public void Confirm() => _pending!.SetResult(SubmitResult.Ok);
        public Task ConcedeAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public PromptModel Next(MatchViewModel match, PromptModel prompt)
        {
            _queue.Enqueue(new PromptMessage(prompt.Raw));
            match.Pump();
            return match.CurrentPrompt!;
        }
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
