using System.Threading.Channels;

namespace Majik.Client.Session.Online;

/// <summary>Why a <see cref="Connection"/> closed.</summary>
public enum CloseReason { PeerClosed, Silence, ProtocolError, FloodGuard, LocalClose }

/// <summary>
/// One framed link to the peer: a single writer draining a send queue, a read loop handing each
/// message to one handler in order, and a heartbeat (a <see cref="Ping"/> after
/// <see cref="WireConstants.PingInterval"/> without sending; closed after
/// <see cref="WireConstants.SilenceTimeout"/> without receiving). Senders never block and nothing
/// here throws to the caller: every failure closes the connection with a <see cref="CloseReason"/>.
/// </summary>
public sealed class Connection : IAsyncDisposable
{
    /// <summary>Messages queued and not yet written past which the peer is taken to be not reading.</summary>
    public const int MaxQueued = 4096;

    private readonly Stream _stream;
    private readonly TimeProvider _time;
    private readonly bool _guardFloods;
    private readonly Channel<WireMessage> _out = Channel.CreateUnbounded<WireMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource<CloseReason> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly Queue<long> _recent = new();   // receive timestamps inside the flood window
    private readonly object _lock = new();
    private ITimer? _heartbeat;
    private Task _writer = Task.CompletedTask;
    private Task _reader = Task.CompletedTask;
    private int _queued;
    private long _lastSent;
    private long _lastReceived;
    private int _started;
    private long _accepted;
    private long _written;
    private long _read;

    /// <param name="guardFloods">True on the host's end: frames from the guest are limited to
    /// <see cref="WireConstants.GuestFrameBudget"/> per <see cref="WireConstants.GuestFrameWindow"/>.</param>
    public Connection(Stream stream, TimeProvider time, bool guardFloods, int maxFrameBytes = WireConstants.MaxFrameBytes)
    {
        _stream = stream;
        _time = time;
        _guardFloods = guardFloods;
        MaxFrameBytes = maxFrameBytes;
        _lastSent = _lastReceived = time.GetTimestamp();
    }

    /// <summary>The largest frame accepted now (the handshake lowers it until a guest is admitted).</summary>
    public int MaxFrameBytes { get; set; }

    /// <summary>Completes with the reason once closed; never faults.</summary>
    public Task<CloseReason> Closed => _closed.Task;

    public CloseReason? Reason => _closed.Task.IsCompleted ? _closed.Task.Result : null;

    public bool IsClosed => _closed.Task.IsCompleted;

    /// <summary>Test seam: messages queued, frames written and frames read, each counted after the
    /// heartbeat's timestamp for it is set. A test on a fake clock moves it only once these show
    /// nothing in flight.</summary>
    internal (long Queued, long Written, long Read) TrafficForTest =>
        (Interlocked.Read(ref _accepted), Interlocked.Read(ref _written), Interlocked.Read(ref _read));

    /// <summary>Starts the loops. <paramref name="onMessage"/> runs on the read loop, one message
    /// at a time, in arrival order (pings are not passed on); if it throws, the connection closes
    /// with <see cref="CloseReason.ProtocolError"/>.</summary>
    public void Start(Func<WireMessage, ValueTask> onMessage)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) throw new InvalidOperationException("Already started.");
        _writer = Task.Run(WriteLoopAsync);
        _reader = Task.Run(() => ReadLoopAsync(onMessage));
        var tick = TimeSpan.FromSeconds(1);
        _heartbeat = _time.CreateTimer(_ => Beat(), null, tick, tick);
    }

    /// <summary>Starts the loops with every message going into a channel, completed when the
    /// connection closes: for code that reads messages one at a time (handshake, forwarders).</summary>
    public ChannelReader<WireMessage> StartInbox()
    {
        var inbox = Channel.CreateUnbounded<WireMessage>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        Start(m =>
        {
            inbox.Writer.TryWrite(m);
            return ValueTask.CompletedTask;
        });
        _ = Closed.ContinueWith(_ => inbox.Writer.TryComplete(), TaskScheduler.Default);
        return inbox.Reader;
    }

    /// <summary>Queues a message. False once closed; never blocks or throws.</summary>
    public bool TrySend(WireMessage message)
    {
        if (IsClosed) return false;
        if (Interlocked.Increment(ref _queued) > MaxQueued)
        {
            Close(CloseReason.ProtocolError);
            return false;
        }
        if (!_out.Writer.TryWrite(message)) return false;
        Interlocked.Increment(ref _accepted);
        return true;
    }

    /// <summary>Closes. With <paramref name="flush"/>, messages already queued (a <see cref="Bye"/>)
    /// are written first, waiting at most two seconds.</summary>
    public async ValueTask CloseAsync(CloseReason reason = CloseReason.LocalClose, bool flush = true)
    {
        if (flush && !IsClosed)
        {
            _out.Writer.TryComplete();
            using var deadline = new CancellationTokenSource();
            await Task.WhenAny(_writer, Task.Delay(TimeSpan.FromSeconds(2), _time, deadline.Token)).ConfigureAwait(false);
            deadline.Cancel();
        }
        Close(reason);
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync(CloseReason.LocalClose, flush: false).ConfigureAwait(false);
        try { await Task.WhenAll(_reader, _writer).ConfigureAwait(false); } catch { /* loops never fault, but be safe */ }
        _cts.Dispose();
    }

    private void Close(CloseReason reason)
    {
        lock (_lock)
        {
            if (_closed.Task.IsCompleted) return;
            _heartbeat?.Dispose();
            _out.Writer.TryComplete();
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _stream.Dispose(); } catch { /* closing anyway */ }
            _closed.TrySetResult(reason);
        }
    }

    private void Beat()
    {
        if (IsClosed) return;
        var now = _time.GetTimestamp();
        if (_time.GetElapsedTime(Interlocked.Read(ref _lastReceived), now) >= WireConstants.SilenceTimeout)
        {
            Close(CloseReason.Silence);
            return;
        }
        if (_time.GetElapsedTime(Interlocked.Read(ref _lastSent), now) >= WireConstants.PingInterval)
        {
            Interlocked.Exchange(ref _lastSent, now); // one ping per interval even before it is written
            TrySend(new Ping());
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var message in _out.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                Interlocked.Decrement(ref _queued);
                await Framing.WriteAsync(_stream, WireJson.Serialize(message), _cts.Token).ConfigureAwait(false);
                Interlocked.Exchange(ref _lastSent, _time.GetTimestamp());
                Interlocked.Increment(ref _written);
            }
        }
        catch (Exception) when (IsClosed || _cts.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            Close(CloseReason.PeerClosed);
        }
    }

    private async Task ReadLoopAsync(Func<WireMessage, ValueTask> onMessage)
    {
        var reason = CloseReason.PeerClosed;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var frame = await Framing.ReadAsync(_stream, MaxFrameBytes, _cts.Token).ConfigureAwait(false);
                if (frame == null) break;
                var now = _time.GetTimestamp();
                Interlocked.Exchange(ref _lastReceived, now);
                Interlocked.Increment(ref _read);
                if (_guardFloods && Flooded(now))
                {
                    reason = CloseReason.FloodGuard;
                    break;
                }
                var message = WireJson.Deserialize(frame);
                if (message is Ping) continue;
                try
                {
                    await onMessage(message).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    reason = CloseReason.ProtocolError;
                    break;
                }
            }
        }
        catch (ProtocolException)
        {
            reason = CloseReason.ProtocolError;
        }
        catch (Exception)
        {
            // IOException, ObjectDisposedException, cancellation: the link is gone.
        }
        Close(reason);
    }

    private bool Flooded(long now)
    {
        _recent.Enqueue(now);
        while (_recent.Count > 0 && _time.GetElapsedTime(_recent.Peek(), now) >= WireConstants.GuestFrameWindow) _recent.Dequeue();
        return _recent.Count > WireConstants.GuestFrameBudget;
    }
}
