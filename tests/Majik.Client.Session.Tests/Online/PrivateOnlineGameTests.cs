using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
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
            Action? onEvent = null, Func<Func<GameSetup>, GameFacade>? createPrivate = null)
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
                }, CreatePrivate: createPrivate),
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

    /// <summary>Answers whatever is asked until every seat has been told the game ended.</summary>
    private static async Task<IReadOnlyCollection<EndedMessage>> PlayUntilEndAsync(params IGameSession[] seats)
    {
        var ends = new Dictionary<IGameSession, EndedMessage>();
        var until = DateTime.UtcNow + Wait;
        while (ends.Count < seats.Length && DateTime.UtcNow < until)
        {
            foreach (var session in seats)
                while (session.TryDequeue(out var message))
                {
                    if (message is PromptMessage p) await session.SubmitAsync(new SimplePromptAnswerer(AnswerPolicy.Passive).Answer(p.Prompt, session.GetState()!)); // refused once ended
                    if (message is EndedMessage x) ends[session] = x;
                }
            await Task.Delay(2);
        }
        return ends.Count == seats.Length ? ends.Values : throw new TimeoutException("The game did not end.");
    }

    private static async Task<EndedMessage> EndOfAsync(IGameSession session)
    {
        var until = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < until)
        {
            if (!session.TryDequeue(out var message)) { await Task.Delay(2); continue; }
            if (message is EndedMessage x) return x;
        }
        throw new TimeoutException("No end.");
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
        var restored = await GameFacade.FromSnapshot(save,
            () => GameHost.NewSetup(Table(), new SessionTestHooks()));
        await using var _ = new Disposing(restored);
        PrivateGameProbe.Libraries(restored).Should().Equal(PrivateGameProbe.Libraries(t.Facade));
        restored.SeatsAsSetUp.Select(p => p.Id).Should().Equal(t.Facade.SeatsAsSetUp.Select(p => p.Id));
        PrivateGameProbe.Root(restored.SaveSnapshot()).Should().Be(PrivateGameProbe.Root(save), "a restore never reseeds");
    }

    private sealed class Disposing(IDisposable inner) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            inner.Dispose();
            return ValueTask.CompletedTask;
        }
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

        // Both games go on, over the same hidden order.
        await AnswerNextAsync(one);
        await AnswerNextAsync(two);
        PrivateGameProbe.Libraries(one.Facade).Select(c => c.Name)
            .Should().Equal(PrivateGameProbe.Libraries(two.Facade).Select(c => c.Name));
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
        var save = t.Facade.SaveSnapshot();

        // A wrong code and a stolen resume token are both refused.
        await FluentActions.Awaiting(() => OnlineGuest.JoinAsync(t.NewGuest(), "000000", "Eve", "Burn").WaitAsync(Wait))
            .Should().ThrowAsync<OnlineRefusedException>();
        var thief = new Connection(await t.NewGuest().ConnectAsync(default), TimeProvider.System, guardFloods: false);
        var inbox = thief.StartInbox();
        await FluentActions.Awaiting(() => Handshake.OpenAsync(thief, inbox, new Resume("not-the-token", 0), TimeProvider.System, default))
            .Should().ThrowAsync<OnlineRefusedException>();

        // A refused answer: the engine's words stay on the host.
        var refused = await t.Guest.SubmitAsync(new DeclareAttackersCommand([])).WaitAsync(Wait);
        refused.Accepted.Should().BeFalse();
        refused.RejectionReason.Should().Be(GuestText.Refused);
        t.Diagnostics.Should().Contain(line => line.Contains(nameof(DeclareAttackersCommand))
            && (line.Contains("Engine expected") || line.Contains("pending prompt")), "the host keeps the engine's reason");

        // Play. After the guest's first answer the link drops and the resume brings the backlog;
        // then an engine failure ends the game for both seats.
        var alice = TwoSeatGame.PlaySeatAsync(host, new SimplePromptAnswerer(AnswerPolicy.Passive), silenceLimit: Wait);
        var bob = await TwoSeatGame.PlaySeatAsync(t.Guest, new SimplePromptAnswerer(AnswerPolicy.Passive), silenceLimit: Wait,
            afterAnswer: async n =>
            {
                if (n != 1) return;
                await t.Link.CutCurrent();
                await Eventually.True(() => t.Link.Opened >= 2 && t.Guest.State == ConnectionState.Connected, "the guest resumed");
                await Eventually.True(() => Frames(t.Tap, "resumed").Any(), "the host answered the resume");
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
        all.Should().NotContain(root).And.NotContain(Convert.ToHexString(Convert.FromBase64String(root)));
        all.Should().NotContain(marker).And.NotContain("Engine expected").And.NotContain("pending prompt").And.NotContain("Exception").And.NotContain("   at ");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var frame in t.Tap.Frames) Collect(JsonDocument.Parse(frame).RootElement, names);
        names.Should().NotContain(["seed", "root", "replay", "setup", "rng", "randomness", "maxTurns", "autoPass",
            "botPolicy", "firstSeat", "engineBuildId", "log", "diagnostics"]);
    }

    [Fact]
    public async Task AnEngineFault_ReachesBothSeatsInFixedWords_AndTheHostKeepsTheDetail()
    {
        const string marker = "marker-51be-internal-detail";
        var fail = false;
        await using var t = await Table2.OpenAsync(() =>
        {
            if (Volatile.Read(ref fail)) throw new InvalidOperationException(marker);
        });
        Volatile.Write(ref fail, true);
        var ends = await PlayUntilEndAsync(t.Game.HostSession, t.Guest); // the next events fail

        ends.Should().OnlyContain(end => end.FaultText == GuestText.Fault);
        t.Diagnostics.Should().Contain(line => line.Contains(marker));
        t.Tap.Frames.Select(Encoding.UTF8.GetString).Should().NotContain(f => f.Contains(marker));
    }

    [Theory]
    [InlineData("That spell is not offered on this prompt (CR 601.3).")]
    [InlineData("Goblin Guide must attack (CR 508.1d, 732.1). Declare again.")]
    public void ARulesReversal_IsShownToTheGuestAsItIs(string notice) =>
        GuestText.Notice(notice).Should().Be(notice);

    [Theory]
    [InlineData("Sequence contains no elements")]
    [InlineData("Object reference not set to an instance of an object.")]
    [InlineData("Boom (CR 601.2).\n   at Majik.Core.Game.TurnDriver")]
    [InlineData("System.InvalidOperationException: boom (CR 601.2)")]
    public void AnyOtherReversalText_IsReplacedForTheGuest(string notice) =>
        GuestText.Notice(notice).Should().Be(GuestText.Reversed);

    [Theory]
    [InlineData("Goblin Guide must attack if able (CR 508.1d).")]
    [InlineData("This is not in the offered legal-target set (CR 601.2c / 608.2b).")]
    public void ARulesRefusal_IsShownToTheGuestAsItIs(string reason) =>
        GuestText.Rejection(reason).Should().Be(reason);

    [Theory]
    [InlineData("Sequence contains no elements")]
    [InlineData("Boom (CR 601.2).\n   at Majik.Core.Game.TurnDriver")]
    [InlineData("System.InvalidOperationException: boom (CR 601.2)")]
    public void AnyOtherRefusalText_IsReplacedForTheGuest(string reason) =>
        GuestText.Rejection(reason).Should().Be(GuestText.Refused);

    [Fact]
    public async Task AGuestsPromptNotice_PassesTheSameFilter()
    {
        await using var host = GameHost.Start(Table(seed: 1) with { Online = true });
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        host.Seated(Seat.Bob).Enqueue(new PromptMessage(
            new PromptDto(Guid.NewGuid(), guest.ViewerId, [nameof(MulliganCommand)]) { Notice = "Sequence contains no elements" }));

        PromptDto prompt;
        do (_, prompt) = await NextPromptAsync(guest);
        while (prompt.Notice == null);
        prompt.Notice.Should().Be(GuestText.Reversed);
        await guest.DisposeAsync();
        await forwarder.DisposeAsync();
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
