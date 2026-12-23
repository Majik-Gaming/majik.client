using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Majik.Client.Session.Online;
using Majik.Client.Session.Online.Lobbies;
using Majik.Client.Session.Online.Transport;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Online;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Session.Tests.Online;

/// <summary>Lobby admission and browsing over the in-memory <see cref="FakeLobbyNetwork"/>:
/// who may connect, kicking silent or refused members, locking on start, resume after a drop,
/// and the texts a guest sees when the game is gone or the service cannot be reached.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class LobbyTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static LobbyGuestTransport GuestTransport(ILobbyBackend backend, string lobbyId, TimeProvider? time = null) =>
        new(backend, lobbyId, time ?? TimeProvider.System, OnlineCopy.NoLongerAvailable, OnlineCopy.EpicUnreachable);

    private static async Task<(LobbyHostTransport Transport, OnlineHost Host)> HostAsync(ILobbyBackend backend, LobbyVisibility visibility,
        TimeProvider? lobbyTime = null, int seed = 1, Func<IHostTransport, IHostTransport>? wrap = null)
    {
        var code = JoinCode.New();
        var transport = await LobbyHostTransport.CreateAsync(backend, visibility, "Brett", code, lobbyTime ?? TimeProvider.System, default);
        var host = OnlineHost.Start(new HostSettings("Brett", "Burn", Seed: seed, Code: code), wrap?.Invoke(transport) ?? transport);
        return (transport, host);
    }

    [Fact]
    public async Task PublicLobbyIsListedWithNameAndSince()
    {
        var network = new FakeLobbyNetwork();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));
        var host = network.NewUser();
        await using var transport = await LobbyHostTransport.CreateAsync(host, LobbyVisibility.Public, "Brett", "K7FQ2M", time, default);

        var listings = await LobbyBrowser.SearchAsync(network.NewUser(), default);

        var listing = listings.Should().ContainSingle().Subject;
        listing.LobbyId.Should().Be(transport.Invite.LobbyId);
        listing.HostUserId.Should().Be(host.LocalUserId);
        listing.HostName.Should().Be("Brett");
        listing.Since.Should().Be(time.GetUtcNow());
        listing.Code.Should().Be("K7FQ2M");
        listing.State.Should().Be(LobbyAttributes.Open);
        network.Lobby(transport.Invite.LobbyId)!.Bucket.Should().Be(LobbyBrowser.Bucket);
    }

    [Fact]
    public async Task HostsOwnLobbyAndStaleOrPlayingLobbiesAreNotListed()
    {
        var network = new FakeLobbyNetwork();
        var host = network.NewUser();
        await using var own = await LobbyHostTransport.CreateAsync(host, LobbyVisibility.Public, "Brett", "K7FQ2M", TimeProvider.System, default);
        var stale = network.NewUser();
        await using var staleLobby = await LobbyHostTransport.CreateAsync(stale, LobbyVisibility.Public, "Gone", "K7FQ2M", TimeProvider.System, default);
        var playing = network.NewUser();
        var playingId = await playing.CreateAsync(LobbyVisibility.Public, LobbyBrowser.Bucket, new Dictionary<string, string>
        {
            [LobbyAttributes.Name] = "Busy", [LobbyAttributes.Since] = "2026-12-04T10:00:00Z", [LobbyAttributes.Code] = "K7FQ2M",
            [LobbyAttributes.State] = LobbyAttributes.Playing,
        }, default);
        network.RemoveMember(staleLobby.Invite.LobbyId, stale.LocalUserId); // the host is no longer a member

        (await LobbyBrowser.SearchAsync(host, default)).Should().BeEmpty("the host's own lobby is not offered to them");
        var seen = await LobbyBrowser.SearchAsync(network.NewUser(), default);
        seen.Select(l => l.HostName).Should().Equal("Brett");
        seen.Select(l => l.LobbyId).Should().NotContain(playingId);
    }

    [Fact]
    public async Task PrivateLobbyIsNotListed()
    {
        var network = new FakeLobbyNetwork();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Private, "Brett", "K7FQ2M", TimeProvider.System, default);

        (await LobbyBrowser.SearchAsync(network.NewUser(), default)).Should().BeEmpty();
        transport.Invite.ToString().Should().Be($"majik://eos/{transport.Invite.LobbyId}#K7FQ2M");
        var attributes = network.Lobby(transport.Invite.LobbyId)!.Attributes;
        attributes.Keys.Should().BeEquivalentTo([LobbyAttributes.Code, LobbyAttributes.State], "a private lobby names no one");
    }

    [Fact]
    public async Task GuestJoinsPublicGameAndPlays()
    {
        var network = new FakeLobbyNetwork();
        var (_, host) = await HostAsync(network.NewUser(), LobbyVisibility.Public, seed: 3);
        await using var _h = host;
        var guestUser = network.NewUser();

        var listing = (await LobbyBrowser.SearchAsync(guestUser, default)).Single();
        await using var transport = GuestTransport(guestUser, listing.LobbyId);
        var guest = await OnlineGuest.JoinAsync(transport, listing.Code, "Sam", "Yawg").WaitAsync(Wait);
        var game = await host.GameStarted.WaitAsync(Wait);
        game.GuestName.Should().Be("Sam");

        var a = TwoSeatGame.PlaySeatAsync(game.HostSession, new SimplePromptAnswerer(AnswerPolicy.Active));
        var b = await TwoSeatGame.PlaySeatAsync(guest, new SimplePromptAnswerer(AnswerPolicy.Active));
        var alice = await a;
        alice.Problems.Concat(b.Problems).Should().BeEmpty();
        b.Ended!.FaultText.Should().BeNull();
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task PrivateInviteRoundTrips()
    {
        LobbyInvite.TryParse("majik://eos/abc#K7FQ2M", out var lobby, out var error).Should().BeTrue(error);
        lobby.Should().Be(new LobbyInvite("abc", "K7FQ2M"));
        lobby!.ToString().Should().Be("majik://eos/abc#K7FQ2M");

        LobbyInvite.TryParse("  MAJIK://EOS/abc#k7fq-2m ", out lobby, out _).Should().BeTrue("case, spaces and dashes are forgiven");
        lobby!.Code.Should().Be("K7FQ2M");

        LobbyInvite.TryParse("majik://eos/abc", out _, out error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
        LobbyInvite.TryParse("majik://eos/#K7FQ2M", out _, out error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
        LobbyInvite.TryParse("majik://eos/a b#K7FQ2M", out _, out _).Should().BeFalse();
        LobbyInvite.TryParse("majik://eos/abc#K7F", out _, out error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
        LobbyInvite.TryParse(null, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("majik://100.101.1.2:42420#K7FQ2M")]
    [InlineData("100.101.1.2:42420#K7FQ2M")]
    [InlineData("[::1]:42420#K7FQ2M")]
    public void AddressInviteIsRefusedWithAPlainLine(string text)
    {
        LobbyInvite.TryParse(text, out var lobby, out var error).Should().BeFalse();
        lobby.Should().BeNull();
        error.Should().Contain("playing by address is not supported");
    }

    [Fact]
    public async Task PrivateGameJoinsByInvite()
    {
        var network = new FakeLobbyNetwork();
        var (transport, host) = await HostAsync(network.NewUser(), LobbyVisibility.Private);
        await using var _h = host;
        LobbyInvite.TryParse(transport.Invite.ToString(), out var invite, out _).Should().BeTrue();

        await using var guestTransport = GuestTransport(network.NewUser(), invite!.LobbyId);
        var guest = await OnlineGuest.JoinAsync(guestTransport, invite.Code, "Sam", "Yawg").WaitAsync(Wait);
        await host.GameStarted.WaitAsync(Wait);
        await Eventually.True(() => guest.GetState() != null, "the guest has the first state");
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task SilentMemberIsKickedAndLobbyStaysOpen()
    {
        var network = new FakeLobbyNetwork();
        var lobbyTime = new FakeTimeProvider();
        var (transport, host) = await HostAsync(network.NewUser(), LobbyVisibility.Public, lobbyTime);
        await using var _h = host;
        var lobbyId = transport.Invite.LobbyId;

        var stranger = network.NewUser();
        await stranger.JoinAsync(lobbyId, default); // joins, never opens a link
        await Eventually.True(() => transport.PendingMembersForTest == 1, "the host started the stranger's timer");
        lobbyTime.Advance(WireConstants.HandshakeTimeout - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        network.Members(lobbyId).Should().Contain(stranger.LocalUserId, "the stranger still has time");

        lobbyTime.Advance(TimeSpan.FromSeconds(1));
        await Eventually.True(() => !network.Members(lobbyId).Contains(stranger.LocalUserId), "the silent member was kicked");
        network.Kicked.Should().ContainSingle().Which.Should().Be((lobbyId, stranger.LocalUserId));
        network.Lobby(lobbyId)!.Attributes[LobbyAttributes.State].Should().Be(LobbyAttributes.Open);
        network.Lobby(lobbyId)!.Locked.Should().BeFalse();

        var next = network.NewUser();
        (await LobbyBrowser.SearchAsync(next, default)).Select(l => l.LobbyId).Should().Equal(lobbyId);
        await using var nextTransport = GuestTransport(next, lobbyId);
        var guest = await OnlineGuest.JoinAsync(nextTransport, transport.Invite.Code, "Sam", "Yawg").WaitAsync(Wait);
        await host.GameStarted.WaitAsync(Wait);
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task SilentMemberWithAnOpenLinkIsKickedAndItsLinkClosed()
    {
        var network = new FakeLobbyNetwork();
        var lobbyTime = new FakeTimeProvider();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", lobbyTime, default);
        var peers = Accepted(transport);
        var stranger = network.NewUser();
        var joined = await stranger.JoinAsync(transport.Invite.LobbyId, default);
        await Eventually.True(() => transport.PendingMembersForTest == 1);
        var link = await stranger.ConnectPeerAsync(joined.HostUserId, LobbySocket.NameFor(transport.Invite.LobbyId), default);
        await Eventually.True(() => peers.Count == 1, "a member's link reaches the host");

        lobbyTime.Advance(WireConstants.HandshakeTimeout);
        await Eventually.True(() => network.Kicked.Count == 1, "kicked after the timeout");
        (await link.ReadAsync(new byte[4]).AsTask().WaitAsync(Wait)).Should().Be(0, "the kicked member's link is closed");
    }

    [Fact]
    public async Task AdmittingAJustKickedMemberIsIgnored()
    {
        var network = new FakeLobbyNetwork();
        var lobbyTime = new FakeTimeProvider();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", lobbyTime, default);
        var peers = Accepted(transport);
        var lobbyId = transport.Invite.LobbyId;
        var stranger = network.NewUser();
        var joined = await stranger.JoinAsync(lobbyId, default);
        await Eventually.True(() => transport.PendingMembersForTest == 1);
        await stranger.ConnectPeerAsync(joined.HostUserId, LobbySocket.NameFor(lobbyId), default);
        await Eventually.True(() => peers.Count == 1);
        lobbyTime.Advance(WireConstants.HandshakeTimeout);
        await Eventually.True(() => network.Kicked.Count == 1, "kicked after the timeout");

        // The host's handshake with the stranger finished just as the timer kicked it.
        await transport.AdmittedAsync(stranger.LocalUserId);

        network.Lobby(lobbyId)!.Locked.Should().BeFalse("a kicked member is never admitted");
        network.Lobby(lobbyId)!.Attributes[LobbyAttributes.State].Should().Be(LobbyAttributes.Open);
        var next = network.NewUser();
        await next.JoinAsync(lobbyId, default);
        await Eventually.True(() => transport.PendingMembersForTest == 1);
        await next.ConnectPeerAsync(joined.HostUserId, LobbySocket.NameFor(lobbyId), default);
        await Eventually.True(() => peers.Count == 2, "the next member gets through");
        await transport.AdmittedAsync(next.LocalUserId);
        network.Lobby(lobbyId)!.Locked.Should().BeTrue("the next member is admitted");
    }

    [Fact]
    public async Task KickedMemberWhoRejoinsGetsANewChance()
    {
        var network = new FakeLobbyNetwork();
        var lobbyTime = new FakeTimeProvider();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", lobbyTime, default);
        var peers = Accepted(transport);
        var lobbyId = transport.Invite.LobbyId;
        var stranger = network.NewUser();
        var joined = await stranger.JoinAsync(lobbyId, default);
        await Eventually.True(() => transport.PendingMembersForTest == 1);
        lobbyTime.Advance(WireConstants.HandshakeTimeout);
        await Eventually.True(() => network.Kicked.Count == 1);

        await stranger.JoinAsync(lobbyId, default);
        await Eventually.True(() => transport.PendingMembersForTest == 1, "the rejoin starts a new timer");
        await stranger.ConnectPeerAsync(joined.HostUserId, LobbySocket.NameFor(lobbyId), default);
        await Eventually.True(() => peers.Count == 1, "the rejoined member's link gets through");
        await transport.AdmittedAsync(stranger.LocalUserId);
        network.Lobby(lobbyId)!.Locked.Should().BeTrue();
    }

    [Fact]
    public async Task MemberTimersAreDisposed()
    {
        var network = new FakeLobbyNetwork();
        var lobbyTime = new SlowToArmClock();
        var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", lobbyTime, default);
        var lobbyId = transport.Invite.LobbyId;
        await network.NewUser().JoinAsync(lobbyId, default);
        await Eventually.True(() => transport.LiveTimersForTest == 1);
        lobbyTime.Advance(WireConstants.HandshakeTimeout);
        await Eventually.True(() => network.Kicked.Count == 1);
        await Eventually.True(() => transport.LiveTimersForTest == 0, "an expired timer is disposed");

        var admitted = network.NewUser();
        await admitted.JoinAsync(lobbyId, default);
        await Eventually.True(() => transport.LiveTimersForTest == 1);
        await transport.AdmittedAsync(admitted.LocalUserId);
        await Eventually.True(() => transport.LiveTimersForTest == 0, "an admitted member's timer is disposed");

        await transport.DisposeAsync();
        var after = new List<IncomingPeer>();
        await foreach (var peer in transport.AcceptAsync(default)) after.Add(peer);
        after.Should().BeEmpty("a disposed transport accepts nothing and does not throw");
    }

    [Fact]
    public async Task PendingTimerIsDisposedWithTheTransport()
    {
        var network = new FakeLobbyNetwork();
        var lobbyTime = new FakeTimeProvider();
        var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", lobbyTime, default);
        await network.NewUser().JoinAsync(transport.Invite.LobbyId, default);
        await Eventually.True(() => transport.LiveTimersForTest == 1);

        await transport.DisposeAsync();

        await Eventually.True(() => transport.LiveTimersForTest == 0, "a pending timer is disposed with the transport");
    }

    [Fact]
    public async Task RefusedHelloKicksMember()
    {
        var network = new FakeLobbyNetwork();
        var (transport, host) = await HostAsync(network.NewUser(), LobbyVisibility.Public);
        await using var _h = host;
        var lobbyId = transport.Invite.LobbyId;

        var stranger = network.NewUser();
        await using var strangerTransport = GuestTransport(stranger, lobbyId);
        var act = async () => await OnlineGuest.JoinAsync(strangerTransport, "AAAAAA", "Stranger", "Burn").WaitAsync(Wait);
        (await act.Should().ThrowAsync<OnlineRefusedException>()).Which.Reason.Should().Be(RefusalReason.WrongCode);

        await Eventually.True(() => network.Kicked.Contains((lobbyId, stranger.LocalUserId)), "the refused member was kicked");
        network.Members(lobbyId).Should().NotContain(stranger.LocalUserId);
        network.Lobby(lobbyId)!.Attributes[LobbyAttributes.State].Should().Be(LobbyAttributes.Open);

        await using var next = GuestTransport(network.NewUser(), lobbyId);
        var guest = await OnlineGuest.JoinAsync(next, transport.Invite.Code, "Sam", "Yawg").WaitAsync(Wait);
        await host.GameStarted.WaitAsync(Wait);
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task NonMemberPeerIsDropped()
    {
        var network = new FakeLobbyNetwork();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", TimeProvider.System, default);
        var peers = Accepted(transport);
        var socket = LobbySocket.NameFor(transport.Invite.LobbyId);
        var hostUser = network.Lobby(transport.Invite.LobbyId)!.Owner;

        var outsider = network.NewUser();
        var outsiderLink = await outsider.ConnectPeerAsync(hostUser, socket, default);
        (await outsiderLink.ReadAsync(new byte[4]).AsTask().WaitAsync(Wait)).Should().Be(0, "the outsider's link is closed");

        var member = network.NewUser();
        await member.JoinAsync(transport.Invite.LobbyId, default);
        await member.ConnectPeerAsync(hostUser, socket, default);
        await Eventually.True(() => peers.Count == 1, "the member's link reaches the host");
        peers.Single().Should().Be(member.LocalUserId, "only the member reached the host");
    }

    [Fact]
    public async Task AdmissionLocksLobbyAndSetsPlaying()
    {
        var network = new FakeLobbyNetwork();
        var (transport, host) = await HostAsync(network.NewUser(), LobbyVisibility.Public);
        await using var _h = host;
        var lobbyId = transport.Invite.LobbyId;

        await using var guestTransport = GuestTransport(network.NewUser(), lobbyId);
        var guest = await OnlineGuest.JoinAsync(guestTransport, transport.Invite.Code, "Sam", "Yawg").WaitAsync(Wait);
        await host.GameStarted.WaitAsync(Wait);

        await Eventually.True(() => network.Lobby(lobbyId)!.Locked, "the lobby is locked once the game starts");
        network.Lobby(lobbyId)!.Attributes[LobbyAttributes.State].Should().Be(LobbyAttributes.Playing);
        (await LobbyBrowser.SearchAsync(network.NewUser(), default)).Should().BeEmpty();
        var late = network.NewUser();
        var join = async () => await late.JoinAsync(lobbyId, default);
        await join.Should().ThrowAsync<LobbyUnavailableException>();
        await using var lateTransport = GuestTransport(late, lobbyId);
        var lateJoin = async () => await OnlineGuest.JoinAsync(lateTransport, transport.Invite.Code, "Late", "Burn").WaitAsync(Wait);
        (await lateJoin.Should().ThrowAsync<OnlineConnectException>()).Which.Message.Should().Be(OnlineCopy.NoLongerAvailable);
        await guest.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdmittedGuestCanReconnectAfterLock(bool serviceRemovesDroppedMember)
    {
        var network = new FakeLobbyNetwork { RemoveMemberOnLinkClose = serviceRemovesDroppedMember };
        var (transport, host) = await HostAsync(network.NewUser(), LobbyVisibility.Public, seed: 5);
        await using var _h = host;
        var lobbyId = transport.Invite.LobbyId;
        var guestUser = network.NewUser();
        await using var guestTransport = GuestTransport(guestUser, lobbyId);
        var counting = new CountingGuest(guestTransport);
        var guest = await OnlineGuest.JoinAsync(counting, transport.Invite.Code, "Sam", "Yawg").WaitAsync(Wait);
        var game = await host.GameStarted.WaitAsync(Wait);
        await Eventually.True(() => network.Lobby(lobbyId)!.Locked && guest.GetState() != null, "locked, and the guest has the first state");

        var a = TwoSeatGame.PlaySeatAsync(game.HostSession, new SimplePromptAnswerer(AnswerPolicy.Active));
        var b = await TwoSeatGame.PlaySeatAsync(guest, new SimplePromptAnswerer(AnswerPolicy.Active), afterAnswer: async n =>
        {
            if (n != 10) return;
            await guest.DropLink();
            if (serviceRemovesDroppedMember)
                await Eventually.True(() => !network.Members(lobbyId).Contains(guestUser.LocalUserId), "the service dropped the member");
        });
        var alice = await a;
        alice.Problems.Concat(b.Problems).Should().BeEmpty();
        b.Ended!.FaultText.Should().BeNull();
        counting.Opened.Should().BeGreaterThanOrEqualTo(2, "the guest reconnected through the lobby transport");
        network.Joins(guestUser.LocalUserId).Should().Be(1, "a reconnect does not join the lobby again");
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task AfterLockOnlyTheAdmittedUserMayConnect()
    {
        var network = new FakeLobbyNetwork();
        var (transport, host) = await HostAsync(network.NewUser(), LobbyVisibility.Public);
        await using var _h = host;
        var lobbyId = transport.Invite.LobbyId;
        await using var guestTransport = GuestTransport(network.NewUser(), lobbyId);
        var guest = await OnlineGuest.JoinAsync(guestTransport, transport.Invite.Code, "Sam", "Yawg").WaitAsync(Wait);
        await host.GameStarted.WaitAsync(Wait);
        await Eventually.True(() => network.Lobby(lobbyId)!.Locked);

        // A user the service still lists as a member (it slipped in before the lock) is not the admitted guest.
        var sneak = network.NewUser();
        network.AddMember(lobbyId, sneak.LocalUserId);
        var link = await sneak.ConnectPeerAsync(network.Lobby(lobbyId)!.Owner, LobbySocket.NameFor(lobbyId), default);
        (await link.ReadAsync(new byte[4]).AsTask().WaitAsync(Wait)).Should().Be(0);
        await Eventually.True(() => network.Kicked.Contains((lobbyId, sneak.LocalUserId)), "a member who joins after the lock is kicked");
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task StaleLobbyFailsWithNoLongerAvailable()
    {
        var network = new FakeLobbyNetwork();
        var hostUser = network.NewUser();
        await using var transport = await LobbyHostTransport.CreateAsync(hostUser, LobbyVisibility.Public, "Brett", "K7FQ2M", TimeProvider.System, default);
        var lobbyId = transport.Invite.LobbyId;
        network.Vanish(hostUser.LocalUserId); // the host's app was killed: the lobby lingers with it as a member

        var time = new FakeTimeProvider();
        var guestUser = network.NewUser();
        await using var guestTransport = GuestTransport(guestUser, lobbyId, time);
        var join = OnlineGuest.JoinAsync(guestTransport, "K7FQ2M", "Sam", "Yawg", time);
        await Eventually.True(() => network.PendingConnects == 1, "the guest is waiting for the host to answer");
        time.Advance(OnlineGuest.ConnectTimeout - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        join.IsCompleted.Should().BeFalse("the guest waits the whole connect timeout");

        time.Advance(TimeSpan.FromSeconds(1));
        var act = async () => await join.WaitAsync(Wait);
        (await act.Should().ThrowAsync<OnlineConnectException>()).Which.Message.Should().Be(OnlineCopy.NoLongerAvailable);
        network.Members(lobbyId).Should().NotContain(guestUser.LocalUserId, "the guest left the dead lobby");
    }

    [Fact]
    public async Task GoneLobbyFailsAtOnceWithNoLongerAvailable()
    {
        var network = new FakeLobbyNetwork();
        var hostUser = network.NewUser();
        var transport = await LobbyHostTransport.CreateAsync(hostUser, LobbyVisibility.Public, "Brett", "K7FQ2M", TimeProvider.System, default);
        var lobbyId = transport.Invite.LobbyId;
        await transport.DisposeAsync();

        await using var guestTransport = GuestTransport(network.NewUser(), lobbyId);
        var act = async () => await OnlineGuest.JoinAsync(guestTransport, "K7FQ2M", "Sam", "Yawg").WaitAsync(Wait);
        (await act.Should().ThrowAsync<OnlineConnectException>()).Which.Message.Should().Be(OnlineCopy.NoLongerAvailable);
    }

    [Fact]
    public async Task UnreachableServiceFailsWithItsOwnText()
    {
        var network = new FakeLobbyNetwork();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", TimeProvider.System, default);
        network.Unreachable = true;

        await using var guestTransport = GuestTransport(network.NewUser(), transport.Invite.LobbyId);
        var act = async () => await OnlineGuest.JoinAsync(guestTransport, "K7FQ2M", "Sam", "Yawg").WaitAsync(Wait);
        (await act.Should().ThrowAsync<OnlineConnectException>()).Which.Message.Should().Be(OnlineCopy.EpicUnreachable);
    }

    [Fact]
    public async Task HostLeavesLobbyOnDispose()
    {
        var network = new FakeLobbyNetwork();
        var (transport, host) = await HostAsync(network.NewUser(), LobbyVisibility.Public);
        var lobbyId = transport.Invite.LobbyId;
        network.Lobby(lobbyId).Should().NotBeNull();

        await host.DisposeAsync();

        network.Lobby(lobbyId).Should().BeNull("the host's lobby is gone once it stops hosting");
        (await LobbyBrowser.SearchAsync(network.NewUser(), default)).Should().BeEmpty();
    }

    [Fact]
    public async Task GuestLeavesLobbyOnDispose()
    {
        var network = new FakeLobbyNetwork();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "Brett", "K7FQ2M", TimeProvider.System, default);
        var peers = Accepted(transport);
        var guestUser = network.NewUser();
        var guestTransport = GuestTransport(guestUser, transport.Invite.LobbyId);
        await guestTransport.ConnectAsync(default).WaitAsync(Wait);
        await Eventually.True(() => peers.Count == 1);
        network.Members(transport.Invite.LobbyId).Should().Contain(guestUser.LocalUserId);

        await guestTransport.DisposeAsync();
        network.Members(transport.Invite.LobbyId).Should().NotContain(guestUser.LocalUserId);
    }

    [Fact]
    public void BucketHasNoLettersBeyondHex()
    {
        LobbyBrowser.Bucket.Should().MatchRegex(@"^majik/p\d+/[0-9a-f]{16}$");
        LobbyBrowser.Bucket.Should().Be($"majik/p{WireConstants.ProtocolVersion}/{BuildIdentity.CardPool}");
    }

    [Fact]
    public void SocketNameIsStableAndInTheAllowedAlphabet()
    {
        var a = LobbySocket.NameFor("0123456789abcdef0123456789abcdef");
        a.Should().MatchRegex("^[A-Za-z0-9]{32}$");
        LobbySocket.NameFor("0123456789abcdef0123456789abcdef").Should().Be(a);
        LobbySocket.NameFor("0123456789abcdef0123456789abcdee").Should().NotBe(a);
        LobbySocket.NameFor("").Should().MatchRegex("^[A-Za-z0-9]{32}$");
    }

    [Fact]
    public async Task AttributesSentToTheServiceAreOnlyNameHexDigitsAndFixedKeys()
    {
        var network = new FakeLobbyNetwork();
        await using var transport = await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "  Brett  ", "K7FQ2M", TimeProvider.System, default);
        var attributes = network.Lobby(transport.Invite.LobbyId)!.Attributes;
        attributes.Keys.Should().BeEquivalentTo([LobbyAttributes.Name, LobbyAttributes.Since, LobbyAttributes.Code, LobbyAttributes.State]);
        attributes[LobbyAttributes.Name].Should().Be("Brett", "the display name is cleaned as the handshake cleans it");
        attributes[LobbyAttributes.Since].Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$");
    }

    [Fact]
    public async Task HostNameMustBeAValidDisplayName()
    {
        var network = new FakeLobbyNetwork();
        var act = async () => await LobbyHostTransport.CreateAsync(network.NewUser(), LobbyVisibility.Public, "   ", "K7FQ2M", TimeProvider.System, default);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    /// <summary>Drains the host transport in the background, recording each peer it lets through.</summary>
    private static ConcurrentQueue<string> Accepted(IHostTransport transport)
    {
        var peers = new ConcurrentQueue<string>();
        _ = Task.Run(async () =>
        {
            await foreach (var peer in transport.AcceptAsync(default)) peers.Enqueue(peer.PeerId);
        });
        return peers;
    }

    private sealed class CountingGuest(IGuestTransport inner) : IGuestTransport
    {
        private int _opened;
        public int Opened => Volatile.Read(ref _opened);

        public async Task<Stream> ConnectAsync(CancellationToken ct)
        {
            var s = await inner.ConnectAsync(ct);
            Interlocked.Increment(ref _opened);
            return s;
        }
    }
}
