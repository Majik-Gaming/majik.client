using System.Text.Json;
using Majik.Client.Presentation.Match;
using Majik.Client.Session;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Tests;

public class CardMotionCuesTests
{
    private static EventDto E(long sequence, string type, object payload) =>
        new(Guid.NewGuid(), type, DateTime.UnixEpoch, JsonSerializer.SerializeToElement(payload), sequence);

    [Theory]
    [InlineData("Graveyard")]
    [InlineData("Exile")]
    public void TokenDeparture_HasNoCardOrPileAnimation_WhileLegacyCardDoes(string to)
    {
        var token = Guid.NewGuid();
        var card = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var cues = new CardMotionCues().Consume([
            E(1, "CardMovedEvent", new { cardId = token, ownerId, from = "Battlefield", to, isToken = true }),
            E(2, "CardMovedEvent", new { cardId = card, ownerId, from = "Battlefield", to }),
        ]);

        cues.Should().ContainSingle().Which.Members.Should().Equal(new CardMotionMember(2, card, ownerId, "Battlefield"));
    }

    [Fact]
    public void DeclarationAndWrathKeepGroupedMembersAndSeparateOnsets()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var player = Guid.NewGuid();
        var cues = new CardMotionCues().Consume([
            E(4, "AttackersDeclaredEvent", new { attackingPlayerId = player, attackers = new[] { new { attackerId = first }, new { attackerId = second } } }),
            E(5, "PermanentSacrificedEvent", new { cardId = first }),
            E(6, "CardMovedEvent", new { cardId = first, ownerId = player, from = "Battlefield", to = "Graveyard" }),
            E(7, "CardMovedEvent", new { cardId = second, ownerId = player, from = "Battlefield", to = "Graveyard" }),
        ]);

        cues.Select(c => (c.Identity, c.Kind, c.Onset, c.Sound)).Should().Equal(
            (new CueIdentity(CueOrigin.Event, 4), CardMotionKind.Attack, CardCueOnset.FirstStroke, null),
            (new CueIdentity(CueOrigin.Event, 6), CardMotionKind.ToGraveyard, CardCueOnset.FirstDrop, null));
        cues[0].Members.Should().Equal(new CardMotionMember(4, first, player, "Battlefield"),
            new CardMotionMember(4, second, player, "Battlefield"));
        cues[1].Members.Should().Equal(new CardMotionMember(6, first, player, "Battlefield"),
            new CardMotionMember(7, second, player, "Battlefield"));
    }

    [Theory]
    [InlineData("Hand")]
    [InlineData("Library")]
    [InlineData("Battlefield")]
    [InlineData("Stack")]
    [InlineData("Graveyard")]
    [InlineData("Command")]
    [InlineData("Sideboard")]
    public void ExileFromAnyZoneIncludesVisibleAndAnonymousMoves(string from)
    {
        var card = Guid.NewGuid();
        var player = Guid.NewGuid();
        var cue = new CardMotionCues().Consume([
            E(8, "CardMovedEvent", new { cardId = card, ownerId = player, from, to = "Exile" }),
            E(9, "CardMovedEvent", new { ownerId = player, hidden = true, from, to = "Exile" }),
        ]).Should().ContainSingle().Subject;
        cue.Kind.Should().Be(CardMotionKind.Exile);
        cue.Onset.Should().Be(CardCueOnset.FirstFold);
        cue.Sound.Should().BeNull();
        cue.Members.Should().Equal(new CardMotionMember(8, card, player, from),
            new CardMotionMember(9, null, player, from));
    }

    [Fact]
    public void BounceDiscardReturnAndAnEmptyDeclarationGiveNoCue()
    {
        var cardId = Guid.NewGuid();
        new CardMotionCues().Consume([
            E(1, "CardMovedEvent", new { cardId, from = "Battlefield", to = "Hand" }),
            E(2, "CardMovedEvent", new { cardId, from = "Hand", to = "Graveyard" }),
            E(3, "CardMovedEvent", new { cardId, from = "Exile", to = "Battlefield" }),
            E(4, "AttackersDeclaredEvent", new { attackers = Array.Empty<object>() }),
        ]).Should().BeEmpty();
    }

    [Fact]
    public void ShufflesUseOnlyThePublicSeatAndSelectTheEarliestRiffle()
    {
        var me = Guid.NewGuid();
        var other = Guid.NewGuid();
        var classifier = new CardMotionCues();
        var first = E(10, "LibraryShuffledEvent", new { playerId = me, cardCount = 2, reason = "Search" });
        var second = E(11, "LibraryShuffledEvent", new { playerId = other, cardCount = 94, reason = "Mulligan" });
        var cues = classifier.Consume([
            E(9, "LibraryShuffledEvent", new { hidden = true, playerId = me }), second, first, first,
            E(12, "UnknownEvent", new { }),
        ]);

        cues.Select(c => (c.Identity.Number, c.Kind, c.Onset, c.Sound)).Should().Equal(
            (10L, CardMotionKind.Shuffle, CardCueOnset.FirstEdgeSeparates, (CardCueSound?)CardCueSound.Riffle));
        cues[0].Members.Should().Equal(new CardMotionMember(10, null, me, "Library"),
            new CardMotionMember(11, null, other, "Library"));
        classifier.Consume([first, second, E(12, "LibraryShuffledEvent", new { playerId = me })]).Should().BeEmpty();
        classifier.Consume([E(13, "LibraryShuffledEvent", new { playerId = me })])
            .Should().ContainSingle().Which.Sound.Should().Be(CardCueSound.Riffle);
    }

    [Fact]
    public void OnlyTheFinalMoveOfAnIdentifiableCardCanStartADeparture()
    {
        var cardId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var cues = new CardMotionCues().Consume([
            E(1, "CardMovedEvent", new { cardId, ownerId, from = "Battlefield", to = "Graveyard" }),
            E(2, "CardMovedEvent", new { cardId, ownerId, from = "Graveyard", to = "Exile" }),
            E(3, "CardMovedEvent", new { cardId, ownerId, from = "Exile", to = "Command" }),
            E(4, "CardMovedEvent", new { ownerId, from = "Hand", to = "Exile" }),
            E(5, "CardMovedEvent", new { ownerId, from = "Library", to = "Exile" }),
        ]);
        cues.Should().ContainSingle().Which.Members.Should().Equal(
            new CardMotionMember(4, null, ownerId, "Hand"), new CardMotionMember(5, null, ownerId, "Library"));
    }

    [Fact]
    public void AHiddenMoveKeepsItsPublicDestinationAndDiscardsThePrivateIdentity()
    {
        var ownerId = Guid.NewGuid();
        IReadOnlyList<CardMotionCue> Project(Guid privateCard) => new CardMotionCues().Consume([
            E(1, "CardMovedEvent", new
            {
                cardId = privateCard, ownerId, hidden = true, from = "Hand", to = "Exile",
            }),
        ]);
        var first = Project(Guid.NewGuid());
        first.Should().ContainSingle().Which.Members.Should().Equal(new CardMotionMember(1, null, ownerId, "Hand"));
        first.Should().BeEquivalentTo(Project(Guid.NewGuid()));
    }

    [Theory]
    [InlineData(false, true, false, CardCueOnset.FirstEdgeSeparates)]
    [InlineData(true, true, false, CardCueOnset.BoardUpdate)]
    [InlineData(false, false, false, CardCueOnset.BoardUpdate)]
    [InlineData(false, true, true, null)]
    [InlineData(true, true, true, null)]
    public void PlaybackAndMotionShareOneBeat(bool reduced, bool anchor, bool muted, CardCueOnset? audibleOnset)
    {
        var classifier = new CardMotionCues();
        var shuffle = E(15, "LibraryShuffledEvent", new { playerId = Guid.NewGuid() });
        var cue = classifier.Consume([shuffle]).Should().ContainSingle().Subject;
        var playback = new RecordingPlayback();
        var motionAttempts = 0;
        CardCuePlayback.Present(cue, reduced, muted, motion =>
        {
            motion.Should().BeSameAs(cue);
            playback.Cues.Should().BeEmpty();
            motionAttempts++;
            return anchor;
        }, playback);

        motionAttempts.Should().Be(reduced ? 0 : 1);
        if (audibleOnset is { } onset)
            playback.Cues.Should().Equal(new CardCuePlayback(cue.Identity, onset, CardCueSound.Riffle));
        else
            playback.Cues.Should().BeEmpty();
        // Unmuting or getting an anchor on a redraw cannot replay what was already consumed.
        classifier.Consume([shuffle]).Should().BeEmpty();
    }

    [Fact]
    public void DeviceRecoveryStartsOnlyTheNextLiveBeatAndReportsEachOutageOnce()
    {
        var available = false;
        var heard = new RecordingPlayback();
        var outages = 0;
        var playback = new DeviceCardCuePlayback(() => available, heard.Play, () => outages++);
        var classifier = new CardMotionCues();
        var playerId = Guid.NewGuid();
        void Shuffle(long seq)
        {
            foreach (var cue in classifier.Consume([E(seq, "LibraryShuffledEvent", new { playerId })]))
                CardCuePlayback.Present(cue, false, false, _ => true, playback);
        }

        Shuffle(1);
        Shuffle(2);
        available = true;
        Shuffle(2);
        Shuffle(3);
        available = false;
        Shuffle(4);
        available = true;
        Shuffle(5);
        outages.Should().Be(2);
        heard.Cues.Select(c => c.Identity.Number).Should().Equal(3, 5);
    }

    [Fact]
    public void HeadlessConsumesTheSameDecisionAndNeverReplaysItOnAnotherSink()
    {
        var classifier = new CardMotionCues();
        var shuffle = E(1, "LibraryShuffledEvent", new { playerId = Guid.NewGuid() });
        var cue = classifier.Consume([shuffle]).Should().ContainSingle().Subject;
        CardCuePlayback.Present(cue, true, false, _ => throw new InvalidOperationException(),
            SilentCardCuePlayback.Instance);
        classifier.Consume([shuffle]).Should().BeEmpty();
    }

    [Fact]
    public async Task TwoFilteredGuestSeatsSeeTheSamePublicShufflesWithDifferentPrivateHands()
    {
        var decks = BuiltInDecks.CommanderNames;
        await using var host = GameHost.Start(new GameHostOptions([
            new("Host", decks[0]), new("Guest A", decks[0]), new("Guest B", decks[1]),
        ], 13, FirstSeat: 0) { Format = MatchFormat.Commander });
        var first = host.SessionFor(1);
        var second = host.SessionFor(2);
        using var opening = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        async Task<List<EventDto>> UntilMulligan(IGameSession session)
        {
            var events = new List<EventDto>();
            while (true)
            {
                if (!session.TryDequeue(out var message))
                    await Task.Delay(10, opening.Token);
                else if (message is EventMessage e)
                    events.Add(e.Event);
                else if (message is PromptMessage p)
                {
                    p.Prompt.ExpectedKinds.Should().Contain(nameof(MulliganCommand));
                    return events;
                }
            }
        }

        // All libraries are shuffled first, then opening hands are dealt seat by seat.
        var hostSeat = host.SessionFor(0);
        await UntilMulligan(hostSeat);
        (await hostSeat.SubmitAsync(new MulliganCommand(Keep: true))).Accepted.Should().BeTrue();
        var a = await UntilMulligan(first);
        (await first.SubmitAsync(new MulliganCommand(Keep: true))).Accepted.Should().BeTrue();
        var b = await UntilMulligan(second);

        static IEnumerable<string> Hand(IGameSession session) => session.GetState()!.Players
            .Single(p => p.Id == session.ViewerId).Hand.Cards.Select(c => c.Name);
        Hand(first).Should().HaveCount(7).And.NotEqual(Hand(second));
        Hand(second).Should().HaveCount(7);
        a.Where(e => e.Type == "LibraryShuffledEvent").Should().HaveCount(3);
        b.Where(e => e.Type == "LibraryShuffledEvent").Should().HaveCount(3);
        var firstCues = new CardMotionCues().Consume(a);
        var secondCues = new CardMotionCues().Consume(b);
        firstCues.Should().BeEquivalentTo(secondCues, options => options.WithStrictOrdering());

        static List<CardCuePlayback> Hear(IReadOnlyList<CardMotionCue> cues)
        {
            var playback = new RecordingPlayback();
            foreach (var cue in cues) CardCuePlayback.Present(cue, true, false, _ => false, playback);
            return playback.Cues;
        }

        var heard = Hear(firstCues);
        heard.Should().ContainSingle().Which.Sound.Should().Be(CardCueSound.Riffle);
        Hear(secondCues).Should().Equal(heard);
    }

    private sealed class RecordingPlayback : ICardCuePlayback
    {
        public List<CardCuePlayback> Cues { get; } = [];
        public void Play(CardCuePlayback cue) => Cues.Add(cue);
    }
}
