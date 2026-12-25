using System.Diagnostics;
using System.Text.Json;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Tests;

[Collection(EngineSessionCollection.Name)]
public class LocalGameSessionTests
{
    private static LocalGameOptions Options(int seed = 1) =>
        new("Tester", "Burn", "Prowess", seed);

    [Fact]
    public async Task Start_RaisesAMulliganPromptForTheViewer()
    {
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);

        var first = probe.NextPrompt();

        first.Prompt.ExpectedKinds.Should().Contain(nameof(MulliganCommand));
        first.Prompt.PlayerId.Should().Be(session.ViewerId);
    }

    [Fact]
    public async Task GetState_MasksOpponentHand_AndReportsViewer()
    {
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);
        probe.NextPrompt();
        (await session.SubmitAsync(new MulliganCommand(Keep: true))).Accepted.Should().BeTrue();
        probe.NextPrompt(); // by now both opening hands exist

        var state = session.GetState();

        state.Should().NotBeNull();
        state!.YouPlayerId.Should().Be(session.ViewerId);
        var me = state.Players.Single(p => p.Id == session.ViewerId);
        var opponent = state.Players.Single(p => p.Id != session.ViewerId);
        me.Hand.Cards.Should().NotBeEmpty()
            .And.OnlyContain(c => c.InstanceId != Guid.Empty && c.Name != "(hidden)");
        opponent.Hand.Cards.Should().NotBeEmpty()
            .And.OnlyContain(c => c.InstanceId == Guid.Empty && c.Name == "(hidden)");
    }

    [Fact]
    public async Task EngineRunsOffTheCallingThread()
    {
        var callbackThreads = new System.Collections.Concurrent.ConcurrentBag<int>();
        var caller = Environment.CurrentManagedThreadId;

        var sw = Stopwatch.StartNew();
        var session = LocalGameSession.Start(Options(),
            new SessionTestHooks(OnEngineCallback: () => callbackThreads.Add(Environment.CurrentManagedThreadId)));
        sw.Stop();
        try
        {
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));

            // Stay on the calling thread (blocking) until the first prompt, so a callback that
            // ran here would have been recorded with this thread's id.
            new SessionProbe(session).NextPrompt();
            Environment.CurrentManagedThreadId.Should().Be(caller);

            callbackThreads.Should().NotBeEmpty();
            callbackThreads.Should().NotContain(caller);
        }
        finally
        {
            await session.DisposeAsync();
        }
    }

    [Fact]
    public async Task Submit_WrongCommandType_IsRejectedNotThrown()
    {
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);
        probe.NextPrompt().Prompt.ExpectedKinds.Should().Contain(nameof(MulliganCommand));

        var rejected = await session.SubmitAsync(new PassPriorityCommand());

        rejected.Accepted.Should().BeFalse();
        rejected.RejectionReason.Should().NotBeNullOrWhiteSpace();

        // The same prompt is still answerable.
        var accepted = await session.SubmitAsync(new MulliganCommand(Keep: true));
        accepted.Accepted.Should().BeTrue();
        probe.NextPrompt().Should().NotBeNull();
    }

    [Fact]
    public async Task Submit_InvalidAnswer_IsRejected_AndTheSamePromptStaysPending()
    {
        // These refusals (a wrong bottom count, an unknown instance id) used to clear the
        // engine's pending prompt first and wedge the game; the engine now validates before it
        // retires the prompt, so the session simply reports the refusal.
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);
        probe.NextPrompt().Prompt.ExpectedKinds.Should().Contain(nameof(MulliganCommand));
        (await session.SubmitAsync(new MulliganCommand(Keep: false))).Accepted.Should().BeTrue();
        probe.NextPrompt().Prompt.ExpectedKinds.Should().Contain(nameof(MulliganCommand));
        (await session.SubmitAsync(new MulliganCommand(Keep: true))).Accepted.Should().BeTrue();
        var bottom = probe.NextPrompt().Prompt;
        bottom.ExpectedKinds.Should().Contain(nameof(ChooseCardsToBottomCommand));
        bottom.BottomCount.Should().Be(1);

        var wrongCount = await session.SubmitAsync(new ChooseCardsToBottomCommand([]));
        var unknownId = await session.SubmitAsync(new ChooseCardsToBottomCommand([Guid.NewGuid()]));

        wrongCount.Accepted.Should().BeFalse();
        wrongCount.RejectionReason.Should().NotBeNullOrWhiteSpace();
        unknownId.Accepted.Should().BeFalse();
        unknownId.RejectionReason.Should().NotBeNullOrWhiteSpace();
        // No new prompt and no end: the same prompt is still the one to answer.
        FluentActions.Invoking(() => probe.WaitFor<SessionMessage>(m => m is PromptMessage or EndedMessage, TimeSpan.FromSeconds(1)))
            .Should().Throw<TimeoutException>();

        var card = session.GetState()!.Players.Single(p => p.Id == session.ViewerId).Hand.Cards[0];
        (await session.SubmitAsync(new ChooseCardsToBottomCommand([card.InstanceId]))).Accepted.Should().BeTrue();
        probe.NextPrompt().Prompt.ExpectedKinds.Should().NotContain(nameof(ChooseCardsToBottomCommand));
    }

    [Fact]
    public async Task GetState_FromTheTestThread_MatchesTheBoardAtEachPrompt()
    {
        // Off the engine thread GetState returns the snapshot the engine published before the
        // prompt, so it is exact at a prompt: the hand holds every card a priority prompt offers.
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);
        var checkedPrompts = 0;
        for (var i = 0; i < 15; i++)
        {
            var prompt = probe.NextPrompt().Prompt;
            var state = session.GetState()!;
            if (prompt.LegalActions is { } legal)
            {
                checkedPrompts++;
                var hand = state.Players.Single(p => p.Id == session.ViewerId).Hand.Cards.Select(c => c.InstanceId).ToHashSet();
                legal.PlayableLandIds.Concat(legal.CastableCardIds).Should().BeSubsetOf(hand);
            }
            (await session.SubmitAsync(new Scripting.SimplePromptAnswerer().Answer(prompt, state))).Accepted.Should().BeTrue();
        }
        checkedPrompts.Should().BePositive();
    }

    [Fact]
    public async Task Submit_AfterDispose_IsRejected()
    {
        var session = LocalGameSession.Start(Options());
        new SessionProbe(session).NextPrompt();
        await session.DisposeAsync();

        var result = await session.SubmitAsync(new MulliganCommand(Keep: true));

        result.Accepted.Should().BeFalse();
        result.RejectionReason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Dispose_WithPromptPending_EndsEngineTask_AndASecondGameCanStart()
    {
        var first = LocalGameSession.Start(Options(seed: 1));
        new SessionProbe(first).NextPrompt();

        await first.DisposeAsync();

        first.EngineTask.IsCompleted.Should().BeTrue();

        await using var second = LocalGameSession.Start(Options(seed: 2));
        var prompt = new SessionProbe(second).NextPrompt();
        prompt.Prompt.ExpectedKinds.Should().Contain(nameof(MulliganCommand));
        second.ViewerId.Should().NotBe(first.ViewerId);
    }

    [Fact]
    public async Task EngineFault_SurfacesAsEndedFaulted()
    {
        var unobserved = new List<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e) { lock (unobserved) unobserved.Add(e.Exception); }
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            var thrown = 0;
            await using var session = LocalGameSession.Start(Options(), new SessionTestHooks(
                ConfigureFacade: facade => facade.SubscribeEnvelopes(_ =>
                {
                    if (Interlocked.Exchange(ref thrown, 1) == 0)
                        throw new InvalidOperationException("boom from a test subscriber");
                })));
            var probe = new SessionProbe(session);

            var ended = probe.WaitFor<EndedMessage>();

            ended.Outcome.Should().Be(GameOutcome.Faulted);
            ended.FaultText.Should().Contain("boom from a test subscriber");

            // Nothing after Ended.
            probe.Drain();
            probe.Seen.Last().Should().BeOfType<EndedMessage>();

            await session.DisposeAsync();
            session.EngineTask.IsCompleted.Should().BeTrue();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            lock (unobserved) unobserved.Should().BeEmpty();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public async Task Concede_EndsTheGameAsLost()
    {
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);
        probe.NextPrompt();

        await session.ConcedeAsync();

        var ended = probe.WaitFor<EndedMessage>(timeout: TimeSpan.FromSeconds(10));
        ended.Outcome.Should().Be(GameOutcome.Lost);
        ended.WinnerId.Should().NotBeNull().And.NotBe(session.ViewerId);
        ended.FaultText.Should().BeNull();
        await session.EngineTask.WaitAsync(TimeSpan.FromSeconds(10));
        (await session.SubmitAsync(new MulliganCommand(Keep: true))).Accepted.Should().BeFalse();
        AssertConcededBy(session, probe);
    }

    [Fact]
    public async Task Concede_DuringBotTurn()
    {
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);
        var answerer = new Scripting.SimplePromptAnswerer();

        // Play until a prompt on the bot's turn, answer it, and concede while the bot acts.
        for (var i = 0; ; i++)
        {
            i.Should().BeLessThan(500, "the bot should have taken a turn by now");
            var prompt = probe.NextPrompt().Prompt;
            var state = session.GetState()!;
            (await session.SubmitAsync(answerer.Answer(prompt, state))).Accepted.Should().BeTrue();
            if (state.ActivePlayerId != session.ViewerId && state.TurnNumber > 0) break;
        }
        await session.ConcedeAsync();

        var ended = probe.WaitFor<EndedMessage>(timeout: TimeSpan.FromSeconds(10));
        ended.Outcome.Should().Be(GameOutcome.Lost);
        ended.WinnerId.Should().NotBeNull().And.NotBe(session.ViewerId);
        await session.EngineTask.WaitAsync(TimeSpan.FromSeconds(10));
        AssertConcededBy(session, probe);
    }

    [Fact]
    public async Task Concede_Twice_IsANoOp()
    {
        await using var session = LocalGameSession.Start(Options());
        var probe = new SessionProbe(session);
        probe.NextPrompt();

        await session.ConcedeAsync();
        await session.ConcedeAsync();

        probe.WaitFor<EndedMessage>(timeout: TimeSpan.FromSeconds(10)).Outcome.Should().Be(GameOutcome.Lost);
        AssertConcededBy(session, probe);
    }

    /// <summary>The final state marks the viewer as lost (CR 104.3a) and the session reported one result.</summary>
    private static void AssertConcededBy(LocalGameSession session, SessionProbe probe)
    {
        probe.Drain();
        probe.Seen.OfType<EndedMessage>().Should().ContainSingle();
        session.GetState()!.Players.Single(p => p.Id == session.ViewerId).HasLost.Should().BeTrue();
    }

    [Fact]
    public async Task DefaultBotSeat_UsesTheHeuristicPolicy_AndNeverSearches()
    {
        Options().BotPolicy.Should().Be(BotPolicy.Heuristic);
        await using var session = LocalGameSession.Start(Options());

        var bot = session.Host.BotOn(Seat.Bob);
        bot.Should().NotBeNull();
        session.Host.BotOn(Seat.Alice).Should().BeNull();
        GameHost.BotConfigFor("Prowess", 1, BotPolicy.Heuristic).Strategy.Should().Be("heuristic");
        // BotPlayerAgent maps Strategy to its implementation; "heuristic" installs
        // Majik.Bot.Heuristic.HeuristicStrategy, which has no search. Read it through the agent's
        // internal test seam so a change of mapping fails here.
        var installed = typeof(Majik.Bot.BotPlayerAgent)
            .GetProperty("InstalledStrategy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(bot)!;
        installed.GetType().FullName.Should().Be("Majik.Bot.Heuristic.HeuristicStrategy");
        installed.GetType().Namespace.Should().NotContain("Search");
    }

    [Fact]
    public async Task Events_AreViewerMasked_AndSeqIsIncreasing()
    {
        // The bot's turn 2 has what the engine masks per viewer: it draws a card (the human goes
        // first, CR 103.8a) and its only land is a surveil land (CR 701.25a).
        var envelopes = new System.Collections.Concurrent.ConcurrentQueue<EventEnvelope>();
        Guid opponentId = Guid.Empty;
        await using var session = LocalGameSession.Start(
            new LocalGameOptions("Tester", "Burn", "Burn", 1, MaxTurns: 2, FirstSeat: Seat.Alice),
            new SessionTestHooks(ConfigureFacade: f =>
            {
                opponentId = f.SeatsAsSetUp[Seat.Bob].Id;
                f.SubscribeEnvelopes(envelopes.Enqueue);
            },
            DeckCards: Seat.Cards(Enumerable.Repeat("Wastes", 60).ToList(), Enumerable.Repeat("Meticulous Archive", 60).ToList())));
        var probe = new SessionProbe(session);
        await PlayPassivelyToEndAsync(session, probe);

        var events = probe.Seen.OfType<EventMessage>().Select(e => e.Event).ToList();
        events.Should().NotBeEmpty();
        events.Select(e => e.Seq).Should().BeInAscendingOrder()
            .And.OnlyHaveUniqueItems()
            .And.OnlyContain(s => s > 0);

        var delivered = events.ToDictionary(e => e.Seq);
        var landPlay = envelopes.Single(e =>
            e.Public.Type == "CardMovedEvent"
            && Prop(e.Public.Payload, "ownerId")?.GetGuid() == opponentId
            && Prop(e.Public.Payload, "from")?.GetString() == "Hand"
            && Prop(e.Public.Payload, "to")?.GetString() == "Battlefield");
        AssertLandPlayVisibility(landPlay, delivered[landPlay.Public.Seq], session.ViewerId, opponentId);

        var maskedDraws = 0;
        var maskedSurveils = 0;
        foreach (var envelope in envelopes.Where(e => e.PerPlayer != null && e.Public.Seq != landPlay.Public.Seq))
        {
            // The session hands the viewer its own variant, never the full-reveal one.
            delivered.Should().ContainKey(envelope.Public.Seq);
            var mine = delivered[envelope.Public.Seq];
            mine.Payload.GetRawText().Should().Be(envelope.PerPlayer![session.ViewerId].Payload.GetRawText());

            if (Prop(envelope.Public.Payload, "ownerId")?.GetGuid() != opponentId
                && Prop(envelope.Public.Payload, "playerId")?.GetGuid() != opponentId) continue;
            // A surveil lists the cards kept on top: the viewer gets the count only.
            Prop(mine.Payload, "toTop").Should().BeNull();
            if (envelope.Public.Type.Contains("Surveil", StringComparison.Ordinal)) maskedSurveils++;
            // The events about one card mask it with a flag; others drop their card lists.
            if (Prop(envelope.Public.Payload, "cardName") == null && Prop(envelope.Public.Payload, "cardId") == null) continue;
            if (envelope.Public.Type == "CardRevealedEvent")
            {
                // A private look (the surveil's, CR 701.25a) keeps its documented placeholder
                // (CardRevealedPayload): an empty id and "(hidden)", never the card.
                Prop(mine.Payload, "cardName")!.Value.GetString().Should().Be("(hidden)");
                Prop(mine.Payload, "cardId")!.Value.GetGuid().Should().Be(Guid.Empty);
            }
            else
            {
                Prop(mine.Payload, "cardName").Should().BeNull();
                Prop(mine.Payload, "cardId").Should().BeNull();
            }
            Prop(mine.Payload, "hidden")!.Value.GetBoolean().Should().BeTrue();
            if (envelope.Public.Type == "CardDrawnEvent") maskedDraws++;
        }

        maskedDraws.Should().BePositive("the bot's draw is a hidden card");
        maskedSurveils.Should().BePositive("the bot's surveil is of hidden cards");
    }

    private static void AssertLandPlayVisibility(EventEnvelope landPlay, EventDto delivered, Guid viewerId, Guid ownerId)
    {
        // CR 305.1 and 400.2: the land is public on arrival. CR 402.3: its hand endpoint is private.
        const string landName = "Meticulous Archive";
        var viewed = delivered.Payload;
        Prop(viewed, "cardName")!.Value.GetString().Should().Be(landName);
        var publicLandId = Prop(viewed, "cardId")!.Value.GetGuid();
        publicLandId.Should().NotBeEmpty();
        Prop(viewed, "departure").Should().BeNull();

        // Engine main before face projection sends a single payload without endpoint snapshots.
        if (typeof(CardMovedPayload).GetProperty("Arrival") is null)
        {
            viewed.GetRawText().Should().Be(landPlay.Public.Payload.GetRawText());
            return;
        }

        var views = landPlay.PerPlayer!;
        viewed.GetRawText().Should().Be(views[viewerId].Payload.GetRawText());
        var viewerArrival = Prop(viewed, "arrival")!.Value;
        var ownerArrival = Prop(views[ownerId].Payload, "arrival")!.Value;
        var ownerDeparture = Prop(views[ownerId].Payload, "departure")!.Value;
        foreach (var arrival in new[] { viewerArrival, ownerArrival })
        {
            Prop(arrival, "zone")!.Value.GetString().Should().Be("Battlefield");
            Prop(arrival, "name")!.Value.GetString().Should().Be(landName);
            Prop(arrival, "instanceId")!.Value.GetGuid().Should().Be(publicLandId);
        }
        Prop(ownerDeparture, "zone")!.Value.GetString().Should().Be("Hand");
        Prop(ownerDeparture, "name")!.Value.GetString().Should().Be(landName);
        Prop(ownerDeparture, "instanceId")!.Value.GetGuid().Should().NotBeEmpty();
    }

    /// <summary>Keep, pass, no attackers, no blockers, until the game ends.</summary>
    private static async Task PlayPassivelyToEndAsync(IGameSession session, SessionProbe probe)
    {
        for (var i = 0; i < 5000; i++)
        {
            var message = probe.WaitFor<SessionMessage>(m => m is PromptMessage or EndedMessage);
            if (message is EndedMessage ended)
            {
                ended.Outcome.Should().NotBe(GameOutcome.Faulted, ended.FaultText);
                return;
            }
            var prompt = ((PromptMessage)message).Prompt;
            var kinds = prompt.ExpectedKinds;
            GameCommand answer = kinds switch
            {
                _ when kinds.Contains(nameof(MulliganCommand)) => new MulliganCommand(Keep: true),
                _ when kinds.Contains(nameof(PassPriorityCommand)) => new PassPriorityCommand(),
                _ when kinds.Contains(nameof(DeclareAttackersCommand)) => new DeclareAttackersCommand([]),
                _ when kinds.Contains(nameof(DeclareBlockersCommand)) => new DeclareBlockersCommand([]),
                // CR 514.1 (engine #3714): over seven cards at cleanup, discard the first ones offered.
                _ when kinds.Contains(nameof(ChoiceCommand)) && prompt.ChoiceView is { } view
                    => new ChoiceCommand(view.Kind, (prompt.ChoiceOptions ?? []).Take(view.Min).Select(o => o.Id).ToList()),
                _ => throw new InvalidOperationException($"Unexpected prompt {string.Join("/", kinds)}"),
            };
            var result = await session.SubmitAsync(answer);
            result.Accepted.Should().BeTrue(result.RejectionReason);
        }
        throw new InvalidOperationException("Game did not end within 5000 prompts.");
    }
    private static JsonElement? Prop(JsonElement payload, string name)
    {
        if (payload.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in payload.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
                && p.Value.ValueKind != JsonValueKind.Null)
                return p.Value;
        return null;
    }
}
