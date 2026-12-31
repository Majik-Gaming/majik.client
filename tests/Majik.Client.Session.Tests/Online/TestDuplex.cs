using System.IO.Pipelines;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Session.Tests.Online;

/// <summary>Two connected in-memory streams with faults to inject: a cut (both ends see the
/// link end), a freeze (bytes stop flowing, nothing closes: a sleeping laptop) and a corrupted
/// frame.</summary>
internal sealed class TestDuplex
{
    private readonly Pipe _ab = new();
    private readonly Pipe _ba = new();
    private volatile bool _frozen;
    private volatile bool _cut;
    private int _corrupt;

    public Stream A { get; }
    public Stream B { get; }

    private TestDuplex(Task? allowAWrites)
    {
        A = new End(this, _ba.Reader.AsStream(), _ab.Writer.AsStream(), allowAWrites);
        B = new End(this, _ab.Reader.AsStream(), _ba.Writer.AsStream());
    }

    public static TestDuplex Create(Task? allowAWrites = null) => new(allowAWrites);

    public void CutNow()
    {
        _cut = true;
        _ab.Writer.Complete();
        _ba.Writer.Complete();
    }

    public void Freeze() => _frozen = true;

    public bool Frozen => _frozen;

    public void Thaw() => _frozen = false;

    /// <summary>The next frame written by either end arrives with its JSON garbled.</summary>
    public void CorruptNextFrame() => Interlocked.Exchange(ref _corrupt, 1);

    private sealed class End(TestDuplex link, Stream reader, Stream writer, Task? allowWrites = null) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken ct) => link._cut || link._frozen ? Task.CompletedTask : writer.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => reader.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => reader.ReadAsync(buffer, ct);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => reader.ReadAsync(buffer, offset, count, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (allowWrites != null) await allowWrites.WaitAsync(ct);
            if (link._cut) throw new IOException("The link was cut.");
            if (link._frozen) return;
            if (buffer.Length > 4 && Interlocked.Exchange(ref link._corrupt, 0) == 1)
            {
                var bad = buffer.ToArray();
                for (var i = 4; i < bad.Length; i++) bad[i] = (byte)'~';
                buffer = bad;
            }
            try { await writer.WriteAsync(buffer, ct); }
            catch (InvalidOperationException ex) { throw new IOException("The link was cut.", ex); }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // A frozen link carries nothing to the other end, not even the close: the
                // peer's own silence timer is what ends it.
                if (!link._frozen)
                    try { writer.Dispose(); } catch { }
                try { reader.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary>A fake clock whose timers take a while to be set, as on a busy machine. A test that moves
/// the clock on a signal given before the timer is set then misses the timer every time, not only
/// under load: such a signal must come after.</summary>
internal sealed class SlowToArmClock : FakeTimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Thread.Sleep(200);
        return base.CreateTimer(callback, state, dueTime, period);
    }
}

/// <summary>Signals once a one-shot timer with the expected delay has been registered.</summary>
internal sealed class ObservedTimerClock(TimeSpan delay) : FakeTimeProvider
{
    private readonly TaskCompletionSource _armed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Armed => _armed.Task;
    public int Firings { get; private set; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != delay || period != Timeout.InfiniteTimeSpan)
            return base.CreateTimer(callback, state, dueTime, period);

        var timer = base.CreateTimer(s =>
        {
            Firings++;
            callback(s);
        }, state, dueTime, period);
        _armed.TrySetResult();
        return timer;
    }
}

internal static class Eventually
{
    /// <summary>Waits (real time) until <paramref name="condition"/> holds, up to 5 s.</summary>
    public static async Task True(Func<bool> condition, string because = "")
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Condition never held. {because}");
            await Task.Delay(10);
        }
    }
}
