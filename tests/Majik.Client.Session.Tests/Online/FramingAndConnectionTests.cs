using System.Buffers.Binary;
using System.Collections.Concurrent;
using Majik.Client.Session.Online;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Session.Tests.Online;

public sealed class FramingTests
{
    /// <summary>Returns at most one byte per read.</summary>
    private sealed class Trickle(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], ct);
    }

    private static byte[] Frame(byte[] payload)
    {
        var s = new MemoryStream();
        Framing.WriteAsync(s, payload, default).AsTask().GetAwaiter().GetResult();
        return s.ToArray();
    }

    [Fact]
    public async Task RoundTrips_OneByteAtATime()
    {
        var payload = WireJson.Serialize(new Resume("token", 5));
        var read = await Framing.ReadAsync(new Trickle(Frame(payload)), 1000, default);
        read.Should().Equal(payload);
    }

    [Fact]
    public async Task ZeroLength_IsProtocolError()
    {
        var act = async () => await Framing.ReadAsync(new MemoryStream(new byte[4]), 1000, default);
        await act.Should().ThrowAsync<ProtocolException>();
    }

    [Fact]
    public async Task OverMax_IsProtocolError_BeforeAllocating()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, int.MaxValue);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var act = async () => await Framing.ReadAsync(new MemoryStream(header), WireConstants.MaxFrameBytes, default);
        await act.Should().ThrowAsync<ProtocolException>();
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(1024 * 1024);
    }

    [Fact]
    public async Task EofAtBoundary_IsNull()
    {
        (await Framing.ReadAsync(new MemoryStream(), 1000, default)).Should().BeNull();
    }

    [Fact]
    public async Task EofMidFrame_IsProtocolError()
    {
        var frame = Frame(WireJson.Serialize(new Ping()));
        var act = async () => await Framing.ReadAsync(new MemoryStream(frame[..^2]), 1000, default);
        await act.Should().ThrowAsync<ProtocolException>();
    }
}

public sealed class ConnectionTests
{
    private sealed class Pair : IAsyncDisposable
    {
        public readonly TestDuplex Link = TestDuplex.Create();
        public readonly FakeTimeProvider Time = new();
        public readonly Connection Host;
        public readonly Connection Guest;
        public readonly ConcurrentQueue<WireMessage> AtHost = new();
        public readonly ConcurrentQueue<WireMessage> AtGuest = new();

        public Pair(Func<WireMessage, ValueTask>? hostHandler = null)
        {
            Host = new Connection(Link.A, Time, guardFloods: true);
            Guest = new Connection(Link.B, Time, guardFloods: false);
            Host.Start(hostHandler ?? (m => { AtHost.Enqueue(m); return ValueTask.CompletedTask; }));
            Guest.Start(m => { AtGuest.Enqueue(m); return ValueTask.CompletedTask; });
        }

        /// <summary>Advances fake time in one-second steps. A heartbeat's ping travels on real
        /// threads, so each step waits until everything queued has arrived (never, on a frozen
        /// link: nothing arrives whatever the machine does).</summary>
        public async Task Advance(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                Time.Advance(TimeSpan.FromSeconds(1));
                if (!Link.Frozen) await Eventually.True(Delivered, "every queued message arrived");
            }
        }

        private bool Delivered()
        {
            var (host, guest) = (Host.TrafficForTest, Guest.TrafficForTest);
            return host.Written == host.Queued && guest.Written == guest.Queued
                && guest.Read == host.Written && host.Read == guest.Written;
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Guest.DisposeAsync();
        }
    }

    [Fact]
    public async Task MessagesArriveInOrder()
    {
        await using var p = new Pair();
        for (var i = 0; i < 1000; i++) p.Host.TrySend(new Resume("t", i)).Should().BeTrue();
        await Eventually.True(() => p.AtGuest.Count == 1000);
        p.AtGuest.Cast<Resume>().Select(r => r.LastSeq).Should().Equal(Enumerable.Range(0, 1000).Select(i => (long)i));
    }

    [Fact]
    public async Task IdleLink_SendsPings_AndStaysOpen()
    {
        await using var p = new Pair();
        await p.Advance(60);
        p.Host.IsClosed.Should().BeFalse();
        p.Guest.IsClosed.Should().BeFalse();
        // One ping each way per interval.
        p.Host.TrafficForTest.Read.Should().Be(12);
        p.Guest.TrafficForTest.Read.Should().Be(12);
        p.AtHost.Should().BeEmpty("pings are not passed to the handler");
    }

    [Fact]
    public async Task FrozenLink_ClosesWithSilence_After15s()
    {
        await using var p = new Pair();
        p.Link.Freeze();
        await p.Advance(14);
        p.Host.IsClosed.Should().BeFalse();
        await p.Advance(2);
        await Eventually.True(() => p.Host.IsClosed && p.Guest.IsClosed);
        p.Host.Reason.Should().Be(CloseReason.Silence);
        p.Guest.Reason.Should().Be(CloseReason.Silence);
    }

    [Fact]
    public async Task Cut_ClosesWithPeerClosed()
    {
        await using var p = new Pair();
        p.Link.CutNow();
        await Eventually.True(() => p.Host.IsClosed && p.Guest.IsClosed);
        p.Host.Reason.Should().Be(CloseReason.PeerClosed);
    }

    [Fact]
    public async Task Corrupt_ClosesWithProtocolError()
    {
        await using var p = new Pair();
        p.Link.CorruptNextFrame();
        p.Guest.TrySend(new Resume("t", 1));
        await Eventually.True(() => p.Host.IsClosed);
        p.Host.Reason.Should().Be(CloseReason.ProtocolError);
    }

    [Fact]
    public async Task Flood_ClosesWithFloodGuard()
    {
        await using var p = new Pair();
        for (var i = 0; i < WireConstants.GuestFrameBudget; i++) p.Guest.TrySend(new Resume("t", i));
        await Eventually.True(() => p.AtHost.Count == WireConstants.GuestFrameBudget);
        p.Host.IsClosed.Should().BeFalse("the budget itself is allowed");

        p.Guest.TrySend(new Resume("t", -1));
        await Eventually.True(() => p.Host.IsClosed);
        p.Host.Reason.Should().Be(CloseReason.FloodGuard);
    }

    [Fact]
    public async Task Flood_BudgetRefillsAfterTheWindow()
    {
        await using var p = new Pair();
        for (var i = 0; i < WireConstants.GuestFrameBudget; i++) p.Guest.TrySend(new Resume("t", i));
        await Eventually.True(() => p.AtHost.Count == WireConstants.GuestFrameBudget);
        p.Time.Advance(WireConstants.GuestFrameWindow);
        for (var i = 0; i < 10; i++) p.Guest.TrySend(new Resume("t", i));
        await Eventually.True(() => p.AtHost.Count == WireConstants.GuestFrameBudget + 10);
        p.Host.IsClosed.Should().BeFalse();
    }

    [Fact]
    public async Task TrySend_AfterClose_IsFalse_AndNeverThrows()
    {
        await using var p = new Pair();
        await p.Host.CloseAsync();
        p.Host.TrySend(new Ping()).Should().BeFalse();
        (await p.Host.Closed).Should().Be(CloseReason.LocalClose);
    }

    [Fact]
    public async Task HandlerThrows_ClosesWithProtocolError()
    {
        await using var p = new Pair(_ => throw new InvalidOperationException("boom"));
        p.Guest.TrySend(new Concede());
        (await p.Host.Closed.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(CloseReason.ProtocolError);
    }

    [Fact]
    public async Task CloseWithFlush_DeliversTheLastMessage()
    {
        var time = new ObservedTimerClock(TimeSpan.FromSeconds(2));
        var allowWrites = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var link = TestDuplex.Create(allowWrites.Task);
        using var peer = link.B;
        await using var connection = new Connection(link.A, time, guardFloods: true);
        connection.StartInbox();
        connection.TrySend(new Bye(ByeReason.HostQuit)).Should().BeTrue();

        var closing = connection.CloseAsync().AsTask();
        time.Armed.IsCompletedSuccessfully.Should().BeTrue("a blocked writer must be bounded by the injected clock");
        closing.IsCompleted.Should().BeFalse();

        allowWrites.SetResult();
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        var frame = await Framing.ReadAsync(peer, WireConstants.MaxFrameBytes, default)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        frame.Should().NotBeNull();
        WireJson.Deserialize(frame!).Should().Be(new Bye(ByeReason.HostQuit));

        time.Advance(TimeSpan.FromSeconds(2));
        time.Firings.Should().Be(0, "the completed close cancels its deadline");
    }

    [Fact]
    public async Task CloseWithFlush_ClosesAtTheDeadlineWhenPeerDoesNotRead()
    {
        var time = new ObservedTimerClock(TimeSpan.FromSeconds(2));
        var allowWrites = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var link = TestDuplex.Create(allowWrites.Task);
        using var peer = link.B;
        await using var connection = new Connection(link.A, time, guardFloods: true);
        connection.StartInbox();
        connection.TrySend(new Bye(ByeReason.HostQuit)).Should().BeTrue();

        var closing = connection.CloseAsync(CloseReason.ProtocolError).AsTask();
        time.Armed.IsCompletedSuccessfully.Should().BeTrue();
        time.Advance(TimeSpan.FromMilliseconds(1999));
        closing.IsCompleted.Should().BeFalse();

        time.Advance(TimeSpan.FromMilliseconds(1));
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        (await connection.Closed).Should().Be(CloseReason.ProtocolError);
    }
}
