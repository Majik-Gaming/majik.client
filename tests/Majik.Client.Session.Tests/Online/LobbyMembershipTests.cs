using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Majik.Client.Session.Online;
using Majik.Client.Session.Online.Lobbies;
using Majik.Client.Ui.Online;
using Majik.Core.Api.Commands;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Session.Tests.Online;

/// <summary>#122: only a current member may affect a lobby or its game, and no other user can
/// delay it. Every message of the wire is sent by a user who never joined and by one who left, over
/// the in-memory <see cref="FakeLobbyNetwork"/>. The lobby's clock is fake and only moves when a
/// test moves it, so a guest that gets in was not waiting behind anyone.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class LobbyMembershipTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static WireMessage Message(string kind, string code, string token = "token") => kind switch
    {
        // The most it could ask: a hello that passes every check the host makes of its words.
        "hello" => new Hello(WireConstants.ProtocolVersion, BuildIdentity.BuildId, BuildIdentity.CardPool, code, "Mallory", "Yawg"),
        "welcome" => new Welcome(Guid.NewGuid(), "Mallory", "Burn", token, "modern"),
        "refused" => new Refused(RefusalReason.GameFull, "no"),
        "batch" => new Batch(1, [], null),
        "submit" => new Submit(Guid.NewGuid(), new PassPriorityCommand { PlayerId = Guid.NewGuid() }),
        "result" => new Result(Guid.NewGuid(), true, null),
        "concede" => new Concede(),
        "ping" => new Ping(),
        "bye" => new Bye(ByeReason.GuestQuit),
        "resume" => new Resume(token, 0),
        "resumed" => new Resumed(1),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A new wire message needs a sample here."),
    };

    /// <summary>Read from the wire's own list, so a new message type is covered or fails.</summary>
    public static TheoryData<string> MessageKinds()
    {
        var kinds = new TheoryData<string>();
        foreach (var kind in WireKinds) kinds.Add(kind);
        return kinds;
    }

    private static string[] WireKinds => typeof(WireMessage).GetCustomAttributes(typeof(JsonDerivedTypeAttribute), false)
        .Cast<JsonDerivedTypeAttribute>().Select(a => (string)a.TypeDiscriminator!).ToArray();

    [Theory]
    [MemberData(nameof(MessageKinds))]
    public async Task MessageFromANonMemberChangesNothingAndDelaysNoOne(string kind)
    {
        await using var rig = await Rig.StartAsync();
        var stranger = rig.Network.NewUser();
        var link = await stranger.ConnectPeerAsync(rig.HostUserId, rig.Socket, default);
        await SendAsync(link, Message(kind, rig.Code));
        await Eventually.True(() => rig.Transport.HeldLinksForTest == 1, "the stranger's link waits on its own");
        rig.ShouldBeUntouched();

        var guest = await rig.JoinGuestAsync(); // while the stranger's wait has not run out

        await EndsAsync(link);
        await rig.ShouldBePlayingWith("Sam");
        guest.State.Should().Be(ConnectionState.Connected);
    }

    [Theory]
    [MemberData(nameof(MessageKinds))]
    public async Task MessageFromAMemberWhoLeftChangesNothingAndDelaysNoOne(string kind)
    {
        await using var rig = await Rig.StartAsync();
        var leaver = rig.Network.NewUser();
        await leaver.JoinAsync(rig.LobbyId, default);
        var link = await leaver.ConnectPeerAsync(rig.HostUserId, rig.Socket, default);
        await Eventually.True(() => rig.Transport.OpenLinksForTest == 1, "a member's link is let through");
        await leaver.LeaveAsync(rig.LobbyId, default);

        await SendAsync(link, Message(kind, rig.Code));
        // A ping is not an opening message and gets no answer; everything else is answered and closed.
        if (kind != "ping") await EndsAsync(link);
        rig.ShouldBeUntouched();

        var guest = await rig.JoinGuestAsync();

        await EndsAsync(link);
        await rig.ShouldBePlayingWith("Sam");
        guest.State.Should().Be(ConnectionState.Connected);
    }

    [Fact]
    public async Task DuringTheGameNoOtherUsersMessageReachesIt()
    {
        await using var rig = await Rig.StartAsync();
        var former = rig.Network.NewUser();
        await former.JoinAsync(rig.LobbyId, default);
        await former.LeaveAsync(rig.LobbyId, default);
        var guest = await rig.JoinGuestAsync();
        await rig.ShouldBePlayingWith("Sam");
        await Eventually.True(() => guest.GetState() != null, "the guest has the first state");
        var token = rig.Host.ForwarderForTest!.ResumeToken; // as bad as it gets: the real token

        foreach (var user in new[] { rig.Network.NewUser(), former })
        {
            foreach (var kind in WireKinds)
            {
                var link = await user.ConnectPeerAsync(rig.HostUserId, rig.Socket, default);
                await SendAsync(link, Message(kind, rig.Code, token));
                await EndsAsync(link);
            }
        }

        rig.Host.ForwarderForTest!.State.Should().Be(ConnectionState.Connected);
        rig.Host.ForwarderForTest!.EndText.Should().BeNull();
        guest.State.Should().Be(ConnectionState.Connected);
        rig.Transport.HeldLinksForTest.Should().Be(0, "nothing waits once the seat is taken");
    }

    [Fact]
    public async Task OnlyACurrentMemberCanBeSeated()
    {
        var network = new FakeLobbyNetwork();
        var time = new FakeTimeProvider();
        var hostUser = network.NewUser();
        await using var transport = await HostTransportAsync(hostUser, time);
        var lobbyId = transport.Invite.LobbyId;
        var left = network.NewUser();
        await left.JoinAsync(lobbyId, default);
        await left.LeaveAsync(lobbyId, default);

        transport.TryAdmit(hostUser.LocalUserId).Should().BeFalse("the host is not its own guest");
        transport.TryAdmit(network.NewUser().LocalUserId).Should().BeFalse("never joined");
        transport.TryAdmit(left.LocalUserId).Should().BeFalse("left");

        var member = network.NewUser();
        await member.JoinAsync(lobbyId, default);
        transport.TryAdmit(member.LocalUserId).Should().BeTrue();
        transport.TryAdmit(left.LocalUserId).Should().BeFalse("the seat is taken");
    }

    [Fact]
    public async Task ManyStrangersDoNotDelayAMembersLink()
    {
        var network = new FakeLobbyNetwork();
        var time = new FakeTimeProvider();
        await using var transport = await HostTransportAsync(network.NewUser(), time);
        var peers = Accepted(transport);
        var (hostUser, socket) = Address(network, transport);

        var strangers = new List<Stream>();
        for (var i = 0; i < LobbyHostTransport.MaxHeldLinks * 2; i++)
            strangers.Add(await network.NewUser().ConnectPeerAsync(hostUser, socket, default));
        await EndsAsync(strangers[0]); // the oldest made way
        var member = network.NewUser();
        await member.JoinAsync(transport.Invite.LobbyId, default);
        await member.ConnectPeerAsync(hostUser, socket, default);

        await Eventually.True(() => peers.Count == 1, "no wait stands between the member and the host");
        peers.Single().Should().Be(member.LocalUserId);
        transport.HeldLinksForTest.Should().BeLessThanOrEqualTo(LobbyHostTransport.MaxHeldLinks);
    }

    [Fact]
    public async Task ALinkThatBeatsItsMembershipNoticeIsLetThrough()
    {
        var network = new FakeLobbyNetwork();
        var time = new ObservedTimerClock(LobbyHostTransport.MembershipPoll);
        await using var transport = await HostTransportAsync(network.NewUser(), time);
        var peers = Accepted(transport);
        var (hostUser, socket) = Address(network, transport);
        var early = network.NewUser();
        await early.ConnectPeerAsync(hostUser, socket, default);
        await Eventually.True(() => transport.HeldLinksForTest == 1);
        peers.Should().BeEmpty();

        network.AddMember(transport.Invite.LobbyId, early.LocalUserId);

        await time.Armed.WaitAsync(TimeSpan.FromSeconds(5));
        time.Advance(LobbyHostTransport.MembershipPoll);
        await Eventually.True(() => peers.Count == 1, "let through once the user shows up as a member");
        transport.HeldLinksForTest.Should().Be(0);
    }

    [Fact]
    public async Task AStrangersLinkIsClosedAfterTheWaitAndLoggedWithoutIds()
    {
        var network = new FakeLobbyNetwork();
        var time = new SlowToArmClock();
        var log = new ConcurrentQueue<string>();
        await using var transport = await HostTransportAsync(network.NewUser(), time, log.Enqueue);
        var peers = Accepted(transport);
        var (hostUser, socket) = Address(network, transport);
        var stranger = network.NewUser();
        var link = await stranger.ConnectPeerAsync(hostUser, socket, default);
        await Eventually.True(() => transport.HeldLinksForTest == 1);

        time.Advance(LobbyHostTransport.MembershipGrace);

        await EndsAsync(link);
        peers.Should().BeEmpty();
        await Eventually.True(() => !log.IsEmpty, "the drop is logged");
        log.Single().Should().Contain("not in the lobby").And.NotContain(stranger.LocalUserId).And.NotContain(transport.Invite.LobbyId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejoiningDoesNotKeepTheSeat(bool leavesByItself)
    {
        var network = new FakeLobbyNetwork();
        var time = new FakeTimeProvider();
        await using var transport = await HostTransportAsync(network.NewUser(), time);
        var peers = Accepted(transport);
        var (hostUser, socket) = Address(network, transport);
        var lobbyId = transport.Invite.LobbyId;
        var hog = network.NewUser();
        for (var i = 1; i <= LobbyHostTransport.MaxJoinsPerUser; i++)
        {
            var kicks = network.Kicked.Count;
            await hog.JoinAsync(lobbyId, default);
            await Eventually.True(() => transport.PendingMembersForTest == 1, $"join {i} has its time");
            if (leavesByItself)
            {
                // Before the timer, to start it afresh. Join notices queue, so each is still counted.
                await hog.LeaveAsync(lobbyId, default);
            }
            else
            {
                time.Advance(WireConstants.HandshakeTimeout);
                await Eventually.True(() => network.Kicked.Count == kicks + 1 && transport.LiveTimersForTest == 0, $"kick {i}");
            }
        }
        var before = network.Kicked.Count;

        await hog.JoinAsync(lobbyId, default);

        await Eventually.True(() => network.Kicked.Count == before + 1, "kicked at once, with no time given");
        await EndsAsync(await hog.ConnectPeerAsync(hostUser, socket, default));
        transport.TryAdmit(hog.LocalUserId).Should().BeFalse();
        var next = network.NewUser();
        await next.JoinAsync(lobbyId, default);
        await next.ConnectPeerAsync(hostUser, socket, default);
        await Eventually.True(() => peers.Contains(next.LocalUserId), "the seat is free for someone else");
    }

    [Fact]
    public async Task AFailedKickIsTriedAgain()
    {
        var network = new FakeLobbyNetwork { FailKicks = true };
        var time = new FakeTimeProvider();
        var log = new ConcurrentQueue<string>();
        await using var transport = await HostTransportAsync(network.NewUser(), time, log.Enqueue);
        var silent = network.NewUser();
        await silent.JoinAsync(transport.Invite.LobbyId, default);
        await Eventually.True(() => transport.PendingMembersForTest == 1);
        time.Advance(WireConstants.HandshakeTimeout);
        await Eventually.True(() => !log.IsEmpty, "the failure is logged");
        network.Members(transport.Invite.LobbyId).Should().Contain(silent.LocalUserId);
        transport.TryAdmit(silent.LocalUserId).Should().BeFalse("removed, whatever the service says");

        network.FailKicks = false;

        await Eventually.True(() =>
        {
            time.Advance(WireConstants.HandshakeTimeout);
            return !network.Members(transport.Invite.LobbyId).Contains(silent.LocalUserId);
        }, "the seat is freed");
    }

    [Fact]
    public async Task AMemberWhoseJoinNoticeWasLostStillHasATimeLimit()
    {
        var network = new FakeLobbyNetwork { DropJoinNotices = true };
        var time = new FakeTimeProvider();
        await using var transport = await HostTransportAsync(network.NewUser(), time);
        var unseen = network.NewUser();
        await unseen.JoinAsync(transport.Invite.LobbyId, default);
        transport.PendingMembersForTest.Should().Be(0);

        time.Advance(WireConstants.HandshakeTimeout);
        await Eventually.True(() => transport.PendingMembersForTest == 1, "the look at the member list found it");
        time.Advance(WireConstants.HandshakeTimeout);

        await Eventually.True(() => !network.Members(transport.Invite.LobbyId).Contains(unseen.LocalUserId), "kicked");
    }

    private static Task<LobbyHostTransport> HostTransportAsync(ILobbyBackend host, TimeProvider time, Action<string>? log = null) =>
        LobbyHostTransport.CreateAsync(host, LobbyVisibility.Public, "Brett", "K7FQ2M", time, default, log ?? (_ => { }));

    private static (string HostUserId, string Socket) Address(FakeLobbyNetwork network, LobbyHostTransport transport) =>
        (network.Lobby(transport.Invite.LobbyId)!.Owner, LobbySocket.NameFor(transport.Invite.LobbyId));

    private static ConcurrentQueue<string> Accepted(LobbyHostTransport transport)
    {
        var peers = new ConcurrentQueue<string>();
        _ = Task.Run(async () =>
        {
            await foreach (var peer in transport.AcceptAsync(default)) peers.Enqueue(peer.PeerId);
        });
        return peers;
    }

    private static async Task SendAsync(Stream link, WireMessage message)
    {
        try { await Framing.WriteAsync(link, WireJson.Serialize(message), default); }
        catch (IOException) { } // the host already closed it: the message never gets there
    }

    /// <summary>The host closes the link (after anything it still had to say on it).</summary>
    private static async Task EndsAsync(Stream link)
    {
        using var limit = new CancellationTokenSource(Wait);
        var buffer = new byte[4096];
        try
        {
            while (await link.ReadAsync(buffer, limit.Token) > 0) { }
        }
        catch (IOException) { }
    }

    /// <summary>A hosted public game whose lobby runs on a clock that only the test moves.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        private readonly List<IAsyncDisposable> _guests = new();

        public required FakeLobbyNetwork Network { get; init; }
        public required LobbyHostTransport Transport { get; init; }
        public required OnlineHost Host { get; init; }

        public string LobbyId => Transport.Invite.LobbyId;
        public string Code => Transport.Invite.Code;
        public string Socket => LobbySocket.NameFor(LobbyId);
        public string HostUserId => Network.Lobby(LobbyId)!.Owner;

        public static async Task<Rig> StartAsync()
        {
            var network = new FakeLobbyNetwork();
            var transport = await HostTransportAsync(network.NewUser(), new FakeTimeProvider());
            var host = OnlineHost.Start(new HostSettings("Brett", "Burn", Seed: 1, Code: transport.Invite.Code), transport);
            return new Rig { Network = network, Transport = transport, Host = host };
        }

        public async Task<RemoteGameSession> JoinGuestAsync()
        {
            var transport = new LobbyGuestTransport(Network.NewUser(), LobbyId, TimeProvider.System,
                OnlineCopy.NoLongerAvailable, OnlineCopy.EpicUnreachable);
            _guests.Add(transport);
            var guest = await OnlineGuest.JoinAsync(transport, Code, "Sam", "Yawg").WaitAsync(Wait);
            _guests.Insert(0, guest);
            return guest;
        }

        /// <summary>No game, and the lobby still open to a guest.</summary>
        public void ShouldBeUntouched()
        {
            Host.GameStarted.IsCompleted.Should().BeFalse("no game started");
            var lobby = Network.Lobby(LobbyId)!;
            lobby.Locked.Should().BeFalse();
            lobby.Attributes[LobbyAttributes.State].Should().Be(LobbyAttributes.Open);
            lobby.Members.Should().Equal(HostUserId);
            Network.Kicked.Should().BeEmpty();
        }

        public async Task ShouldBePlayingWith(string guestName)
        {
            var game = await Host.GameStarted.WaitAsync(Wait);
            game.GuestName.Should().Be(guestName);
            await Eventually.True(() => Network.Lobby(LobbyId)!.Locked, "locked once the game starts");
            Host.ForwarderForTest!.EndText.Should().BeNull();
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var guest in _guests) await guest.DisposeAsync();
            await Host.DisposeAsync();
        }
    }
}
