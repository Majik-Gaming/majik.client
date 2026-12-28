using System.Net;
using Majik.Client.Session.Online;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Session.Tests.Online;

public sealed class InviteTests
{
    [Theory]
    [InlineData("100.101.1.2:42420#K7FQ2M", "100.101.1.2", 42420, "K7FQ2M")]
    [InlineData("  majik://100.101.1.2:5000#k7fq-2m/ ", "100.101.1.2", 5000, "K7FQ2M")]
    [InlineData("[fd7a:115c::1]:42420#K7FQ2M", "fd7a:115c::1", 42420, "K7FQ2M")]
    [InlineData("fd7a:115c::1#K7FQ2M", "fd7a:115c::1", Invite.DefaultPort, "K7FQ2M")]
    [InlineData("friend.example.net#K7FQ2M", "friend.example.net", Invite.DefaultPort, "K7FQ2M")]
    [InlineData("10.0.0.5:42420#K7FQ2O", "10.0.0.5", 42420, "K7FQ20")]
    public void Parses(string text, string host, int port, string code)
    {
        Invite.TryParse(text, out var invite, out var error).Should().BeTrue(error);
        invite.Should().Be(new Invite(host, port, code));
    }

    [Theory]
    [InlineData("100.101.1.2:42420#K7FQ2M")]
    [InlineData("[fd7a:115c::1]:42420#K7FQ2M")]
    public void FormatsAndParsesBack(string text)
    {
        Invite.TryParse(text, out var invite, out _).Should().BeTrue();
        invite!.ToString().Should().Be(text);
    }

    [Theory]
    [InlineData("100.101.1.2:42420", "no code")]
    [InlineData("100.101.1.2:0#K7FQ2M", "port")]
    [InlineData("100.101.1.2:65536#K7FQ2M", "port")]
    [InlineData("100.101.1.2:42420#K7FQ", "code")]
    [InlineData("100.101.1.2:42420#K7FQ2U", "code")]
    [InlineData("#K7FQ2M", "address")]
    [InlineData("", "no code")]
    public void RefusesWithAReason(string text, string about)
    {
        Invite.TryParse(text, out var invite, out var error).Should().BeFalse();
        invite.Should().BeNull();
        error.Should().Contain(about);
    }

    [Fact]
    public void JoinCodes_AreSixUnambiguousCharacters_AndDistinct()
    {
        var codes = Enumerable.Range(0, 1000).Select(_ => JoinCode.New()).ToList();
        codes.Should().OnlyContain(c => c.Length == 6 && c.All(ch => JoinCode.Alphabet.Contains(ch)));
        codes.Should().OnlyContain(c => !c.Any(ch => "ILOU".Contains(ch)));
        codes.Distinct().Count().Should().BeGreaterThan(995);
    }

    [Theory]
    [InlineData("K7FQ2M", "k7fq-2m", true)]
    [InlineData("K7FQ20", "K7FQ2O", true)]
    [InlineData("K7FQ2M", "K7FQ2N", false)]
    [InlineData("K7FQ2M", "K7FQ2", false)]
    public void CodesMatch(string expected, string given, bool match) => JoinCode.Matches(expected, given).Should().Be(match);

    [Fact]
    public void BuildIdentity_IsStableAndNonEmpty()
    {
        BuildIdentity.BuildId.Should().NotBeNullOrWhiteSpace();
        BuildIdentity.CardPool.Should().HaveLength(16).And.Be(BuildIdentity.CardPool);
        BuildIdentity.Short("0.1.0+9bb879afd6f7aaaa").Should().Be("0.1.0+9bb879a");
    }
}

public sealed class HandshakeTests
{
    private const string Code = "K7FQ2M";
    private static readonly string[] Decks = ["Burn", "Yawg"];

    private static Hello Good(string? code = null, string name = "Sam", string deck = "Burn", int protocol = WireConstants.ProtocolVersion, string? build = null) =>
        new(protocol, build ?? BuildIdentity.BuildId, BuildIdentity.CardPool, code ?? Code, name, deck);

    private static Refused? Check(Hello h, bool full = false) => Handshake.Check(h, Code, full, BuildIdentity.BuildId, BuildIdentity.CardPool, Decks, MatchFormat.Modern);

    [Fact]
    public void AGoodHello_IsAdmitted() => Check(Good()).Should().BeNull();

    [Fact]
    public void LowerCaseCode_IsAdmitted() => Check(Good(code: "k7fq-2m")).Should().BeNull();

    [Theory]
    [MemberData(nameof(Refusals))]
    public void EachRefusal_HasItsReasonAndText(Hello hello, bool full, RefusalReason reason, string text)
    {
        var refused = Check(hello, full);
        refused.Should().NotBeNull();
        refused!.Reason.Should().Be(reason);
        refused.Text.Should().Be(text);
    }

    [Fact]
    public void WrongCode_IsCheckedBeforeTheVersion_SoAProbeLearnsNothing() =>
        Check(Good(code: "AAAAAA", build: "0.0.1+old"))!.Reason.Should().Be(RefusalReason.WrongCode);

    public static TheoryData<Hello, bool, RefusalReason, string> Refusals() => new()
    {
        { Good(code: "AAAAAA"), false, RefusalReason.WrongCode, "That invite code is not right. Ask your friend for the invite again." },
        { Good(protocol: 99), false, RefusalReason.VersionMismatch, $"You and your friend have different versions of Majik. Both of you need {BuildIdentity.Short(BuildIdentity.BuildId)}." },
        { Good(build: "0.0.1+old"), false, RefusalReason.VersionMismatch, $"You and your friend have different versions of Majik. Both of you need {BuildIdentity.Short(BuildIdentity.BuildId)}." },
        { Good() with { CardPool = "0123456789abcdef" }, false, RefusalReason.VersionMismatch, $"You and your friend both have Majik {BuildIdentity.Short(BuildIdentity.BuildId)}, but the files differ. Both of you should install the same download again." },
        { Good(build: "0.0.1+old") with { CardPool = "0123456789abcdef" }, false, RefusalReason.VersionMismatch, $"You and your friend have different versions of Majik. Both of you need {BuildIdentity.Short(BuildIdentity.BuildId)}." },
        { Good(deck: "NoSuchDeck"), false, RefusalReason.UnknownDeck, "The host does not have that deck." },
        { Good(), true, RefusalReason.GameFull, "That game already has two players." },
        { Good(name: "   "), false, RefusalReason.BadName, "Choose a name of 1 to 24 letters." },
        { Good(name: new string('a', 25)), false, RefusalReason.BadName, "Choose a name of 1 to 24 letters." },
        { Good(name: "Sam\u0007"), false, RefusalReason.BadName, "Choose a name of 1 to 24 letters." },
    };

    [Fact]
    public async Task GarbageOrSilentPeer_IsDroppedWithinHandshakeTimeout_AndHostStillAcceptsTheFriend()
    {
        var time = new FakeTimeProvider();
        var stranger = TestDuplex.Create();
        var strangerHost = new Connection(stranger.A, time, guardFloods: true, WireConstants.MaxHelloBytes);
        var strangerFirst = Handshake.FirstMessageAsync(strangerHost, strangerHost.StartInbox(), time, default);
        await stranger.B.WriteAsync(new byte[] { 0x13, 0x37, 0x42 }); // three bytes, then silence

        var friend = TestDuplex.Create();
        var friendHost = new Connection(friend.A, time, guardFloods: true, WireConstants.MaxHelloBytes);
        var friendFirst = Handshake.FirstMessageAsync(friendHost, friendHost.StartInbox(), time, default);
        var guest = new Connection(friend.B, time, guardFloods: false);
        var guestInbox = guest.StartInbox();
        guest.TrySend(Good());
        (await friendFirst.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeOfType<Hello>();

        time.Advance(TimeSpan.FromSeconds(9));
        await Task.Delay(50);
        strangerFirst.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(2));
        (await strangerFirst.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeNull();
        await Eventually.True(() => strangerHost.IsClosed);
        friendHost.IsClosed.Should().BeFalse();
        await guest.DisposeAsync();
        await friendHost.DisposeAsync();
    }

    [Fact]
    public async Task OversizeHello_ClosesWithoutReadingIt()
    {
        var time = new FakeTimeProvider();
        var link = TestDuplex.Create();
        var host = new Connection(link.A, time, guardFloods: true, WireConstants.MaxHelloBytes);
        var first = Handshake.FirstMessageAsync(host, host.StartInbox(), time, default);
        await link.B.WriteAsync(new byte[] { 0x00, 0x10, 0x00, 0x00 }); // announces 1 MiB
        (await first.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeNull();
        host.Reason.Should().Be(CloseReason.ProtocolError);
    }

    [Fact]
    public async Task GuestSeesTheRefusalText()
    {
        var time = new FakeTimeProvider();
        var link = TestDuplex.Create();
        var host = new Connection(link.A, time, guardFloods: true, WireConstants.MaxHelloBytes);
        var hostInbox = host.StartInbox();
        var guest = new Connection(link.B, time, guardFloods: false);
        var opening = Handshake.OpenAsync(guest, guest.StartInbox(), Good(code: "AAAAAA"), time, default);

        var hello = (Hello)(await Handshake.FirstMessageAsync(host, hostInbox, time, default))!;
        await Handshake.RefuseAsync(host, Check(hello)!);

        var act = async () => await opening.WaitAsync(TimeSpan.FromSeconds(5));
        (await act.Should().ThrowAsync<OnlineRefusedException>())
            .Which.Message.Should().Be("That invite code is not right. Ask your friend for the invite again.");
    }

    [Fact]
    public async Task GuestGetsWelcome()
    {
        var time = new FakeTimeProvider();
        var link = TestDuplex.Create();
        var host = new Connection(link.A, time, guardFloods: true, WireConstants.MaxHelloBytes);
        var hostInbox = host.StartInbox();
        var guest = new Connection(link.B, time, guardFloods: false);
        var opening = Handshake.OpenAsync(guest, guest.StartInbox(), Good(), time, default);
        (await Handshake.FirstMessageAsync(host, hostInbox, time, default)).Should().BeOfType<Hello>();
        var welcome = new Welcome(Guid.NewGuid(), "Brett", "Yawg", "token", "modern");
        host.TrySend(welcome);
        (await opening.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(welcome);
        await guest.DisposeAsync();
        await host.DisposeAsync();
    }
}
