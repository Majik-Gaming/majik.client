using System.Collections.Concurrent;
using System.Threading.Channels;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Online;

/// <summary>Opens a fresh link to the host and resumes on it, or throws; the argument is the
/// last batch applied.</summary>
public delegate Task<(Connection Connection, ChannelReader<WireMessage> Inbox, long FirstLiveSeq)> Reconnector(long lastSeq, CancellationToken ct);

/// <summary>
/// The guest's game: an <see cref="IGameSession"/> fed by the host's batches. A batch's state is
/// applied before its messages are queued, so a dequeued prompt always has its state. Commands go
/// out with an id and complete when the matching <see cref="Result"/> arrives; a lost link
/// reconnects (when a <see cref="Reconnector"/> is given) and resends what is unanswered, with
/// the same ids, so nothing is applied twice.
/// </summary>
public sealed class RemoteGameSession : IGameSession, IOnlineStatus
{
    private readonly ConcurrentQueue<SessionMessage> _queue = new();
    private readonly Dictionary<Guid, (Submit Submit, TaskCompletionSource<SubmitResult> Done)> _pending = new();
    private readonly object _lock = new();
    private readonly Reconnector? _reconnect;
    private readonly TimeSpan _grace;
    private readonly CancellationTokenSource _stop = new();
    private Connection _connection;
    private GameStateDto? _state;
    private long _lastSeq;
    private int _status = (int)ConnectionState.Connected;
    private DateTimeOffset? _graceEndsAt;
    private string? _endText;
    private bool _ended;
    private bool _concedeWanted;

    internal RemoteGameSession(Connection connection, ChannelReader<WireMessage> inbox, Welcome welcome, TimeProvider time,
                               Reconnector? reconnect = null, TimeSpan? grace = null)
    {
        _connection = connection;
        ViewerId = welcome.GuestPlayerId;
        OpponentName = welcome.HostName;
        HostDeck = welcome.HostDeck;
        // The protocol versions match (the handshake), so the host's format is one this build offers.
        // Only a format that can be hosted online is taken from the host.
        Format = MatchFormat.Online.FirstOrDefault(f => f.Id == welcome.Format) ?? MatchFormat.Modern;
        Time = time;
        _reconnect = reconnect;
        _grace = grace ?? WireConstants.ResumeGrace;
        _ = Task.Run(() => ReadAsync(connection, inbox));
    }

    public Guid ViewerId { get; }

    public string HostDeck { get; }

    /// <summary>The format the host's game is played in (#183).</summary>
    public MatchFormat Format { get; }

    public ConnectionState State => (ConnectionState)Volatile.Read(ref _status);

    public DateTimeOffset? GraceEndsAt { get { lock (_lock) return _graceEndsAt; } }

    public string OpponentName { get; }

    public string? EndText { get { lock (_lock) return _endText; } }

    public TimeProvider Time { get; }

    /// <summary>The last batch applied.</summary>
    public long LastSeq => Interlocked.Read(ref _lastSeq);

    /// <summary>Debug and tests: drops the current link as if the network went away (the
    /// session then reconnects as it would after a real drop).</summary>
    public ValueTask DropLink()
    {
        Connection c;
        lock (_lock) c = _connection;
        return c.CloseAsync(CloseReason.PeerClosed, flush: false);
    }

    public GameStateDto? GetState() => Volatile.Read(ref _state);

    public bool TryDequeue(out SessionMessage message) => _queue.TryDequeue(out message!);

    public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var submit = new Submit(Guid.NewGuid(), command);
        var done = new TaskCompletionSource<SubmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Connection c;
        lock (_lock)
        {
            if (_ended) return Task.FromResult(SubmitResult.Rejected("The game has ended."));
            _pending[submit.Id] = (submit, done);
            c = _connection;
        }
        c.TrySend(submit); // while reconnecting this fails; the resume resends it
        if (ct.CanBeCanceled)
            ct.Register(() =>
            {
                lock (_lock) _pending.Remove(submit.Id);
                done.TrySetResult(SubmitResult.Rejected("Cancelled"));
            });
        return done.Task;
    }

    public Task ConcedeAsync()
    {
        Connection c;
        lock (_lock)
        {
            if (_ended) return Task.CompletedTask;
            _concedeWanted = true;
            c = _connection;
        }
        c.TrySend(new Concede());
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        Connection c;
        bool ended;
        lock (_lock)
        {
            ended = _ended;
            _ended = true;
            c = _connection;
        }
        _stop.Cancel();
        if (!ended) c.TrySend(new Bye(ByeReason.GuestQuit));
        await c.CloseAsync(CloseReason.LocalClose).ConfigureAwait(false);
        FailPending("The game has ended.");
        Volatile.Write(ref _status, (int)ConnectionState.Ended);
    }

    private async Task ReadAsync(Connection connection, ChannelReader<WireMessage> inbox, long firstLiveSeq = 0)
    {
        try
        {
            await foreach (var message in inbox.ReadAllAsync().ConfigureAwait(false))
            {
                switch (message)
                {
                    case Batch b:
                        if (Apply(b, b.Seq < firstLiveSeq))
                        {
                            // Acknowledge the end so the host can stop keeping it, then close.
                            connection.TrySend(new Bye(ByeReason.GameEnded));
                            await connection.CloseAsync(CloseReason.LocalClose).ConfigureAwait(false);
                        }
                        break;
                    case Result r:
                        TaskCompletionSource<SubmitResult>? done = null;
                        lock (_lock)
                            if (_pending.Remove(r.Id, out var p)) done = p.Done;
                        done?.TrySetResult(r.Accepted ? SubmitResult.Ok : SubmitResult.Rejected(r.Reason ?? "Refused by the host."));
                        break;
                    case Bye { Reason: ByeReason.HostQuit }:
                        End("The host left the game.");
                        break;
                    case Bye:
                        // The game ended: its last batch came first. Without one the game is
                        // over all the same (the host stopped hosting), so end rather than wait.
                        End("The host ended the game.");
                        break;
                    default:
                        await connection.CloseAsync(CloseReason.ProtocolError, flush: false).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (Exception)
        {
            await connection.CloseAsync(CloseReason.ProtocolError, flush: false).ConfigureAwait(false);
        }
        var reason = await connection.Closed.ConfigureAwait(false);
        lock (_lock)
            if (_ended || !ReferenceEquals(_connection, connection)) return;
        if (reason == CloseReason.LocalClose) return;
        if (_reconnect == null)
        {
            End("The connection to the host was lost.");
            return;
        }
        await ReconnectAsync().ConfigureAwait(false);
    }

    /// <summary>Applies a batch; true when it ended the game.</summary>
    private bool Apply(Batch batch, bool replay)
    {
        bool ended;
        lock (_lock)
        {
            if (batch.Seq <= _lastSeq) return false;
            if (batch.State != null)
            {
                Volatile.Write(ref _state, batch.State);
                if (batch.Messages.Count == 0) _queue.Enqueue(SnapshotChangedMessage.Instance);
            }
            foreach (var m in batch.Messages)
            {
                var message = m.ToSession();
                _queue.Enqueue(replay && message is EventMessage e ? e with { IsReplay = true } : message);
            }
            Interlocked.Exchange(ref _lastSeq, batch.Seq);
            ended = batch.Messages.Any(m => m is WireEnded);
            if (ended) _ended = true;
        }
        if (ended)
        {
            Volatile.Write(ref _status, (int)ConnectionState.Ended);
            FailPending("The game has ended.");
        }
        return ended;
    }

    private async Task ReconnectAsync()
    {
        var endsAt = Time.GetUtcNow() + _grace;
        lock (_lock) _graceEndsAt = endsAt;
        Volatile.Write(ref _status, (int)ConnectionState.Reconnecting);
        var delays = new[] { 1, 2, 4, 8 };
        for (var attempt = 0; !_stop.IsCancellationRequested; attempt++)
        {
            if (Time.GetUtcNow() >= endsAt) break;
            try
            {
                var (connection, inbox, firstLiveSeq) = await _reconnect!(LastSeq, _stop.Token).ConfigureAwait(false);
                List<Submit> resend;
                bool concede;
                lock (_lock)
                {
                    if (_ended) { _ = connection.CloseAsync(CloseReason.LocalClose); return; }
                    _connection = connection;
                    _graceEndsAt = null;
                    resend = _pending.Values.Select(p => p.Submit).ToList();
                    concede = _concedeWanted;
                }
                Volatile.Write(ref _status, (int)ConnectionState.Connected);
                foreach (var s in resend) connection.TrySend(s);
                if (concede) connection.TrySend(new Concede());
                _ = Task.Run(() => ReadAsync(connection, inbox, firstLiveSeq));
                return;
            }
            catch (OnlineRefusedException ex)
            {
                End(ex.Message);
                return;
            }
            catch (Exception) when (!_stop.IsCancellationRequested)
            {
                var seconds = delays[Math.Min(attempt, delays.Length - 1)] * (0.8 + Random.Shared.NextDouble() * 0.4);
                try { await Task.Delay(TimeSpan.FromSeconds(seconds), Time, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            catch (Exception)
            {
                return;
            }
        }
        End("Could not reconnect to the host.");
    }

    private void End(string text)
    {
        lock (_lock)
        {
            if (_ended) return;
            _ended = true;
            _endText = text;
            _graceEndsAt = null;
            _queue.Enqueue(new EndedMessage(GameOutcome.Faulted, null, text));
        }
        Volatile.Write(ref _status, (int)ConnectionState.Ended);
        FailPending(text);
    }

    private void FailPending(string reason)
    {
        List<TaskCompletionSource<SubmitResult>> pending;
        lock (_lock)
        {
            pending = _pending.Values.Select(p => p.Done).ToList();
            _pending.Clear();
        }
        foreach (var p in pending) p.TrySetResult(SubmitResult.Rejected(reason));
    }
}
