using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Majik.Client.Session.Online;
using Majik.Client.Session.Online.Transport;
using Majik.Client.Session.Scripting;

namespace Majik.Client.Session.Tests.Online;

/// <summary>The host and the guest run over any <see cref="IHostTransport"/> /
/// <see cref="IGuestTransport"/>: the in-memory loopback here, TCP in the other online tests.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class TransportTests
{
    [Fact]
    public async Task HostAndGuestPlayOverLoopback()
    {
        var (loopback, newGuest) = LoopbackTransport.Create();
        await using var host = OnlineHost.Start(new HostSettings("Brett", "Burn", Seed: 1), loopback);
        host.Transport.Should().BeSameAs(loopback);
        var guest = await OnlineGuest.JoinAsync(newGuest(), host.Code, "Sam", "Yawg").WaitAsync(TimeSpan.FromSeconds(10));
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        game.GuestName.Should().Be("Sam");
        guest.OpponentName.Should().Be("Brett");

        await Eventually.True(() => game.HostSession.GetState() != null && guest.GetState() != null, "both seats see the first state");
        guest.GetState()!.GameId.Should().Be(game.HostSession.GetState()!.GameId);
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task ResumeWorksOverLoopback()
    {
        var (loopback, newGuest) = LoopbackTransport.Create();
        var recording = new RecordingHost(loopback);
        await using var host = OnlineHost.Start(new HostSettings("Brett", "Burn", Seed: 5), recording);
        var transport = new CuttableGuest(newGuest());
        var guest = await OnlineGuest.JoinAsync(transport, host.Code, "Sam", "Yawg").WaitAsync(TimeSpan.FromSeconds(10));
        var game = await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));
        await Eventually.True(() => guest.GetState() != null, "the guest has the first state");

        var a = TwoSeatGame.PlaySeatAsync(game.HostSession, new SimplePromptAnswerer(AnswerPolicy.Active));
        var b = await TwoSeatGame.PlaySeatAsync(guest, new SimplePromptAnswerer(AnswerPolicy.Active), afterAnswer: async n =>
        {
            if (n == 15) await transport.CutCurrent();
        });
        var alice = await a;
        alice.Problems.Concat(b.Problems).Should().BeEmpty();
        b.Ended!.FaultText.Should().BeNull();
        transport.Opened.Should().BeGreaterThanOrEqualTo(2, "the guest reconnected through the same transport");
        recording.Accepted.Distinct().Should().ContainSingle("a reconnect comes from the same peer");
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task RefusedHelloCallsRefusedAsync()
    {
        var (loopback, newGuest) = LoopbackTransport.Create();
        var recording = new RecordingHost(loopback);
        await using var host = OnlineHost.Start(new HostSettings("Brett", "Burn"), recording);
        var stranger = newGuest();
        var act = async () => await OnlineGuest.JoinAsync(stranger, "AAAAAA", "Stranger", "Burn").WaitAsync(TimeSpan.FromSeconds(10));
        (await act.Should().ThrowAsync<OnlineRefusedException>()).Which.Reason.Should().Be(RefusalReason.WrongCode);

        await Eventually.True(() => recording.Refused.Count == 1, "the transport heard of the refusal");
        recording.Refused.Should().ContainSingle().Which.Should().Be(recording.Accepted.Single());
        recording.Admitted.Should().BeEmpty();
    }

    [Fact]
    public async Task AdmittedCallsAdmittedAsyncOnce()
    {
        var (loopback, newGuest) = LoopbackTransport.Create();
        var recording = new RecordingHost(loopback);
        await using var host = OnlineHost.Start(new HostSettings("Brett", "Burn"), recording);
        var guest = await OnlineGuest.JoinAsync(newGuest(), host.Code, "Sam", "Yawg").WaitAsync(TimeSpan.FromSeconds(10));
        await host.GameStarted.WaitAsync(TimeSpan.FromSeconds(10));

        await Eventually.True(() => recording.Admitted.Count == 1, "the transport heard of the admission");
        await guest.DropLink(); // the resume that follows is not a second admission
        await Eventually.True(() => recording.Accepted.Count >= 2 && guest.State == ConnectionState.Connected, "the guest resumed");
        recording.Admitted.Should().ContainSingle().Which.Should().Be(recording.Accepted[0]);
        recording.Refused.Should().BeEmpty();
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task GuestTransport_AfterTheHostStops_FailsWithTextToShow()
    {
        var (loopback, newGuest) = LoopbackTransport.Create();
        var guest = newGuest();
        await loopback.DisposeAsync();
        var act = async () => await guest.ConnectAsync(default);
        (await act.Should().ThrowAsync<OnlineConnectException>()).Which.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task LoopbackStream_DisposingOneEnd_EndsThePeersReads()
    {
        var (loopback, newGuest) = LoopbackTransport.Create();
        var guestStream = await newGuest().ConnectAsync(default);
        IncomingPeer? peer = null;
        await foreach (var p in loopback.AcceptAsync(default)) { peer = p; break; }

        await guestStream.WriteAsync(new byte[] { 1, 2, 3 });
        var buffer = new byte[8];
        (await peer!.Stream.ReadAsync(buffer)).Should().Be(3);
        await guestStream.DisposeAsync();
        (await peer.Stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(0);
        var write = async () => await peer.Stream.WriteAsync(new byte[] { 4 });
        await write.Should().ThrowAsync<IOException>();
        await loopback.DisposeAsync();
    }

    /// <summary>Records what the host told its transport.</summary>
    private sealed class RecordingHost(IHostTransport inner) : IHostTransport
    {
        private readonly ConcurrentQueue<string> _accepted = new();
        private readonly ConcurrentQueue<string> _admitted = new();
        private readonly ConcurrentQueue<string> _refused = new();

        public IReadOnlyList<string> Accepted => _accepted.ToArray();
        public IReadOnlyList<string> Admitted => _admitted.ToArray();
        public IReadOnlyList<string> Refused => _refused.ToArray();

        public async IAsyncEnumerable<IncomingPeer> AcceptAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var peer in inner.AcceptAsync(ct))
            {
                _accepted.Enqueue(peer.PeerId);
                yield return peer;
            }
        }

        public bool TryAdmit(string peerId) => inner.TryAdmit(peerId);
        public ValueTask AdmittedAsync(string peerId) { _admitted.Enqueue(peerId); return inner.AdmittedAsync(peerId); }
        public ValueTask RefusedAsync(string peerId) { _refused.Enqueue(peerId); return inner.RefusedAsync(peerId); }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}

/// <summary>A guest transport whose current stream the test can cut.</summary>
internal sealed class CuttableGuest(IGuestTransport inner) : IGuestTransport
{
    private Stream? _current;
    private int _opened;

    public int Opened => Volatile.Read(ref _opened);
    public Task? ResumeGate { get; set; }

    public async Task<Stream> ConnectAsync(CancellationToken ct)
    {
        if (Opened > 0 && ResumeGate is { } gate) await gate.WaitAsync(ct);
        var s = await inner.ConnectAsync(ct);
        Interlocked.Increment(ref _opened);
        Volatile.Write(ref _current, s);
        return s;
    }

    public ValueTask CutCurrent() => Volatile.Read(ref _current)!.DisposeAsync();
}

internal static class OnlineHostTestExtensions
{
    /// <summary>The port of a host listening over TCP.</summary>
    public static int TcpPort(this OnlineHost host) => ((TcpHostTransport)host.Transport).Port;

    /// <summary>The address a host listening over TCP is bound to (loopback in tests).</summary>
    public static System.Net.IPAddress TcpAddress(this OnlineHost host) => ((TcpHostTransport)host.Transport).BoundAddress;
}
