using System.Security.Cryptography;
using System.Threading.Channels;
using Majik.Client.Session.Online.Transport;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Online;

/// <summary>What the host chose: their name and their deck.</summary>
/// <param name="Code">A fixed join code (a lobby publishes it before hosting starts); null makes a random one.</param>
public sealed record HostSettings(string Name, string Deck, string? Code = null)
{
    /// <summary>Tests only: a seeded, replayable game, for deterministic loopback tests. A real
    /// hosted game has no seed (#340).</summary>
    internal HostSettings(string Name, string Deck, int Seed, string? Code = null) : this(Name, Deck, Code) => TestSeed = Seed;

    internal int? TestSeed { get; }

    internal SessionTestHooks? Hooks { get; init; }

    /// <summary>Where the host's own diagnostics go (engine refusals and failures, which the friend
    /// is told of in fixed words); null = standard error.</summary>
    public Action<string>? Diagnostics { get; init; }

    /// <summary>The game's format (#183): the host's deck and the guest's are checked against it.</summary>
    public MatchFormat Format { get; init; } = MatchFormat.Modern;

    /// <summary>The decks a guest may bring; a test widens it to lists no game is offered yet.</summary>
    internal IReadOnlyList<string> Decks { get; init; } = BuiltInDecks.Names;
}

/// <summary>A hosted game once a friend has joined: the host plays <see cref="HostSession"/>.</summary>
public sealed record HostedGame(IGameSession HostSession, IOnlineStatus Status, string GuestName, string GuestDeck, MatchFormat Format);

/// <summary>
/// Hosts one online game over an <see cref="IHostTransport"/> (Epic's lobby transport in the game,
/// loopback or test TCP in tests): admits the one friend whose hello passes <see cref="Handshake.Check"/>,
/// then runs the engine with both seats human (the host is seat 0 of the game's seat list, the
/// friend seat 1, relayed by a <see cref="HostForwarder"/>). Lobbies with more seats, and formats
/// with commanders, are a later stage (Commander design, section 5.3). After that it only answers resumes (refusing anyone else).
/// Disposing it before a friend joins stops the transport; after, it tells the friend the host
/// left and ends the game. It owns the transport and disposes it.
/// </summary>
public sealed class OnlineHost : IAsyncDisposable
{
    /// <summary>The host's and the friend's seat indices.</summary>
    internal const int HostSeat = 0, GuestSeat = 1;

    private readonly HostSettings _settings;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<HostedGame> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _lock = new();
    private readonly string _token = Base64Url(RandomNumberGenerator.GetBytes(32));
    private GameHost? _game;
    private HostForwarder? _forwarder;
    private int _disposed;

    private OnlineHost(HostSettings settings, IHostTransport transport, TimeProvider time)
    {
        _settings = settings;
        _time = time;
        Transport = transport;
        Code = settings.Code is { } fixedCode ? JoinCode.Normalize(fixedCode) : JoinCode.New();
        _ = Task.Run(AcceptLoopAsync);
    }

    /// <summary>Hosts over <paramref name="transport"/>, which the host now owns.</summary>
    /// <exception cref="IllegalDeckException">The host's own deck is illegal in the format (the
    /// transport is then disposed).</exception>
    public static OnlineHost Start(HostSettings settings, IHostTransport transport, TimeProvider? time = null)
    {
        if (!MatchFormat.Online.Contains(settings.Format))
        {
            _ = transport.DisposeAsync().AsTask();
            throw new NotSupportedException($"{settings.Format.Name} games can't be played online yet.");
        }
        try { CheckHostDeck(settings.Deck, settings.Format); }
        catch (IllegalDeckException)
        {
            _ = transport.DisposeAsync().AsTask();
            throw;
        }
        return new(settings, transport, time ?? TimeProvider.System);
    }

    /// <summary>Throws when the host's own built-in deck is illegal in <paramref name="format"/>,
    /// so no lobby is opened for a game that could not start.</summary>
    public static void CheckHostDeck(string deck, MatchFormat format) =>
        IllegalDeckException.ThrowIfIllegal(new SeatOptions("Host", deck), format);

    /// <summary>What peers connect through.</summary>
    public IHostTransport Transport { get; }

    public string Code { get; }

    /// <summary>Test seam: the forwarder for the admitted guest.</summary>
    internal HostForwarder? ForwarderForTest { get { lock (_lock) return _forwarder; } }

    /// <summary>Completes when a friend is admitted and the engine is running.</summary>
    public Task<HostedGame> GameStarted => _started.Task;

    /// <summary>Stops hosting at once, even when a finished game is still waiting for its guest
    /// to learn the result (a new hosted game needs the port; the app is quitting).</summary>
    public void StopLingering()
    {
        lock (_lingerLock) if (!_lingerDisposed) _linger.Cancel();
        var stopping = StopTransportAsync();
        if (!stopping.IsCompleted) _ = stopping.AsTask().ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private int _transportStopped;

    /// <summary>Disposes the transport once (a TCP one frees its port before this returns).</summary>
    private ValueTask StopTransportAsync()
    {
        if (Interlocked.Exchange(ref _transportStopped, 1) != 0) return ValueTask.CompletedTask;
        try { return Transport.DisposeAsync(); }
        catch (Exception ex) { return ValueTask.FromException(ex); }
    }

    /// <summary>Stops hosting. After a game that ended while the guest was away, the listener and
    /// the game's end stay up until the guest has it (it resumes and acknowledges), the guest left,
    /// <see cref="WireConstants.ResumeGrace"/> passes or <see cref="StopLingering"/> is called.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        HostForwarder? forwarder;
        GameHost? game;
        lock (_lock) (forwarder, game) = (_forwarder, _game);
        // The host's seat can see the end a moment before the forwarder has queued it for the
        // guest: let the forwarder catch up, so the end is kept for a guest who is away.
        if (forwarder != null && Volatile.Read(ref _hostSawEnd))
        {
            try { await forwarder.Completion.WaitAsync(TimeSpan.FromSeconds(5), _time).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
        // A guest that quit while reconnecting said goodbye over a dead link: the host lingers
        // for it up to ResumeGrace (or until StopLingering).
        if (forwarder is { State: ConnectionState.Ended } && !forwarder.EndSettled.IsCompleted)
        {
            try { await forwarder.EndSettled.WaitAsync(WireConstants.ResumeGrace, _time, _linger.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
        }
        _stop.Cancel();
        try { await StopTransportAsync().ConfigureAwait(false); } catch { }
        if (forwarder != null) await forwarder.DisposeAsync().ConfigureAwait(false);
        if (game != null) await game.DisposeAsync().ConfigureAwait(false);
        _started.TrySetCanceled();
        lock (_lingerLock) { _linger.Dispose(); _lingerDisposed = true; }
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            await foreach (var peer in Transport.AcceptAsync(_stop.Token).ConfigureAwait(false))
            {
                // At most MaxPending peers in the handshake at once; more are dropped unanswered.
                if (Interlocked.Increment(ref _pending) > MaxPending)
                {
                    Interlocked.Decrement(ref _pending);
                    try { await peer.Stream.DisposeAsync().ConfigureAwait(false); } catch { }
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try { await AdmitAsync(peer).ConfigureAwait(false); }
                    finally { Interlocked.Decrement(ref _pending); }
                });
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Peers in the handshake at once.</summary>
    internal const int MaxPending = 8;

    /// <summary>A wrong code is answered after this long, so guessing the code is slow
    /// (with <see cref="MaxPending"/> at once, about 8 guesses a second against 2^30 codes).</summary>
    internal static readonly TimeSpan WrongCodeDelay = TimeSpan.FromSeconds(1);

    private int _pending;
    private readonly CancellationTokenSource _linger = new();
    private readonly object _lingerLock = new();
    private bool _lingerDisposed;
    private bool _hostSawEnd;

    private async Task AdmitAsync(IncomingPeer peer)
    {
        var connection = new Connection(peer.Stream, _time, guardFloods: true, WireConstants.MaxHelloBytes);
        var inbox = connection.StartInbox();
        var first = await Handshake.FirstMessageAsync(connection, inbox, _time, _stop.Token).ConfigureAwait(false);
        switch (first)
        {
            case Hello hello:
                await HelloAsync(connection, inbox, hello, peer.PeerId).ConfigureAwait(false);
                break;
            case Resume resume:
                await ResumeAsync(connection, inbox, resume).ConfigureAwait(false);
                break;
        }
    }

    private async Task HelloAsync(Connection connection, ChannelReader<WireMessage> inbox, Hello hello, string peerId)
    {
        Refused? refused;
        var seated = false;
        lock (_lock)
        {
            refused = Handshake.Check(hello, Code, _game != null || _disposed != 0, BuildIdentity.BuildId, BuildIdentity.CardPool, _settings.Decks, _settings.Format);
            // The transport has the last word, at the moment the game would start (#122).
            if (refused == null && (seated = Transport.TryAdmit(peerId))) StartGame(hello);
        }
        if (refused != null)
        {
            if (refused.Reason == RefusalReason.WrongCode)
                try { await Task.Delay(WrongCodeDelay, _time, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            await Handshake.RefuseAsync(connection, refused).ConfigureAwait(false);
            await TellTransportAsync(() => Transport.RefusedAsync(peerId)).ConfigureAwait(false);
            return;
        }
        if (!seated)
        {
            await connection.CloseAsync(CloseReason.LocalClose, flush: false).ConfigureAwait(false);
            return;
        }
        var (game, forwarder) = (_game!, _forwarder!);
        connection.MaxFrameBytes = WireConstants.MaxGuestFrameBytes;
        connection.TrySend(new Welcome(forwarder.GuestPlayerId, _settings.Name, _settings.Deck, _token, _settings.Format.Id));
        forwarder.Attach(connection, inbox);
        _started.TrySetResult(new HostedGame(new HostSession(game.SessionFor(HostSeat), this), forwarder,
            forwarder.OpponentName, hello.Deck, _settings.Format));
        await TellTransportAsync(() => Transport.AdmittedAsync(peerId)).ConfigureAwait(false);
    }

    /// <summary>A transport's failure to hear how a hello went never stops the host.</summary>
    private static async Task TellTransportAsync(Func<ValueTask> tell)
    {
        try { await tell().ConfigureAwait(false); }
        catch (Exception) { }
    }

    private void StartGame(Hello hello)
    {
        var name = Handshake.CleanName(hello.Name)!;
        // No seed: a private game (#340). Both seats human; nobody chose who goes first, so the game
        // draws it (CR 103.1). Both decks passed the format's check (the host's at Start, the guest's
        // with its hello).
        _game = GameHost.Start(new GameHostOptions([new SeatOptions(_settings.Name, _settings.Deck), new SeatOptions(name, hello.Deck)],
                _settings.TestSeed)
            { Format = _settings.Format, Online = true, Diagnostics = _settings.Diagnostics },
            _settings.Hooks ?? new SessionTestHooks());
        _forwarder = new HostForwarder(_game, GuestSeat, name, _token, _time);
    }

    private async Task ResumeAsync(Connection connection, ChannelReader<WireMessage> inbox, Resume resume)
    {
        HostForwarder? forwarder;
        lock (_lock) forwarder = _forwarder;
        var tokenOk = forwarder != null && resume.ResumeToken.Length == _token.Length
                      && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(_token), System.Text.Encoding.ASCII.GetBytes(resume.ResumeToken));
        if (!tokenOk)
        {
            await Handshake.RefuseAsync(connection, new Refused(RefusalReason.BadToken, Handshake.RefusalText(RefusalReason.BadToken))).ConfigureAwait(false);
            return;
        }
        // A game that ended meanwhile still resumes: Attach replays the end and closes.
        connection.MaxFrameBytes = WireConstants.MaxGuestFrameBytes;
        forwarder!.Attach(connection, inbox, resume.LastSeq);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The host's own seat; disposing it ends the hosting.</summary>
    private sealed class HostSession(IGameSession seat, OnlineHost owner) : IGameSession
    {
        public Guid ViewerId => seat.ViewerId;
        public GameStateDto? GetState() => seat.GetState();
        public bool TryDequeue(out SessionMessage message)
        {
            if (!seat.TryDequeue(out message)) return false;
            if (message is EndedMessage) Volatile.Write(ref owner._hostSawEnd, true);
            return true;
        }
        public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default) => seat.SubmitAsync(command, ct);
        public Task ConcedeAsync() => seat.ConcedeAsync();
        public ValueTask DisposeAsync() => owner.DisposeAsync();
    }
}
