using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Online;
using Majik.Client.Session.Online.Transport;
using Majik.Client.Session.Scripting;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Game;

namespace Majik.Client.Session.Tests.Online;

/// <summary>
/// #340: a hosted online game runs on the engine's private game randomness, which stays on the
/// host, and the friend receives only what their seat may see (CR 401.2).
/// </summary>
[Collection(EngineSessionCollection.Name)]
public sealed class PrivateOnlineGameTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static GameHostOptions Table(int? seed = null) =>
        new([new SeatOptions("Brett", "Burn"), new SeatOptions("Sam", "Yawg")], seed) { Format = MatchFormat.Modern };

    /// <summary>A hosted game over the in-memory link, with the host's facade in hand.</summary>
    private sealed class Table2 : IAsyncDisposable
    {
        public required OnlineHost Host { get; init; }
        public required RemoteGameSession Guest { get; init; }
        public required HostedGame Game { get; init; }
        public required GameFacade Facade { get; init; }
        public required TappedHost Tap { get; init; }
        public required Func<IGuestTransport> NewGuest { get; init; }
        public required ConcurrentQueue<string> Diagnostics { get; init; }
        public required CuttableGuest Link { get; init; }

        public static async Task<Table2> OpenAsync(
            Action? onEvent = null, Func<Func<GameSetup>, GameFacade>? createPrivate = null,
            IReadOnlyList<string>? hostCards = null)
        {
            var (loopback, newGuest) = LoopbackTransport.Create();
            var tap = new TappedHost(loopback);
            var diagnostics = new ConcurrentQueue<string>();
            GameFacade? facade = null;
            var host = OnlineHost.Start(new HostSettings("Brett", "Burn")
            {
                Diagnostics = diagnostics.Enqueue,
                Hooks = new SessionTestHooks(ConfigureFacade: f =>
                {
                    facade = f;
                    f.SubscribeEnvelopes(_ => onEvent?.Invoke()); // a test's way to fail the engine
                }, DeckCards: Seat.Cards(hostCards), CreatePrivate: createPrivate),
            }, tap);
            var link = new CuttableGuest(newGuest());
            var guest = await OnlineGuest.JoinAsync(link, host.Code, "Sam", "Yawg").WaitAsync(Wait);
            var game = await host.GameStarted.WaitAsync(Wait);
            return new Table2
            {
                Host = host, Guest = guest, Game = game, Facade = facade!, Tap = tap, NewGuest = newGuest,
                Diagnostics = diagnostics, Link = link,
            };
        }

        public async ValueTask DisposeAsync()
        {
            await Guest.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    // Who is asked first is the private game's own draw, so a test takes whichever seat is.
    private static async Task<(IGameSession Seat, PromptDto Prompt)> NextPromptAsync(params IGameSession[] seats)
    {
        var until = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < until)
        {
            foreach (var session in seats)
                while (session.TryDequeue(out var message))
                {
                    if (message is PromptMessage p) return (session, p.Prompt);
                    if (message is EndedMessage x) throw new InvalidOperationException($"The game ended: {x.FaultText}");
                }
            await Task.Delay(2);
        }
        throw new TimeoutException("No prompt.");
    }

    private static async Task SubmitAsync(IGameSession session, GameCommand command)
    {
        var result = await session.SubmitAsync(command).WaitAsync(Wait);
        result.Accepted.Should().BeTrue(result.RejectionReason);
    }

    private static Task AnswerAsync(IGameSession session, PromptDto prompt, AnswerPolicy policy = AnswerPolicy.Passive) =>
        SubmitAsync(session, new SimplePromptAnswerer(policy).Answer(prompt, session.GetState()!));

    // Both seats keep their first hand, in the order they are asked (CR 103.5).
    private static async Task KeepBothHandsAsync(IGameSession a, IGameSession b)
    {
        for (var i = 0; i < 2; i++)
        {
            var (seat, prompt) = await NextPromptAsync(a, b);
            await AnswerAsync(seat, prompt);
        }
    }

    [Fact]
    public async Task AHostedGame_IsPrivate_AndItsSaveRestoresFromTheSameSetup()
    {
        await using var t = await Table2.OpenAsync();
        await KeepBothHandsAsync(t.Game.HostSession, t.Guest);
        await Eventually.True(() => t.Facade.SaveSnapshot().Log.Count == 2, "both hands are in the log");

        var save = t.Facade.SaveSnapshot();
        PrivateGameProbe.Mode(save).Should().Be("private");
        PrivateGameProbe.Root(save).Should().NotBeNullOrEmpty();

        // A host that restarts restores from the save and the same setup factory: the same ids and
        // the same libraries, nothing drawn again. Sideboards are part of that setup.
        using var restored = await GameFacade.FromSnapshot(save,
            () => GameHost.NewSetup(Table(), new SessionTestHooks()));
        PrivateGameProbe.Libraries(restored).Should().Equal(PrivateGameProbe.Libraries(t.Facade));
        foreach (var (index, deck) in new[] { (Seat.Alice, "Burn"), (Seat.Bob, "Yawg") })
        {
            var original = t.Facade.SeatsAsSetUp[index].Zones.Sideboard.GetCards();
            original.Select(c => c.Name).Should().NotBeEmpty().And.Equal(BuiltInDecks.GetSideboardNames(deck));
            restored.SeatsAsSetUp[index].Zones.Sideboard.GetCards().Select(c => (c.InstanceId, c.Name))
                .Should().Equal(original.Select(c => (c.InstanceId, c.Name)));
        }
        restored.SeatsAsSetUp.Select(p => p.Id).Should().Equal(t.Facade.SeatsAsSetUp.Select(p => p.Id));
        PrivateGameProbe.Root(restored.SaveSnapshot()).Should().Be(PrivateGameProbe.Root(save), "a restore never reseeds");
    }

    [Fact]
    public async Task EveryNewHostedGame_GetsAFreshContext()
    {
        await using var first = await Table2.OpenAsync();
        await NextPromptAsync(first.Game.HostSession, first.Guest);
        await using var second = await Table2.OpenAsync();
        await NextPromptAsync(second.Game.HostSession, second.Guest);

        PrivateGameProbe.Root(first.Facade.SaveSnapshot())
            .Should().NotBe(PrivateGameProbe.Root(second.Facade.SaveSnapshot()));
        PrivateGameProbe.Libraries(first.Facade).Select(c => c.Name)
            .Should().NotEqual(PrivateGameProbe.Libraries(second.Facade).Select(c => c.Name));
        PrivateGameProbe.Libraries(first.Facade).Select(c => c.Id)
            .Should().NotIntersectWith(PrivateGameProbe.Libraries(second.Facade).Select(c => c.Id));
    }

    // The engine does not save a game built with a test ID key, so "resume" here is the guest's.
    [Fact]
    public async Task GamesThatDifferOnlyInTheIdKey_DealTheSameCards_UnderDifferentIds()
    {
        await using var one = await Table2.OpenAsync(createPrivate: PrivateGameProbe.FixedKeys(root: 7, idKey: 1));
        await using var two = await Table2.OpenAsync(createPrivate: PrivateGameProbe.FixedKeys(root: 7, idKey: 2));

        static async Task<(Guid Viewer, List<CardSnapshotDto> Hand)> AnswerNextAsync(Table2 t)
        {
            var (session, prompt) = await NextPromptAsync(t.Game.HostSession, t.Guest);
            var hand = session.GetState()!.Players.Single(p => p.Id == session.ViewerId).Hand.Cards.ToList();
            await AnswerAsync(session, prompt);
            return (session.ViewerId, hand);
        }

        static void SameCardsUnderOtherIds(IReadOnlyList<CardSnapshotDto> a, IReadOnlyList<CardSnapshotDto> b)
        {
            a.Select(c => c.Name).Should().HaveCountGreaterThanOrEqualTo(7).And.Equal(b.Select(c => c.Name));
            a.Select(c => c.InstanceId).Should().NotIntersectWith(b.Select(c => c.InstanceId));
        }

        static async Task ResumeAsync(Table2 t)
        {
            await t.Link.CutCurrent();
            await Eventually.True(() => t.Link.Opened >= 2 && t.Guest.State == ConnectionState.Connected, "the guest resumed");
            await Eventually.True(() => Frames(t.Tap, "resumed").Any(), "the host answered the resume");
        }

        static List<CardSnapshotDto> GuestHand(Table2 t) =>
            t.Guest.GetState()!.Players.Single(p => p.Id == t.Guest.ViewerId).Hand.Cards.ToList();

        // Each seat keeps its hand: the same seat is asked, and answers, in both games.
        for (var i = 0; i < 2; i++)
        {
            var a = await AnswerNextAsync(one);
            var b = await AnswerNextAsync(two);
            (a.Viewer == one.Guest.ViewerId).Should().Be(b.Viewer == two.Guest.ViewerId);
            SameCardsUnderOtherIds(a.Hand, b.Hand);
        }

        await ResumeAsync(one);
        await ResumeAsync(two);
        SameCardsUnderOtherIds(GuestHand(one), GuestHand(two));
        foreach (var (table, key) in new[] { (one, (byte)1), (two, (byte)2) })
        {
            var frames = string.Join('\n', table.Tap.Frames.Select(Encoding.UTF8.GetString));
            AssertSecretAbsent(frames, Enumerable.Repeat(key, 32).ToArray());
            AssertSecretAbsent(frames, Enumerable.Repeat((byte)7, 32).ToArray());
        }

        // Both games go on, over the same hidden order.
        await AnswerNextAsync(one);
        await AnswerNextAsync(two);
        PrivateGameProbe.Libraries(one.Facade).Select(c => c.Name)
            .Should().Equal(PrivateGameProbe.Libraries(two.Facade).Select(c => c.Name));
    }

    [Fact]
    public async Task AGuestAwayAtTheEnd_GetsOnlyItsOwnViewInTheBacklog()
    {
        const string hiddenName = "Grizzly Bears";
        await using var t = await Table2.OpenAsync(hostCards: Enumerable.Repeat(hiddenName, 60).ToArray());
        await NextPromptAsync(t.Game.HostSession, t.Guest);
        await Eventually.True(() => t.Guest.GetState() != null);
        var root = PrivateGameProbe.Root(t.Facade.SaveSnapshot())!;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        t.Link.ResumeGate = gate.Task;
        await t.Link.CutCurrent();
        var forwarder = t.Host.ForwarderForTest!;
        try
        {
            await Eventually.True(() => forwarder.State == ConnectionState.Reconnecting);
            await t.Game.HostSession.ConcedeAsync().WaitAsync(Wait);
            await forwarder.Completion.WaitAsync(Wait);
        }
        finally { gate.TrySetResult(); }
        await Eventually.True(() => t.Guest.State == ConnectionState.Ended);

        var frames = t.Tap.Frames.Select(f => WireJson.Deserialize(f)).ToList();
        var resumed = frames.OfType<Resumed>().Single();
        var replay = frames.SkipWhile(f => f != resumed).OfType<Batch>().Single();
        replay.Seq.Should().BeLessThan(resumed.NextSeq);
        replay.Messages.OfType<WireEnded>().Single().Outcome.Should().Be(GameOutcome.Won);
        replay.State.Should().NotBeNull();
        foreach (var batch in frames.OfType<Batch>())
        {
            foreach (var prompt in batch.Messages.OfType<WirePrompt>())
                prompt.Prompt.PlayerId.Should().Be(t.Guest.ViewerId);
            if (batch.State is not { } state) continue;
            var hidden = state.Players.SelectMany(p => p.Library.Cards)
                .Concat(state.Players.Single(p => p.Id != t.Guest.ViewerId).Hand.Cards).ToArray();
            hidden.Should().NotBeEmpty().And.OnlyContain(c => c.InstanceId == Guid.Empty && c.Name == "(hidden)");
            // Identical placeholders within a zone reveal neither order nor card-dependent lengths.
            foreach (var zone in hidden.GroupBy(c => (c.OwnerId, c.Zone)))
                zone.Select(c => JsonSerializer.Serialize(c, WireJson.Options)).Distinct().Should().ContainSingle();
        }
        var wire = string.Join('\n', t.Tap.Frames.Select(Encoding.UTF8.GetString));
        AssertSecretAbsent(wire, Convert.FromBase64String(root));
        wire.Should().NotContain(hiddenName);
        foreach (var id in PrivateGameProbe.Libraries(t.Facade).Select(c => c.Id)
                     .Concat(t.Facade.SeatsAsSetUp[0].Zones.Hand.GetCards().Select(c => c.InstanceId)))
            wire.Should().NotContain(id.ToString());
    }

    [Fact]
    public async Task APrivateGame_KeepsAChosenFirstSeat()
    {
        foreach (var chosen in new[] { Seat.Alice, Seat.Bob })
        {
            GameFacade? facade = null;
            await using var host = GameHost.Start(Table() with { FirstSeat = chosen },
                new SessionTestHooks(ConfigureFacade: f => facade = f));
            var (first, _) = await NextPromptAsync(host.SessionFor(Seat.Alice), host.SessionFor(Seat.Bob));
            first.ViewerId.Should().Be(host.PlayerId(chosen), "the starting player mulligans first (CR 103.5)");
            facade!.SaveSnapshot().StartingSeat.Should().Be(chosen);
        }
    }

    [Fact]
    public async Task ASeededGame_StaysSeeded_AndDealsTheSameCardsAgain()
    {
        async Task<List<string>> DealAsync()
        {
            GameFacade? facade = null;
            await using var host = GameHost.Start(Table(seed: 11), new SessionTestHooks(ConfigureFacade: f => facade = f));
            await NextPromptAsync(host.SessionFor(Seat.Alice), host.SessionFor(Seat.Bob));
            PrivateGameProbe.Mode(facade!.SaveSnapshot()).Should().Be("seeded");
            return PrivateGameProbe.Libraries(facade).Select(c => c.Name).ToList();
        }

        (await DealAsync()).Should().Equal(await DealAsync());
    }

    [Fact]
    public void APrivateGame_SeatsNoBot()
    {
        var options = new GameHostOptions(
            [new SeatOptions("Brett", "Burn"), new SeatOptions("Bot", "Burn", SeatController.Bot)], Seed: null);
        FluentActions.Invoking(() => GameHost.Start(options)).Should().Throw<ArgumentException>()
            .WithMessage("*seed*");
    }

    [Fact]
    public async Task NoFrameToTheGuest_CarriesAKey_TheSave_HostOptions_OrExceptionText()
    {
        const string marker = "marker-9c1d-internal-detail";
        var fail = false;
        await using var t = await Table2.OpenAsync(() =>
        {
            if (Volatile.Read(ref fail)) throw new InvalidOperationException(marker);
        });
        var host = t.Game.HostSession;
        await Eventually.True(() => t.Guest.GetState() != null, "the private game has started");
        var save = t.Facade.SaveSnapshot();

        // A wrong code and a stolen resume token are both refused.
        await FluentActions.Awaiting(() => OnlineGuest.JoinAsync(t.NewGuest(), "000000", "Eve", "Burn").WaitAsync(Wait))
            .Should().ThrowAsync<OnlineRefusedException>();
        var thief = new Connection(await t.NewGuest().ConnectAsync(default), TimeProvider.System, guardFloods: false);
        var inbox = thief.StartInbox();
        await FluentActions.Awaiting(() => Handshake.OpenAsync(thief, inbox, new Resume("not-the-token", 0), TimeProvider.System, default))
            .Should().ThrowAsync<OnlineRefusedException>();

        // A refused answer: the engine's words stay on the host.
        var refused = await t.Guest.SubmitAsync(new ChooseXCommand(1)).WaitAsync(Wait);
        refused.Accepted.Should().BeFalse();
        refused.RejectionReason.Should().Be(GuestText.Refused);
        t.Diagnostics.Should().Contain(line => line.Contains(nameof(ChooseXCommand))
            && (line.Contains("Engine expected") || line.Contains("pending prompt")), "the host keeps the engine's reason");

        // Play. After the guest's first answer the link drops and the guest resumes.
        // An engine failure then ends the game for both seats.
        var alice = TwoSeatGame.PlaySeatAsync(host, new SimplePromptAnswerer(AnswerPolicy.Passive), silenceLimit: Wait);
        var bob = await TwoSeatGame.PlaySeatAsync(t.Guest, new SimplePromptAnswerer(AnswerPolicy.Passive), silenceLimit: Wait,
            afterAnswer: async n =>
            {
                if (n != 1) return;
                await t.Link.CutCurrent();
                await Eventually.True(() => t.Link.Opened >= 2 && t.Guest.State == ConnectionState.Connected, "the guest resumed");
                await Eventually.True(() => Frames(t.Tap, "resumed").Any(), "the host answered the resume");
                PrivateGameProbe.Root(t.Facade.SaveSnapshot()).Should().Be(PrivateGameProbe.Root(save));
                Volatile.Write(ref fail, true);
            });
        bob.Ended!.FaultText.Should().Be(GuestText.Fault);
        (await alice).Ended!.FaultText.Should().Be(GuestText.Fault);
        await Eventually.True(() => Frames(t.Tap, "bye").Any(), "the host said goodbye");

        var frames = t.Tap.Frames.Select(Encoding.UTF8.GetString).ToList();
        foreach (var type in new[] { "welcome", "refused", "batch", "result", "resumed", "bye" })
            Frames(t.Tap, type).Should().NotBeEmpty($"the run must send a {type}");
        foreach (var type in new[] { "prompt", "event", "ended" })
            frames.Should().Contain(f => f.Contains($"\"$type\":\"{type}\""), $"the run must send a {type}");

        var root = PrivateGameProbe.Root(save)!;
        var all = string.Join('\n', frames);
        AssertSecretAbsent(all, Convert.FromBase64String(root));
        all.Should().NotContain(marker).And.NotContain("Engine expected").And.NotContain("pending prompt").And.NotContain("Exception").And.NotContain("   at ");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var frame in t.Tap.Frames) Collect(JsonDocument.Parse(frame).RootElement, names);
        names.Should().NotContain(["seed", "testSeed", "root", "idKey", "replay", "setup", "rng", "randomness", "maxTurns", "autoPass",
            "botPolicy", "firstSeat", "engineBuildId", "log", "diagnostics", "hostOptions", "save", "snapshot"]);
    }

    [Fact]
    public async Task AnOnlineExport_ContainsTheSeatsLogWithoutDiagnosticTextOrReplayInputs()
    {
        const string marker = "marker-51be-log-detail (CR 601.2).";
        var fail = false;
        await using var t = await Table2.OpenAsync(() =>
        {
            if (Volatile.Read(ref fail)) throw new InvalidOperationException(marker);
        });
        await Eventually.True(() => t.Guest.GetState() != null);
        var root = PrivateGameProbe.Root(t.Facade.SaveSnapshot())!;
        var seats = new[] { t.Game.HostSession, t.Guest }
            .Select(s => (Session: s, View: new MatchViewModel(s, CardInfoService.Shared))).ToArray();
        var answerer = new SimplePromptAnswerer(AnswerPolicy.Passive);
        Volatile.Write(ref fail, true);
        var until = DateTime.UtcNow + Wait;
        while (seats.Any(s => s.View.Ended == null) && DateTime.UtcNow < until)
        {
            foreach (var (session, vm) in seats)
            {
                vm.Pump();
                if (vm.CurrentPrompt is { } p && !vm.IsSubmitting)
                    await vm.Submit(answerer.Answer(p.Raw, session.GetState()!)).WaitAsync(Wait);
            }
            await Task.Delay(2);
        }
        t.Diagnostics.Should().Contain(line => line.Contains(marker));
        t.Tap.Frames.Select(Encoding.UTF8.GetString).Should().NotContain(f => f.Contains(marker));
        var options = new LocalGameOptions("Host", "Burn", "Yawg", 847392);
        foreach (var (_, vm) in seats)
        {
            vm.Ended.Should().NotBeNull();
            vm.Ended!.FaultText.Should().Be(GuestText.Fault);
            vm.Log.Should().NotBeEmpty();
            var lines = GameLogExport.Lines(options, true, vm.Ended, vm.SafetyNetMessage, vm.Log).ToList();
            lines.First().Should().Be("Online game: Faulted");
            lines.Skip(1).Should().Equal(vm.Log.Select(e => $"[{e.Seq}] {e.Text}"));
            var text = string.Join('\n', lines);
            text.Should().NotContain(marker).And.NotContain("847392").And.NotContain("seed ").And.NotContain("Exception");
            AssertSecretAbsent(text, Convert.FromBase64String(root));
        }
    }

    [Fact]
    public void OnlyLocalExports_IncludeTheSeedAndRawDiagnostics()
    {
        var options = new LocalGameOptions("Host", "Burn", "Yawg", 42);
        var end = new EndedMessage(GameOutcome.Faulted, null, "private detail");
        GameLogExport.Lines(options, false, end, "net detail", []).Should().Equal(
            "Burn against Yawg, seed 42: Faulted", "Fault: private detail", "Loop safety net: net detail");
        GameLogExport.Lines(options, true, end, "net detail", []).Should().Equal(
            "Online game: Faulted", "The game stopped making progress.");
    }

    [Fact]
    public async Task ARefusedGuestPayment_LeavesTheSamePromptOpenForACorrectedPayment()
    {
        await using var host = GameHost.Start(Table() with { Online = true, FirstSeat = Seat.Bob, AutoPass = false },
            DeclarationReviewPosition.Hooks(Seat.Bob));
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        await using var relay = forwarder;
        await using var session = guest;
        var alice = TwoSeatGame.PlaySeatAsync(host.SessionFor(Seat.Alice), new SimplePromptAnswerer(AnswerPolicy.Passive));
        var (attack, defender) = await DeclarationReviewTests.ReachReview(guest).WaitAsync(Wait);
        await SubmitAsync(guest, Intents.Attack(attack.EligibleAttackerIds, defender));
        Assert.IsType<YesNoPrompt>(await DeclarationReviewTests.NextPrompt(guest));
        await SubmitAsync(guest, Intents.YesNo(true));
        var vm = new MatchViewModel(guest, CardInfoService.Shared);
        await Eventually.True(() => { vm.Pump(); return vm.CurrentPrompt is PayManaPrompt; });
        var payment = vm.CurrentPrompt;
        var lands = vm.View.You.Battlefield.Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToArray();
        lands.Should().HaveCount(2);
        await vm.Submit(new ChooseManaCommand([lands[0]])).WaitAsync(Wait);
        vm.Pump();
        vm.LastRejection.Should().Be(GuestText.PaymentRefused);
        vm.CurrentPrompt.Should().BeSameAs(payment);
        vm.IsSubmitting.Should().BeFalse();
        await vm.Submit(new ChooseManaCommand(lands)).WaitAsync(Wait);
        // Acceptance precedes the engine finishing the attack. Wait for its next decision
        // before conceding so the concession cannot interrupt the declaration.
        await Eventually.True(() => { vm.Pump(); return vm.CurrentPrompt is PriorityPrompt; });
        vm.LastRejection.Should().BeNull();
        vm.View.You.Battlefield.Where(c => c.Name == "Wastes").Should().OnlyContain(c => c.Tapped);
        await guest.ConcedeAsync();
        (await alice.WaitAsync(Wait)).Events.Should().Contain("CreatureAttacksEvent|Juggernaut");
    }

    [Theory]
    [InlineData("Cannot cast Goblin Guide: no effect lets you cast it from the top of your library (CR 601.3e).")]
    [InlineData("Goblin Guide does not have that ability (CR 113.6)")]
    [InlineData("Private detail (CR 601.2).")]
    [InlineData("Private detail\r(CR 601.2).")]
    [InlineData("Sequence contains no elements")]
    [InlineData("Object reference not set to an instance of an object.")]
    [InlineData("Boom (CR 601.2).\n   at Majik.Core.Game.TurnDriver")]
    [InlineData("System.InvalidOperationException: boom (CR 601.2)")]
    public void EngineText_IsNeverForwarded_EvenWithARuleCitation(string text)
    {
        GuestText.Notice(new PromptDto(Guid.NewGuid(), Guid.NewGuid(), []) { Notice = text }).Should().Be(GuestText.Reversed);
        GuestText.Rejection(new PassPriorityCommand(), text).Should().Be(GuestText.Refused);
    }

    [Fact]
    public void Refusals_UseOnlyTheCommandForGuidance()
    {
        const string detail = "Private detail (CR 508.1d).";
        GuestText.Rejection(new DeclareAttackersCommand([]), detail).Should().Be("Check your attackers and attack requirements (CR 508.1d).");
        GuestText.Rejection(new DeclareBlockersCommand([]), detail).Should().Be("Check your blockers and block requirements (CR 509.1c).");
        GuestText.Rejection(new ChooseTargetsCommand([]), detail).Should().Be("Choose from the targets offered for this effect (CR 601.2c).");
        GuestText.Rejection(new PassPriorityCommand(), GuestText.GameEnded).Should().Be(GuestText.GameEnded);
    }

    [Fact]
    public async Task AGuestsPromptNotice_PassesTheSameFilter()
    {
        await using var host = GameHost.Start(Table(seed: 1) with { Online = true, Diagnostics = _ => throw new IOException() });
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        host.Seated(Seat.Bob).Enqueue(new PromptMessage(
            new PromptDto(Guid.NewGuid(), guest.ViewerId, [nameof(MulliganCommand)]) { Notice = "Private detail (CR 601.2)." }));

        PromptDto prompt;
        do (_, prompt) = await NextPromptAsync(guest);
        while (prompt.Notice == null);
        prompt.Notice.Should().Be(GuestText.Reversed);
        await guest.DisposeAsync();
        await forwarder.DisposeAsync();
    }

    private static void AssertSecretAbsent(string text, byte[] secret)
    {
        var encoded = Convert.ToBase64String(secret);
        text.Should().NotContain(encoded).And.NotContain(JsonEncodedText.Encode(encoded).ToString())
            .And.NotContainEquivalentOf(Convert.ToHexString(secret));
    }

    private static List<byte[]> Frames(TappedHost tap, string type) =>
        tap.Frames.Where(f => Encoding.UTF8.GetString(f).StartsWith($"{{\"$type\":\"{type}\"", StringComparison.Ordinal)).ToList();

    private static void Collect(JsonElement element, HashSet<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
            {
                names.Add(property.Name);
                Collect(property.Value, names);
            }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) Collect(item, names);
    }
}
