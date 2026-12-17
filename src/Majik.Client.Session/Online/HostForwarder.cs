using Majik.Core.Api.Dtos;
using System.Threading.Channels;

namespace Majik.Client.Session.Online;

/// <summary>
/// The host's half of an online game: plays the guest's seat by relaying its
/// <see cref="SeatSession"/> over a <see cref="Connection"/>.
/// <list type="bullet">
/// <item>Out: each drain of the seat's queue becomes one numbered <see cref="Batch"/> with the
/// seat's state after it (so the guest never has a prompt without its state). Every batch is
/// kept, so a guest coming back gets what it missed.</item>
/// <item>In: <see cref="Submit"/> goes to the seat (which refuses any command for the other
/// player), its <see cref="Result"/> goes back and is remembered by id, so a resent submit is
/// answered without being applied again; <see cref="Concede"/> and <see cref="Bye"/> concede.</item>
/// <item>The guest gets its seat's view and nothing else: engine words that may be an exception's
/// are replaced by <see cref="GuestText"/> and kept in the host's diagnostics.</item>
/// <item>A lost link starts the grace window (<see cref="WireConstants.ResumeGrace"/>): the
/// engine keeps waiting, and the guest seat concedes if nobody resumes in time.</item>
/// </list>
/// </summary>
internal sealed class HostForwarder : IOnlineStatus, IAsyncDisposable
{
    /// <summary>Batches kept for a resume (messages only: the outbox keeps no states, only the
    /// newest one); past this the oldest go, and a guest missing trimmed batches still gets the
    /// current state.</summary>
    internal const int OutboxLimit = 20_000;

    private readonly GameHost _host;
    private readonly SeatSession _seat;
    private readonly TimeSpan _grace;
    private readonly object _lock = new();
    private readonly List<Batch> _outbox = new();
    private readonly Dictionary<Guid, Task<SubmitResult>> _submits = new();
    private readonly Queue<Guid> _submitOrder = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _endSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _pump;
    private Connection? _connection;
    private ITimer? _graceTimer;
    private long _nextSeq = 1;
    private int _state = (int)ConnectionState.Connecting;
    private DateTimeOffset? _graceEndsAt;
    private string? _endText;
    private bool _gameOver;
    private ByeReason _bye = ByeReason.GameEnded;
    private GameStateDto? _latestState;

    public HostForwarder(GameHost host, int guestSeat, string guestName, string resumeToken, TimeProvider time, TimeSpan? grace = null)
    {
        _host = host;
        _seat = host.Seated(guestSeat);
        OpponentName = guestName;
        ResumeToken = resumeToken;
        Time = time;
        _grace = grace ?? WireConstants.ResumeGrace;
        _pump = Task.Run(PumpAsync);
    }

    public string ResumeToken { get; }

    public Guid GuestPlayerId => _seat.ViewerId;

    public ConnectionState State => (ConnectionState)Volatile.Read(ref _state);

    public DateTimeOffset? GraceEndsAt { get { lock (_lock) return _graceEndsAt; } }

    public string OpponentName { get; }

    public string? EndText { get { lock (_lock) return _endText; } }

    public TimeProvider Time { get; }

    /// <summary>Completes once the game is over for the guest seat and the link is closed.</summary>
    public Task Completion => _completion.Task;

    /// <summary>Completes once the guest no longer needs this host: it acknowledged the game's
    /// end (<see cref="Bye"/> with <see cref="ByeReason.GameEnded"/>), or it left on purpose.
    /// Until then a guest away at the end can still resume and learn the result.</summary>
    public Task EndSettled => _endSettled.Task;

    /// <summary>Test seam: runs after a submit is applied and before its result is sent.</summary>
    internal Func<Task>? AfterApply { get; set; }

    /// <summary>Test seam: runs when the pump has the game's end, before it is queued for the guest.</summary>
    internal Func<Task>? BeforeEndQueued { get; set; }

    /// <summary>Test seam: how many kept batches still hold a state.</summary>
    internal int OutboxStatesForTest() { lock (_lock) return _outbox.Count(b => b.State != null); }

    /// <summary>Takes a (new) link to the guest and resends every batch after
    /// <paramref name="lastSeq"/>. A link replaced by a resume is closed.</summary>
    public void Attach(Connection connection, ChannelReader<WireMessage> inbox, long? lastSeq = null)
    {
        Connection? old;
        lock (_lock)
        {
            old = _connection;
            _connection = connection;
            _graceTimer?.Dispose();
            _graceTimer = null;
            _graceEndsAt = null;
            if (!_gameOver) Volatile.Write(ref _state, (int)ConnectionState.Connected);
            // Everything missed goes as one batch carrying the current state, so no prompt
            // reaches the guest without the state it belongs to.
            // Announce the first live sequence under the same lock as the replay snapshot.
            if (lastSeq.HasValue) connection.TrySend(new Resumed(_nextSeq));
            var missed = _outbox.Where(b => b.Seq > lastSeq.GetValueOrDefault()).ToList();
            if (missed.Count > 0)
                connection.TrySend(new Batch(missed[^1].Seq, missed.SelectMany(b => b.Messages).ToList(), _latestState ?? _seat.GetState()));
            if (_gameOver) connection.TrySend(new Bye(_bye));
        }
        if (old != null && !ReferenceEquals(old, connection)) _ = old.CloseAsync(CloseReason.LocalClose, flush: false).AsTask();
        // After the end too: the guest acknowledges the replayed end, then the link closes.
        _ = Task.Run(() => ReadAsync(connection, inbox));
    }

    public async ValueTask DisposeAsync()
    {
        Connection? c;
        lock (_lock)
        {
            c = _connection;
            _graceTimer?.Dispose();
            if (!_gameOver)
            {
                c?.TrySend(new Bye(ByeReason.HostQuit));
                _bye = ByeReason.HostQuit;
            }
            _gameOver = true;
        }
        _stop.Cancel();
        if (c != null) await c.CloseAsync(CloseReason.LocalClose).ConfigureAwait(false);
        try { await _pump.ConfigureAwait(false); } catch (OperationCanceledException) { }
        Volatile.Write(ref _state, (int)ConnectionState.Ended);
        _completion.TrySetResult();
        _endSettled.TrySetResult();
    }

    private async Task PumpAsync()
    {
        var messages = new List<WireSessionMessage>();
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await _seat.WaitForMessageAsync(TimeSpan.FromSeconds(1)).WaitAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            messages.Clear();
            var snapshotChanged = false;
            while (_seat.TryDequeue(out var m))
            {
                if (m is SnapshotChangedMessage) snapshotChanged = true;
                else messages.Add(WireSessionMessage.From(ForGuest(m)));
            }
            if (!snapshotChanged && messages.Count == 0) continue;
            var ended = messages.Any(m => m is WireEnded);
            if (ended && BeforeEndQueued is { } hold) await hold().ConfigureAwait(false);
            Connection? c;
            lock (_lock)
            {
                var state = _seat.GetState();
                var batch = new Batch(_nextSeq++, messages.ToList(), state);
                _latestState = state;
                _outbox.Add(batch with { State = null });
                if (_outbox.Count > OutboxLimit) _outbox.RemoveAt(0);
                c = _connection;
                c?.TrySend(batch);
                if (ended)
                {
                    _gameOver = true;
                    _graceTimer?.Dispose();
                    _graceEndsAt = null;
                    c?.TrySend(new Bye(ByeReason.GameEnded));
                }
            }
            if (ended)
            {
                // The link stays open for the guest's acknowledgement (it closes then); a guest
                // away now gets the end when it resumes.
                Volatile.Write(ref _state, (int)ConnectionState.Ended);
                _completion.TrySetResult();
                return;
            }
        }
    }

    // A prompt's notice can be an exception's message (engine CR 732.1 reversals).
    private SessionMessage ForGuest(SessionMessage message)
    {
        if (message is not PromptMessage { Prompt.Notice: { } notice } p || GuestText.Notice(notice) is var safe && safe == notice)
            return message;
        _host.Diagnose($"kept a notice from the guest: {notice}");
        return new PromptMessage(p.Prompt with { Notice = safe });
    }

    private async Task ReadAsync(Connection connection, ChannelReader<WireMessage> inbox)
    {
        try
        {
            await foreach (var message in inbox.ReadAllAsync().ConfigureAwait(false))
            {
                switch (message)
                {
                    case Submit s:
                        var result = await ApplyOnceAsync(s).ConfigureAwait(false);
                        if (AfterApply is { } hook) await hook().ConfigureAwait(false);
                        var told = GuestText.Rejection(result.RejectionReason);
                        if (told != result.RejectionReason)
                            _host.Diagnose($"refused the guest's {s.Command.GetType().Name}: {result.RejectionReason}");
                        connection.TrySend(new Result(s.Id, result.Accepted, told));
                        break;
                    case Concede:
                        await _seat.ConcedeAsync().ConfigureAwait(false);
                        break;
                    case Bye { Reason: ByeReason.GameEnded }:
                        // The guest has the end: nothing more to keep for it. Before the end it
                        // means nothing (a confused or hostile guest) and is ignored.
                        bool overNow;
                        lock (_lock) overNow = _gameOver;
                        if (!overNow) break;
                        _endSettled.TrySetResult();
                        await connection.CloseAsync(CloseReason.LocalClose).ConfigureAwait(false);
                        break;
                    case Bye:
                        bool over;
                        lock (_lock)
                        {
                            over = _gameOver;
                            if (!over) _endText ??= $"{OpponentName} left the game.";
                        }
                        _endSettled.TrySetResult(); // left on purpose: it wants nothing more
                        if (!over) await _seat.ConcedeAsync().ConfigureAwait(false);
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
        await LostAsync(connection, reason).ConfigureAwait(false);
    }

    private Task<SubmitResult> ApplyOnceAsync(Submit s)
    {
        lock (_lock)
        {
            if (_submits.TryGetValue(s.Id, out var known)) return known;
            var task = _seat.SubmitAsync(s.Command);
            _submits[s.Id] = task;
            _submitOrder.Enqueue(s.Id);
            while (_submitOrder.Count > WireConstants.ResultCacheSize) _submits.Remove(_submitOrder.Dequeue());
            return task;
        }
    }

    private async Task LostAsync(Connection connection, CloseReason reason)
    {
        bool concedeNow;
        lock (_lock)
        {
            if (!ReferenceEquals(_connection, connection) || _gameOver || reason == CloseReason.LocalClose) return;
            _connection = null;
            concedeNow = reason == CloseReason.FloodGuard || _grace <= TimeSpan.Zero;
            if (concedeNow)
            {
                _endText ??= $"{OpponentName} left the game.";
            }
            else
            {
                _graceEndsAt = Time.GetUtcNow() + _grace;
                Volatile.Write(ref _state, (int)ConnectionState.Reconnecting);
                _graceTimer = Time.CreateTimer(_ => _ = ExpireAsync(), null, _grace, Timeout.InfiniteTimeSpan);
            }
        }
        if (concedeNow) await _seat.ConcedeAsync().ConfigureAwait(false);
    }

    private async Task ExpireAsync()
    {
        lock (_lock)
        {
            if (_connection != null || _gameOver) return;
            _endText ??= $"{OpponentName} did not come back in time.";
            _graceEndsAt = null;
        }
        await _seat.ConcedeAsync().ConfigureAwait(false);
    }
}
