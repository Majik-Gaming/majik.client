using Majik.Client.Session.Online;
using Majik.Client.Session.Scripting;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests.Online;

[Collection(EngineSessionCollection.Name)]
public sealed class CardNameOnlineTests
{
    [Fact]
    public async Task GuestNamesACard_TheHostSeesOnlyTheWaitAndTheAcceptedName()
    {
        const string needle = "Pithing Needle";
        const string seen = "Goblin Guide";
        const string chosen = "Lightning Bolt";
        var decks = Seat.Cards([seen, .. Enumerable.Repeat("Mountain", 59)],
            [needle, .. Enumerable.Repeat("Plains", 59)]);
        var hooks = new SessionTestHooks(
            ConfigureFacade: f =>
            {
                PlacedGame.Place(f, Seat.Alice, [(seen, ZoneType.Battlefield)]);
                PlacedGame.Place(f, Seat.Bob, [(needle, ZoneType.Hand), ("Plains", ZoneType.Battlefield)]);
            },
            DeckCards: decks);
        await using var host = GameHost.Start(new GameHostOptions(
            [new SeatOptions("Alice", "Burn"), new SeatOptions("Bob", "Burn")], Seed: 1, FirstSeat: Seat.Bob),
            hooks);
        var (link, remote, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        await using var forwarder = link;
        await using var guest = remote;
        var alice = host.SessionFor(Seat.Alice);
        var observer = new SessionProbe(alice);
        var answerer = new SimplePromptAnswerer();

        var watching = ObserverWaits();
        var question = await GuestReachesCardName();

        question.CardNameView!.NonlandOnly.Should().BeFalse();
        question.CardNameView.Suggested.Should().Contain(seen);
        answerer.Answer(question, guest.GetState()!).Should().Be(new ChooseCardNameCommand(seen) { PlayerId = guest.ViewerId });
        (await watching).PlayerId.Should().Be(guest.ViewerId);
        observer.Seen.OfType<PromptMessage>().Should().OnlyContain(p => p.Prompt.PlayerId == alice.ViewerId);

        var rejected = await guest.SubmitAsync(new ChooseCardNameCommand("Definitely No Such Card"));
        rejected.Accepted.Should().BeFalse();
        rejected.RejectionReason.Should().Be("No card has that name.");
        observer.Drain();
        observer.Seen.OfType<AwaitingCardNameMessage>().Should().ContainSingle();
        ChosenName(alice).Should().BeNull();

        (await guest.SubmitAsync(new ChooseCardNameCommand(chosen))).Accepted.Should().BeTrue();
        observer.WaitFor<AwaitingCardNameMessage>(message => message.PlayerId == null);
        await Eventually.True(() => ChosenName(guest) == chosen && ChosenName(alice) == chosen);

        string? ChosenName(IGameSession seat) => seat.GetState()?.Players.SelectMany(p => p.Battlefield.Cards)
            .SingleOrDefault(card => card.Name == needle)?.ChosenCardName;

        async Task<AwaitingCardNameMessage> ObserverWaits()
        {
            while (true)
            {
                var message = await Task.Run(() => observer.WaitFor<SessionMessage>(m => m is PromptMessage or AwaitingCardNameMessage));
                if (message is AwaitingCardNameMessage waiting) return waiting;
                var prompt = ((PromptMessage)message).Prompt;
                (await alice.SubmitAsync(new SimplePromptAnswerer().Answer(prompt, alice.GetState()!))).Accepted.Should().BeTrue();
            }
        }

        async Task<PromptDto> GuestReachesCardName()
        {
            var cast = false;
            while (true)
            {
                PromptDto? next = null;
                await Eventually.True(() =>
                {
                    while (guest.TryDequeue(out var message))
                    {
                        if (message is PromptMessage p) { next = p.Prompt; return true; }
                        if (message is EndedMessage end)
                            throw new InvalidOperationException($"Guest game ended before the name prompt ({end.Outcome}): {end.FaultText}");
                    }
                    return false;
                }, "the guest needs a prompt");
                var prompt = next!;
                if (prompt.CardNameView != null) return prompt;

                var state = guest.GetState()!;
                var id = state.Players.Single(p => p.Id == guest.ViewerId).Hand.Cards.SingleOrDefault(c => c.Name == needle)?.InstanceId;
                var command = answerer.Answer(prompt, state);
                if (!cast && id is Guid card && prompt.LegalActions?.CastableCardIds.Contains(card) == true)
                {
                    command = new CastSpellCommand(card, [], null, null);
                    cast = true;
                }
                (await guest.SubmitAsync(command)).Accepted.Should().BeTrue();
            }
        }
    }
}
