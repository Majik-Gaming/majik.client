using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Majik.Client.Session.Online.Transport;

namespace Majik.Client.Session.Online.Lobbies;

/// <summary>
/// Hosts a game through a lobby, and is the one place that says who may affect it. A lobby member
/// is not yet a player, and no user but the host's own can delay or block another (#122):
/// <list type="bullet">
/// <item>A link is let through only on this lobby's socket name and only from a current member
/// other than the host who has not been removed. Any other link waits on its own (at most
/// <see cref="MembershipGrace"/>, since the membership notice can arrive after the link) and is
/// then closed; at most <see cref="MaxHeldLinks"/> wait at once, one a user.</item>
/// <item>The seat is given by <see cref="TryAdmit"/>, which checks membership again: a
/// <c>Hello</c> from a user who has left or was removed since its link opened starts nothing.</item>
/// <item>Each member that joins has <see cref="WireConstants.HandshakeTimeout"/> to be admitted;
/// one that stays silent or is refused is kicked (its link closed) and the lobby stays open. A
/// user gets <see cref="MaxJoinsPerUser"/> joins to one lobby, so rejoining does not hold the
/// seat for ever. A member whose join notice never came, or whose kick failed, is found by a
/// periodic look at the member list and given the same time.</item>
/// </list>
/// Once a guest is admitted the lobby is set <c>playing</c> and locked, other members are kicked,
/// and from then on only the admitted guest's links are let through (for resumes, whether or not
/// the service still lists it as a member). Dropped links are logged without user ids. Disposing it
/// leaves (destroys) the lobby.
/// </summary>
public sealed class LobbyHostTransport : IHostTransport
{
    internal static readonly TimeSpan MembershipGrace = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan MembershipPoll = TimeSpan.FromMilliseconds(100);
    internal const int MaxHeldLinks = 16;
    internal const int MaxJoinsPerUser = 5;
    private const int MaxLogLines = 50;

    private readonly ILobbyBackend _backend;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly string _socket;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopToken;
    private readonly object _lock = new();
    private readonly Dictionary<string, CancellationTokenSource> _timers = new();
    private readonly Dictionary<string, Stream> _links = new();   // a pending member's link
    private readonly List<IncomingPeer> _held = new();            // waiting for membership, oldest first
    private readonly Dictionary<string, int> _joins = new();
    private readonly HashSet<string> _kicked = new();
    private readonly HashSet<string> _kicking = new();            // a kick the service has not answered
    private readonly ITimer _sweep;
    private int _liveTimers;
    private int _logged;
    private string? _admitted;
    private int _disposed;

    private LobbyHostTransport(ILobbyBackend backend, TimeProvider time, LobbyInvite invite, Action<string> log)
    {
        _backend = backend;
        _time = time;
        _log = log;
        Invite = invite;
        _socket = LobbySocket.NameFor(invite.LobbyId);
        _stopToken = _stop.Token;
        _sweep = time.CreateTimer(_ => Sweep(), null, WireConstants.HandshakeTimeout, WireConstants.HandshakeTimeout);
        _ = Task.Run(WatchMembersAsync);
    }

    /// <summary>Creates the lobby (listed when <paramref name="v"/> is public, with the host's
    /// cleaned name and the time it opened) and starts admitting members. <paramref name="code"/>
    /// is the join code the <see cref="OnlineHost"/> checks (pass the same one in
    /// <see cref="HostSettings.Code"/>). <paramref name="log"/> hears of dropped links (standard
    /// error when null). Throws <see cref="ArgumentException"/> for a name
    /// <see cref="Handshake.CleanName"/> rejects; a backend failure propagates.</summary>
    public static async Task<LobbyHostTransport> CreateAsync(ILobbyBackend backend, LobbyVisibility v, string hostName, string code,
        TimeProvider time, CancellationToken ct, Action<string>? log = null)
    {
        var name = Handshake.CleanName(hostName) ?? throw new ArgumentException("The host needs a name of 1 to 24 letters.", nameof(hostName));
        code = JoinCode.Normalize(code);
        var attributes = new Dictionary<string, string>
        {
            [LobbyAttributes.Code] = code,
            [LobbyAttributes.State] = LobbyAttributes.Open,
        };
        if (v == LobbyVisibility.Public)
        {
            attributes[LobbyAttributes.Name] = name;
            attributes[LobbyAttributes.Since] = time.GetUtcNow().UtcDateTime.ToString(LobbyAttributes.SinceFormat, CultureInfo.InvariantCulture);
        }
        var lobbyId = await backend.CreateAsync(v, LobbyBrowser.Bucket, attributes, ct).ConfigureAwait(false);
        return new LobbyHostTransport(backend, time, new LobbyInvite(lobbyId, code), log ?? Console.Error.WriteLine);
    }

    /// <summary>The lobby and its join code (for a private game, the text to send a friend).</summary>
    public LobbyInvite Invite { get; }

    /// <summary>Test seam: members waiting for their timer.</summary>
    internal int PendingMembersForTest { get { lock (_lock) return _timers.Count; } }

    /// <summary>Test seam: member timers created and not yet disposed. Read under the lock, so a
    /// timer counted here has its clock running.</summary>
    internal int LiveTimersForTest { get { lock (_lock) return Volatile.Read(ref _liveTimers); } }

    /// <summary>Test seam: pending members' links let through.</summary>
    internal int OpenLinksForTest { get { lock (_lock) return _links.Count; } }

    /// <summary>Test seam: links waiting for their user to show up as a member, each with its
    /// <see cref="MembershipGrace"/> running.</summary>
    internal int HeldLinksForTest { get { lock (_lock) return _held.Count; } }

    public async IAsyncEnumerable<IncomingPeer> AcceptAsync([EnumeratorCancellation] CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopToken);
        // Links are judged as they arrive and handed out as each may be, never in a queue behind
        // one that is still waiting.
        var ready = Channel.CreateUnbounded<IncomingPeer>();
        var pump = PumpAsync(ready.Writer, linked.Token);
        try
        {
            while (true)
            {
                IncomingPeer peer;
                try { peer = await ready.Reader.ReadAsync(linked.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { yield break; }
                catch (ChannelClosedException) { break; }
                yield return peer;
            }
            await pump.ConfigureAwait(false); // the backend's own failure, if that ended it
        }
        finally
        {
            linked.Cancel();
            try { await pump.ConfigureAwait(false); } catch { }
            while (ready.Reader.TryRead(out var left)) Close(left.Stream);
        }
    }

    private async Task PumpAsync(ChannelWriter<IncomingPeer> ready, CancellationToken ct)
    {
        try
        {
            await foreach (var peer in _backend.AcceptPeersAsync(_socket, ct).ConfigureAwait(false))
                Take(peer, ready, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { ready.TryComplete(); }
    }

    /// <summary>One new link: handed out, closed, or held to wait. Never blocks.</summary>
    private void Take(IncomingPeer peer, ChannelWriter<IncomingPeer> ready, CancellationToken ct)
    {
        Stream? close = null;
        string? why = null;
        CancellationTokenSource? deadline = null;
        lock (_lock)
        {
            if (Barred(peer.PeerId))
            {
                close = peer.Stream;
                why = "closed a link from a user who may not join this game";
            }
            else if (MayPass(peer.PeerId))
            {
                close = LetThrough(peer, ready);
            }
            else
            {
                var same = _held.FindIndex(p => p.PeerId == peer.PeerId);
                if (same < 0 && _held.Count >= MaxHeldLinks)
                {
                    same = 0;
                    why = "closed the oldest waiting link: too many users who are not in the lobby";
                }
                if (same >= 0)
                {
                    close = _held[same].Stream;
                    _held.RemoveAt(same);
                }
                _held.Add(peer);
                // Under the lock, so a link counted as held has its clock running.
                deadline = new CancellationTokenSource(MembershipGrace, _time);
            }
        }
        if (why != null) Log(why);
        Close(close);
        if (deadline != null) _ = HoldAsync(peer, deadline, ready, ct);
    }

    /// <summary>Waits, for this link alone, for its user to show up as a member. Whoever takes the
    /// link out of <see cref="_held"/> owns it. Disposes <paramref name="deadline"/>.</summary>
    private async Task HoldAsync(IncomingPeer peer, CancellationTokenSource deadline, ChannelWriter<IncomingPeer> ready,
        CancellationToken ct)
    {
        using var _ = deadline;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            while (true)
            {
                await Task.Delay(MembershipPoll, _time, linked.Token).ConfigureAwait(false);
                try { await _backend.LookForMemberAsync(Invite.LobbyId, peer.PeerId, linked.Token).WaitAsync(linked.Token).ConfigureAwait(false); }
                catch (Exception) when (!linked.IsCancellationRequested) { } // the known list still counts
                Stream? replaced;
                lock (_lock)
                {
                    if (!_held.Contains(peer)) return;
                    if (Barred(peer.PeerId)) break;
                    if (!MayPass(peer.PeerId)) continue;
                    _held.Remove(peer);
                    replaced = LetThrough(peer, ready);
                }
                Close(replaced);
                return;
            }
        }
        catch (OperationCanceledException) { }
        lock (_lock)
        {
            if (!_held.Remove(peer)) return;
        }
        Log("closed a link from a user who is not in the lobby");
        Close(peer.Stream);
    }

    /// <summary>Under the lock: whether no link from this user is wanted, now or after a wait.</summary>
    private bool Barred(string userId) =>
        _disposed != 0
        || (_admitted != null
            ? userId != _admitted
            : userId == _backend.LocalUserId || _joins.GetValueOrDefault(userId) > MaxJoinsPerUser);

    /// <summary>Under the lock: the admitted guest, or a current member not removed.</summary>
    private bool MayPass(string userId) =>
        userId == _admitted || (!_kicked.Contains(userId) && _backend.Members(Invite.LobbyId).Contains(userId));

    /// <summary>Under the lock: hands the link out. A pending member has one link, remembered so a
    /// kick closes it; the one it replaces is returned, to close.</summary>
    private Stream? LetThrough(IncomingPeer peer, ChannelWriter<IncomingPeer> ready)
    {
        if (!ready.TryWrite(peer)) return peer.Stream;
        if (_admitted != null) return null;
        _links.Remove(peer.PeerId, out var old);
        _links[peer.PeerId] = peer.Stream;
        return old;
    }

    /// <summary>Gives the seat to <paramref name="peerId"/> if it is still a member in good
    /// standing, and closes every other user's link.</summary>
    public bool TryAdmit(string peerId)
    {
        var close = new List<Stream>();
        bool seated;
        lock (_lock)
        {
            if (_admitted != null) return _disposed == 0 && _admitted == peerId;
            seated = !Barred(peerId) && MayPass(peerId);
            if (seated)
            {
                _admitted = peerId;
                CancelTimer(peerId);
                _links.Remove(peerId); // the game's now
                close.AddRange(_links.Values);
                _links.Clear();
                close.AddRange(_held.Where(p => p.PeerId != peerId).Select(p => p.Stream));
                _held.RemoveAll(p => p.PeerId != peerId);
            }
        }
        if (!seated) Log("did not seat a user who is no longer in the lobby");
        foreach (var stream in close) Close(stream);
        return seated;
    }

    public async ValueTask AdmittedAsync(string peerId)
    {
        // A member who left or was kicked as its handshake finished is not admitted: the lobby
        // stays open.
        if (!TryAdmit(peerId)) return;
        List<string> others;
        lock (_lock) others = _timers.Keys.ToList();
        var ct = _stopToken;
        try
        {
            await _backend.SetAttributesAsync(Invite.LobbyId, new Dictionary<string, string> { [LobbyAttributes.State] = LobbyAttributes.Playing }, ct)
                .ConfigureAwait(false);
        }
        catch (Exception) { }
        try { await _backend.LockAsync(Invite.LobbyId, ct).ConfigureAwait(false); } catch (Exception) { }
        foreach (var member in others.Concat(_backend.Members(Invite.LobbyId)).Distinct().ToList())
            if (member != peerId && member != _backend.LocalUserId) await KickAsync(member).ConfigureAwait(false);
    }

    public ValueTask RefusedAsync(string peerId)
    {
        lock (_lock) if (peerId == _admitted) return ValueTask.CompletedTask;
        return new ValueTask(KickAsync(peerId));
    }

    private async Task WatchMembersAsync()
    {
        try
        {
            await foreach (var (lobbyId, userId) in _backend.MemberJoins.ReadAllAsync(_stopToken).ConfigureAwait(false))
            {
                if (lobbyId != Invite.LobbyId || userId == _backend.LocalUserId) continue;
                var gone = new List<Stream>();
                bool kickNow;
                lock (_lock)
                {
                    if (_disposed != 0) return;
                    kickNow = _admitted != null;
                    if (!kickNow)
                    {
                        // Whoever left without a word keeps no link (and no handshake slot).
                        var members = _backend.Members(Invite.LobbyId);
                        foreach (var left in _links.Keys.Where(u => u != userId && !members.Contains(u)).ToList())
                        {
                            _links.Remove(left, out var link);
                            gone.Add(link!);
                            CancelTimer(left);
                        }
                        var joins = _joins[userId] = _joins.GetValueOrDefault(userId) + 1;
                        kickNow = joins > MaxJoinsPerUser;
                        if (!kickNow)
                        {
                            _kicked.Remove(userId); // a kicked user who joins again gets a new chance
                            CancelTimer(userId);
                            StartTimer(userId);
                        }
                    }
                }
                foreach (var stream in gone) Close(stream);
                // Not awaited: a slow answer about one user holds up no other's join.
                if (kickNow) _ = KickAsync(userId);
            }
        }
        catch (Exception) when (_stopToken.IsCancellationRequested) { }
        catch (ChannelClosedException) { }
    }

    /// <summary>Starts the clock for any member that has none: its join notice never came, or a
    /// kick of it failed.</summary>
    private void Sweep()
    {
        lock (_lock)
        {
            if (_disposed != 0 || _admitted != null) return;
            foreach (var member in _backend.Members(Invite.LobbyId))
                if (member != _backend.LocalUserId && !_timers.ContainsKey(member) && !_kicking.Contains(member))
                    StartTimer(member);
        }
    }

    /// <summary>Under the lock, so a member counted as pending has its clock running.</summary>
    private void StartTimer(string userId)
    {
        var timer = new CancellationTokenSource();
        _timers[userId] = timer;
        Interlocked.Increment(ref _liveTimers);
        _ = ExpireAsync(userId, timer);
    }

    /// <summary>Under the lock.</summary>
    private void CancelTimer(string userId)
    {
        if (_timers.Remove(userId, out var timer)) timer.Cancel();
    }

    /// <summary>Kicks a member still not admitted after the handshake timeout. Owns
    /// <paramref name="timer"/>: whoever takes it out of the table cancels it, this disposes it.</summary>
    private async Task ExpireAsync(string userId, CancellationTokenSource timer)
    {
        try
        {
            try { await Task.Delay(WireConstants.HandshakeTimeout, _time, timer.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            lock (_lock)
            {
                if (!_timers.TryGetValue(userId, out var current) || current != timer) return;
            }
            await KickAsync(userId).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (_timers.TryGetValue(userId, out var current) && current == timer) _timers.Remove(userId);
            }
            timer.Dispose();
            Interlocked.Decrement(ref _liveTimers);
        }
    }

    /// <summary>Closes the member's link and removes it from the lobby (never throws).</summary>
    private async Task KickAsync(string userId)
    {
        Stream? link;
        lock (_lock)
        {
            if (_disposed != 0 || userId == _admitted) return;
            _kicked.Add(userId);
            _kicking.Add(userId);
            CancelTimer(userId);
            _links.Remove(userId, out link);
        }
        Close(link);
        try
        {
            using var timeout = new CancellationTokenSource(WireConstants.HandshakeTimeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stopToken, timeout.Token);
            await _backend.KickAsync(Invite.LobbyId, userId, linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            if (!_stopToken.IsCancellationRequested) Log("could not remove a user from the lobby; it will be tried again");
        }
        finally
        {
            lock (_lock) _kicking.Remove(userId);
        }
    }

    private void Log(string what)
    {
        var n = Interlocked.Increment(ref _logged);
        if (n > MaxLogLines) return;
        _log($"[majik.client] lobby: {what}{(n == MaxLogLines ? " (further lobby messages are not logged)" : "")}");
    }

    private static void Close(Stream? stream)
    {
        try { stream?.Dispose(); } catch { }
    }

    /// <summary>Stops admitting and leaves (destroys) the lobby. Links already handed out stay
    /// open until their own disposal.</summary>
    public async ValueTask DisposeAsync()
    {
        List<Stream> held;
        lock (_lock)
        {
            if (_disposed != 0) return;
            _disposed = 1;
            // Cleared before cancelling: a cancelled timer's task may run inline and look itself up.
            var timers = _timers.Values.ToList();
            _timers.Clear();
            foreach (var timer in timers) timer.Cancel();
            _links.Clear();
            held = _held.Select(p => p.Stream).ToList();
            _held.Clear();
        }
        _sweep.Dispose();
        foreach (var stream in held) Close(stream);
        _stop.Cancel();
        _stop.Dispose();
        try { await _backend.LeaveAsync(Invite.LobbyId, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { }
    }
}
