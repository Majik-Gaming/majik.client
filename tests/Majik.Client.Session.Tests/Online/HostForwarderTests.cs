using Majik.Client.Session.Online;
using Majik.Client.Session.Scripting;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Session.Tests.Online;

[Collection(EngineSessionCollection.Name)]
public sealed class HostForwarderTests
{
    [Fact]
    public async Task GuestReceivesASnapshotRefreshWithoutAnEventOrPrompt()
    {
        await using var host = GameHost.Start(new GameHostOptions(
            [new SeatOptions("Alice", "Burn"), new SeatOptions("Bob", "Burn")], Seed: 1, FirstSeat: Seat.Alice));
        new SessionProbe(host.SessionFor(Seat.Alice)).NextPrompt();
        var (link, remote, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        await using var forwarder = link;
        await using var guest = remote;
        await Eventually.True(() => guest.GetState() != null, "the initial batch has arrived");

        host.Seated(Seat.Bob).Enqueue(SnapshotChangedMessage.Instance);
        await Eventually.True(() =>
        {
            while (guest.TryDequeue(out var message))
                if (message is SnapshotChangedMessage) return true;
            return false;
        }, "a state-only batch wakes the guest's message consumer");
    }

    [Fact]
    public async Task Guest_NeverDequeuesAPromptWhoseStateHasNotArrived_AndPlaysAWholeGame()
    {
        await using var host = TwoSeatGame.StartHost("Burn", "Yawg", 1);
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        var problems = new List<string>();
        var aliceTask = TwoSeatGame.PlaySeatAsync(host.SessionFor(Seat.Alice), new SimplePromptAnswerer(AnswerPolicy.Active));
        var bob = await TwoSeatGame.PlaySeatAsync(guest, new SimplePromptAnswerer(AnswerPolicy.Active), (prompt, state) =>
        {
            if (state == null) { problems.Add("prompt without state"); return; }
            var ids = state.Players.SelectMany(p => new[] { p.Hand, p.Battlefield, p.Graveyard, p.Exile }.SelectMany(z => z.Cards))
                .Select(c => c.InstanceId).ToHashSet();
            if (prompt.LibraryView == null && prompt.RevealView == null)
                foreach (var c in prompt.Candidates ?? [])
                    if (!ids.Contains(c.InstanceId)) problems.Add($"candidate {c.Name} not in the state");
        });
        var alice = await aliceTask;
        alice.Problems.Should().BeEmpty();
        bob.Problems.Should().BeEmpty();
        problems.Should().BeEmpty();
        bob.Ended.Should().NotBeNull();
        alice.Ended.Should().NotBeNull();
        await guest.DisposeAsync();
        await forwarder.DisposeAsync();
    }

    [Fact]
    public async Task GuestCommandForAlice_IsRejected_AndNothingChanges()
    {
        await using var host = TwoSeatGame.StartHost("Burn", "Yawg", 2);
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        await Eventually.True(() => guest.GetState() != null);
        var result = await guest.SubmitAsync(new PassPriorityCommand { PlayerId = host.PlayerId(Seat.Alice) });
        result.Accepted.Should().BeFalse();
        result.RejectionReason.Should().Contain("not the local player");
        host.SessionFor(Seat.Alice).TryDequeue(out var m).Should().BeTrue();
        m.Should().NotBeOfType<EndedMessage>("Alice did not concede");
        await guest.DisposeAsync();
        await forwarder.DisposeAsync();
    }

    [Fact]
    public async Task AliceHandAndLibrary_AreMaskedInEveryGuestState()
    {
        await using var host = TwoSeatGame.StartHost("Yawg", "Burn", 3);
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        var alice = host.PlayerId(Seat.Alice);
        var leaks = new List<string>();
        var aliceTask = TwoSeatGame.PlaySeatAsync(host.SessionFor(Seat.Alice), new SimplePromptAnswerer(AnswerPolicy.Active));
        await TwoSeatGame.PlaySeatAsync(guest, new SimplePromptAnswerer(AnswerPolicy.Active), (_, state) =>
        {
            var her = state?.Players.Single(p => p.Id == alice);
            if (her == null) return;
            foreach (var c in her.Hand.Cards.Where(c => !c.IsRevealed && c.Name != "(hidden)")) leaks.Add($"hand: {c.Name}");
        });
        await aliceTask;
        leaks.Should().BeEmpty();
        await guest.DisposeAsync();
        await forwarder.DisposeAsync();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GuestConcedesAtAPrompt_GuestGetsLossAndLeaves(int seats)
    {
        List<SeatOptions> table = [new("Alice", "Burn"), new("Bob", "Yawg")];
        if (seats == 3) table.Add(new SeatOptions("Bot", "Burn", SeatController.Bot));
        var clock = new FakeTimeProvider();
        await using var host = GameHost.Start(new GameHostOptions(table, Seed: 4, FirstSeat: Seat.Bob),
            new SessionTestHooks(Time: clock));
        var (link, remote, _) = TwoSeatGame.Remote(host, clock);
        await using var forwarder = link;
        await using var guest = remote;
        await Eventually.True(() =>
        {
            while (guest.TryDequeue(out var message))
                if (message is PromptMessage) return true;
            return false;
        });

        await guest.ConcedeAsync();
        var bobEnd = await EndOf(guest);
        bobEnd.Outcome.Should().Be(GameOutcome.Lost);
        bobEnd.FaultText.Should().BeNull();
        await forwarder.EndSettled.WaitAsync(SessionProbe.DefaultTimeout);
        await forwarder.Completion.WaitAsync(SessionProbe.DefaultTimeout);
        guest.State.Should().Be(ConnectionState.Ended);
        forwarder.State.Should().Be(ConnectionState.Ended);
        (await guest.SubmitAsync(new MulliganCommand(Keep: true))).Accepted.Should().BeFalse();

        var alice = host.SessionFor(Seat.Alice);
        var probe = new SessionProbe(alice);
        if (seats == 2)
        {
            probe.WaitFor<EndedMessage>().Outcome.Should().Be(GameOutcome.Won);
        }
        else
        {
            var prompt = probe.NextPrompt();
            (await alice.SubmitAsync(new SimplePromptAnswerer().Answer(prompt.Prompt, alice.GetState()!)))
                .Accepted.Should().BeTrue();
            probe.NextPrompt(); // The host still receives prompts after the guest's link closes.
        }
        probe.Seen.OfType<EventMessage>().Where(e => e.Event.Type == "PlayerLostEvent")
            .Should().ContainSingle().Which.Event.Payload.GetProperty("playerId").GetGuid().Should().Be(guest.ViewerId);
        alice.GetState()!.Players.Single(p => p.Id == guest.ViewerId).HasLost.Should().BeTrue();
    }

    [Fact]
    public async Task ConnectionCut_WithNoGrace_EndsBothSides_NoHang()
    {
        await using var host = TwoSeatGame.StartHost("Burn", "Yawg", 5);
        var (forwarder, guest, link) = TwoSeatGame.Remote(host, TimeProvider.System);
        await Eventually.True(() => guest.GetState() != null);
        link.CutNow();
        (await EndOf(guest)).FaultText.Should().Be("The connection to the host was lost.");
        (await EndOf(host.SessionFor(Seat.Alice))).Outcome.Should().Be(GameOutcome.Won);
        forwarder.EndText.Should().Be("Bob left the game.");
        await forwarder.DisposeAsync();
    }

    [Fact]
    public async Task HostQuits_GuestEndsAtOnce()
    {
        await using var host = TwoSeatGame.StartHost("Burn", "Yawg", 6);
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, new FakeTimeProvider(), grace: TimeSpan.FromSeconds(90));
        await Eventually.True(() => guest.GetState() != null);
        await forwarder.DisposeAsync();
        (await EndOf(guest)).FaultText.Should().Be("The host left the game.");
        guest.EndText.Should().Be("The host left the game.");
    }

    internal static async Task<EndedMessage> EndOf(IGameSession session)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until)
        {
            if (session.TryDequeue(out var m) && m is EndedMessage e) return e;
            await Task.Delay(5);
        }
        throw new TimeoutException("No end of game.");
    }
}
