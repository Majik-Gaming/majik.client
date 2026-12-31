using System.Net.Sockets;
using Majik.Client.Session.Online;
using Majik.Client.Session.Online.Transport;
using Majik.Client.Session.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Session.Tests.Online;

[Collection(EngineSessionCollection.Name)]
public sealed class OnlineHostTests
{
    private static Invite Loopback(OnlineHost host, string? code = null) => new(host.TcpAddress().ToString(), host.TcpPort(), code ?? host.Code);

    [Fact]
    public async Task HostAndGuest_OverLoopback_PlayAWholeGame()
    {
        await using var host = TestHost.Listen(new HostSettings("Brett", "Burn", Seed: 1));
        var guest = await TestHost.Join(Loopback(host), "Sam", "Yawg");
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        game.GuestName.Should().Be("Sam");
        game.GuestDeck.Should().Be("Yawg");
        guest.OpponentName.Should().Be("Brett");
        guest.HostDeck.Should().Be("Burn");

        var a = TwoSeatGame.PlaySeatAsync(game.HostSession, new SimplePromptAnswerer(AnswerPolicy.Active));
        var b = await TwoSeatGame.PlaySeatAsync(guest, new SimplePromptAnswerer(AnswerPolicy.Active));
        var alice = await a;
        alice.Problems.Concat(b.Problems).Should().BeEmpty();
        new[] { alice.Ended!.Outcome, b.Ended!.Outcome }.Should().BeEquivalentTo([GameOutcome.Won, GameOutcome.Lost]);
        await guest.DisposeAsync();
    }

    /// <summary>A guest speaking the protocol directly, so the test decides when it is away.</summary>
    private static async Task<(Connection, System.Threading.Channels.ChannelReader<WireMessage>)> RawConnect(OnlineHost host)
    {
        var client = new TcpClient(host.TcpAddress().AddressFamily);
        await client.ConnectAsync(host.TcpAddress(), host.TcpPort());
        var c = new Connection(client.GetStream(), TimeProvider.System, guardFloods: false);
        return (c, c.StartInbox());
    }

    [Fact]
    public async Task GameEndsWhileGuestIsAway_AndTheHostLeaves_TheGuestStillGetsTheResult()
    {
        await using var host = TestHost.Listen(new HostSettings("Brett", "Burn", Seed: 1));
        var (c1, in1) = await RawConnect(host);
        var welcome = (Welcome)await Handshake.OpenAsync(c1, in1,
            new Hello(WireConstants.ProtocolVersion, BuildIdentity.BuildId, BuildIdentity.CardPool, host.Code, "Sam", "Yawg"), TimeProvider.System, default);
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));

        await c1.CloseAsync(CloseReason.PeerClosed, flush: false); // gone without a goodbye
        await Eventually.True(() => game.Status.State == ConnectionState.Reconnecting, "the host saw the drop");
        await game.HostSession.ConcedeAsync();
        await Eventually.True(() => game.Status.State == ConnectionState.Ended);

        // The host leaves the game-over screen at once: the end has not reached the guest, so
        // hosting stays up for it.
        var leaving = game.HostSession.DisposeAsync().AsTask();
        await Task.Delay(300);
        leaving.IsCompleted.Should().BeFalse("the host waits for the guest to learn the result");

        var (c2, in2) = await RawConnect(host);
        (await Handshake.OpenAsync(c2, in2, new Resume(welcome.ResumeToken, 0), TimeProvider.System, default)).Should().BeOfType<Resumed>();
        EndedMessage? end = null;
        await foreach (var m in in2.ReadAllAsync().WithCancellation(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token))
            if (m is Batch b && b.Messages.OfType<WireEnded>().FirstOrDefault() is { } e) { end = (EndedMessage)e.ToSession(); break; }
        end!.Outcome.Should().Be(GameOutcome.Won, "the host conceded while the guest was away");

        c2.TrySend(new Bye(ByeReason.GameEnded)); // the guest acknowledges the end
        await leaving.WaitAsync(TimeSpan.FromSeconds(10));
        await c2.DisposeAsync();
    }

    [Fact]
    public async Task EarlyGameEndedBye_IsIgnored()
    {
        await using var host = TestHost.Listen(new HostSettings("Brett", "Burn", Seed: 1));
        var (c1, in1) = await RawConnect(host);
        await Handshake.OpenAsync(c1, in1,
            new Hello(WireConstants.ProtocolVersion, BuildIdentity.BuildId, BuildIdentity.CardPool, host.Code, "Sam", "Yawg"), TimeProvider.System, default);
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        c1.TrySend(new Bye(ByeReason.GameEnded)); // mid-game: means nothing
        await Task.Delay(500);
        c1.IsClosed.Should().BeFalse("the host keeps the link");
        game.Status.State.Should().Be(ConnectionState.Connected);
        await c1.DisposeAsync();
    }

    [Fact]
    public async Task HostLeavesTheMomentItSeesTheEnd_AwayGuestStillGetsIt()
    {
        await using var host = TestHost.Listen(new HostSettings("Alice", "Burn", Seed: 1), time: new FakeTimeProvider());
        var (c1, in1) = await RawConnect(host);
        var welcome = (Welcome)await Handshake.OpenAsync(c1, in1,
            new Hello(WireConstants.ProtocolVersion, BuildIdentity.BuildId, BuildIdentity.CardPool, host.Code, "Sam", "Yawg"), TimeProvider.System, default);
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        await c1.CloseAsync(CloseReason.PeerClosed, flush: false);
        await Eventually.True(() => game.Status.State == ConnectionState.Reconnecting);

        // The forwarder is slower than the host's own seat to pick up the end (the race).
        var allowEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ForwarderForTest!.BeforeEndQueued = () => allowEnd.Task;
        Task leaving;
        try
        {
            await game.HostSession.ConcedeAsync();
            await Eventually.True(() => { while (game.HostSession.TryDequeue(out var m)) if (m is EndedMessage) return true; return false; });
            leaving = game.HostSession.DisposeAsync().AsTask();
        }
        finally { allowEnd.TrySetResult(); }

        var (c2, in2) = await RawConnect(host);
        (await Handshake.OpenAsync(c2, in2, new Resume(welcome.ResumeToken, 0), TimeProvider.System, default)).Should().BeOfType<Resumed>();
        var gotEnd = false;
        await foreach (var m in in2.ReadAllAsync().WithCancellation(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token))
            if (m is Batch b && b.Messages.OfType<WireEnded>().Any()) { gotEnd = true; break; }
        gotEnd.Should().BeTrue();
        c2.TrySend(new Bye(ByeReason.GameEnded));
        await leaving.WaitAsync(TimeSpan.FromSeconds(10));
        await c2.DisposeAsync();
    }

    [Fact]
    public async Task StopLingering_FreesThePortAtOnce()
    {
        var host = TestHost.Listen(new HostSettings("Brett", "Burn", Seed: 1));
        var port = host.TcpPort();
        var guest = await TestHost.Join(Loopback(host), "Sam", "Yawg");
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        await Eventually.True(() => guest.GetState() != null);
        await guest.DisposeAsync(); // gone for good: the host would linger
        await game.HostSession.ConcedeAsync();
        await Eventually.True(() => game.Status.State == ConnectionState.Ended);
        var leaving = game.HostSession.DisposeAsync().AsTask();
        host.StopLingering();
        await using var again = TestHost.Listen(new HostSettings("Brett", "Burn"), port);
        again.TcpPort().Should().Be(port);
        await leaving.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task WrongCode_IsRefused_AndTheFriendCanStillJoin()
    {
        await using var host = TestHost.Listen(new HostSettings("Brett", "Burn"));
        var act = async () => await TestHost.Join(Loopback(host, "AAAAAA"), "Stranger", "Burn");
        (await act.Should().ThrowAsync<OnlineRefusedException>()).Which.Reason.Should().Be(RefusalReason.WrongCode);
        var guest = await TestHost.Join(Loopback(host), "Sam", "Yawg");
        await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task SecondGuest_IsGameFull()
    {
        await using var host = TestHost.Listen(new HostSettings("Brett", "Burn"));
        var guest = await TestHost.Join(Loopback(host), "Sam", "Yawg");
        var act = async () => await TestHost.Join(Loopback(host), "Eve", "Burn");
        (await act.Should().ThrowAsync<OnlineRefusedException>()).Which.Message.Should().Be("That game already has two players.");
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task JoinAsync_ToAClosedPort_FailsWithReadableText()
    {
        int port;
        using (var probe = new TcpListener(System.Net.IPAddress.Loopback, 0)) { probe.Start(); port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; }
        var invite = new Invite("127.0.0.1", port, "K7FQ2M");
        var act = async () => await TestHost.Join(invite, "Sam", "Burn").WaitAsync(TimeSpan.FromSeconds(15));
        (await act.Should().ThrowAsync<OnlineConnectException>()).Which.Message.Should().Be(TcpGuestTransport.CannotReach(invite));
    }

    [Fact]
    public async Task Dispose_BeforeAnyoneJoins_FreesThePort()
    {
        var host = TestHost.Listen(new HostSettings("Brett", "Burn"));
        var port = host.TcpPort();
        await host.DisposeAsync();
        await using var again = TestHost.Listen(new HostSettings("Brett", "Burn"), port);
        again.TcpPort().Should().Be(port);
    }

    [Fact]
    public async Task HostDispose_MidGame_GuestGetsHostQuit()
    {
        var host = TestHost.Listen(new HostSettings("Brett", "Burn"));
        var guest = await TestHost.Join(Loopback(host), "Sam", "Yawg");
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        await Eventually.True(() => guest.GetState() != null);
        await game.HostSession.DisposeAsync();
        (await HostForwarderTests.EndOf(guest)).FaultText.Should().Be("The host left the game.");
        await guest.DisposeAsync();
    }
}
