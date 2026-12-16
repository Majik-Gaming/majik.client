using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Online;
using Majik.Client.Session.Scripting;
using Majik.Client.Session.Tests.Online;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>
/// #337: the engine publishes every seat's snapshot when one seat gets to decide, after the events
/// that led there. A seat that drained those events first read an older snapshot, and nothing else
/// comes until the decision is made, so it is told to read again. Each test holds the engine between
/// the event and the publication until the other seat has read the older snapshot.
/// </summary>
[Collection(EngineSessionCollection.Name)]
public sealed class SnapshotRefreshTests
{
    private const string Bolt = "Lightning Bolt";

    /// <summary>Holds the engine once, right after every seat was sent the event that matches.</summary>
    private sealed class Gate
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsReached => _reached.Task.IsCompleted;

        public Task Reached => _reached.Task.WaitAsync(SessionProbe.DefaultTimeout);

        public void Release() => _released.TrySetResult();

        public void HoldAt(GameFacade facade, Func<EventDto, bool> match) =>
            facade.SubscribeEnvelopes(e =>
            {
                if (IsReached || !match(e.Public)) return;
                _reached.SetResult();
                _released.Task.WaitAsync(SessionProbe.DefaultTimeout).GetAwaiter().GetResult();
            });
    }

    [Fact]
    public async Task AGuestThatReadTheEventsEarly_GetsTheHostsCastAtTheHostsNextPrompt()
    {
        var cast = new Gate();
        var hooks = new SessionTestHooks(ConfigureFacade: f =>
        {
            PlacedGame.Place(f, Seat.Alice, [(Bolt, ZoneType.Hand), ("Mountain", ZoneType.Battlefield)]);
            cast.HoldAt(f, e => e.Type == "CardMovedEvent" && TwoSeatGame.Name(e) == Bolt);
        }, DeckCards: Seat.Cards([Bolt, "Mountain", .. Enumerable.Repeat("Wastes", 58)], Enumerable.Repeat("Island", 60).ToList()));
        await using var host = GameHost.Start(new GameHostOptions(
            [new SeatOptions("Alice", "Burn"), new SeatOptions("Bob", "Burn")], Seed: 7, MaxTurns: 2, FirstSeat: Seat.Alice), hooks);
        var (link, remote, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        await using var forwarder = link;
        await using var guest = remote;
        var alice = new SessionProbe(host.SessionFor(Seat.Alice));
        var passive = new SimplePromptAnswerer(AnswerPolicy.Passive);

        (await host.SessionFor(Seat.Alice).SubmitAsync(passive.Answer(alice.NextPrompt().Prompt, host.SessionFor(Seat.Alice).GetState()!))).Accepted.Should().BeTrue();
        await Until(() => Take(guest).OfType<PromptMessage>().Any(), "Bob is asked about his opening hand");
        (await guest.SubmitAsync(new MulliganCommand(Keep: true))).Accepted.Should().BeTrue();
        var priority = (PriorityPrompt)PromptClassifier.Classify(alice.NextPrompt().Prompt);
        var bolt = priority.CastableCardIds.Should().ContainSingle().Which;
        (await host.SessionFor(Seat.Alice).SubmitAsync(Intents.Cast(bolt, priority.OptionsFor(bolt).FirstOrDefault()?.Id))).Accepted.Should().BeTrue();

        await cast.Reached;
        try
        {
            await Until(() => Take(guest).OfType<EventMessage>().Any(m => TwoSeatGame.Name(m.Event) == Bolt), "the guest has the event");
            guest.GetState()!.Stack.Should().BeEmpty("the engine has not published the cast yet");
        }
        finally
        {
            cast.Release();
        }

        PromptClassifier.Classify(alice.NextPrompt().Prompt).Should().BeOfType<TargetsPrompt>();
        var told = false;
        await Until(() => (told |= Take(guest).Count > 0) && guest.GetState()!.Stack.Count > 0, "the guest is told to read again while Alice chooses");
        guest.GetState()!.Stack.Should().ContainSingle(s => s.IsBeingCast && s.Description == Bolt, "a spell being cast is on the stack (CR 601.2a)");
        guest.GetState()!.Players.Single(p => p.Id == host.PlayerId(Seat.Alice)).Hand.Cards.Should().OnlyContain(c => c.Name == "(hidden)");
    }

    [Fact]
    public async Task AViewerThatReadTheEventsEarly_GetsABotsPlayWhileTheBotDecides()
    {
        var granted = new Gate();   // the bot receives priority again after its land; nothing is published yet
        var decided = new Gate();   // the first event after that: the bot has made its next decision
        var hooks = new SessionTestHooks(ConfigureFacade: f =>
        {
            decided.HoldAt(f, _ => granted.IsReached);
            granted.HoldAt(f, e => e.Type == "PriorityReceivedEvent" && f.SeatsAsSetUp[Seat.Bob].Zones.Battlefield.GetCards().Any());
        }, DeckCards: Seat.Cards(Enumerable.Repeat("Wastes", 60).ToList(), Enumerable.Repeat("Mountain", 60).ToList()));
        await using var session = LocalGameSession.Start(
            new LocalGameOptions("Scripted human", "Burn", "Burn", 1, MaxTurns: 3, FirstSeat: Seat.Alice), hooks);
        var passive = new SimplePromptAnswerer(AnswerPolicy.Passive);
        ZoneDto BotsBattlefield() => session.GetState()!.Players.Single(p => p.Id != session.ViewerId).Battlefield;

        try
        {
            await Until(() =>
            {
                foreach (var prompt in Take(session).OfType<PromptMessage>())
                    session.SubmitAsync(passive.Answer(prompt.Prompt, session.GetState()!)).Result.Accepted.Should().BeTrue();
                return granted.IsReached;
            }, "the bot played a land on its turn");
            Take(session).OfType<PromptMessage>().Should().BeEmpty();
            BotsBattlefield().Cards.Should().BeEmpty("the engine has not published the land yet");
            granted.Release();
            await decided.Reached;
            Take(session).Should().HaveElementAt(0, SnapshotChangedMessage.Instance, "the viewer is told to read again before the bot decides");
            BotsBattlefield().Cards.Should().ContainSingle(c => c.Name == "Mountain");
        }
        finally
        {
            granted.Release();
            decided.Release();
        }
    }

    private static async Task Until(Func<bool> condition, string because)
    {
        using var limit = new CancellationTokenSource(SessionProbe.DefaultTimeout);
        while (!condition())
        {
            limit.IsCancellationRequested.Should().BeFalse(because);
            await Task.Delay(5);
        }
    }

    private static List<SessionMessage> Take(IGameSession session)
    {
        var taken = new List<SessionMessage>();
        while (session.TryDequeue(out var message)) taken.Add(message);
        return taken;
    }
}
