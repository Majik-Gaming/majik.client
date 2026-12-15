using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using static Majik.Client.Presentation.Tests.Fixtures;

namespace Majik.Client.Presentation.Tests;

/// <summary>#164: a reveal or look the viewer is shown waits for an acknowledgement; it never times out.</summary>
public class RevealNoticeTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();

    private readonly FakeSession _session = new(Me);
    private readonly MatchViewModel _vm;

    public RevealNoticeTests()
    {
        _session.State = State(Me, Player(Me, "Alice"), Player(Bot, "Bot — Burn"));
        _vm = new MatchViewModel(_session, CardInfoService.Shared);
    }

    private void Reveal(Guid owner, string name, string from = "Hand", Guid[]? viewers = null, bool hidden = false) =>
        _session.Event("CardRevealedEvent", hidden
            ? new { cardId = Guid.Empty, cardName = "(hidden)", playerId = owner, from, reason = "x", viewerIds = viewers, hidden = true }
            : new { cardId = Guid.NewGuid(), cardName = name, playerId = owner, from, reason = "x", viewerIds = viewers });

    [Fact]
    public void ARevealOfTheOpponentsCard_WaitsForAnAcknowledgement()
    {
        Reveal(Bot, "Lightning Bolt");
        _vm.Pump();

        var notice = _vm.Reveals.Current!;
        notice.Kind.Should().Be(RevealKind.Reveal);
        notice.PlayerId.Should().Be(Bot);
        notice.From.Should().Be("Hand");
        notice.Cards.Select(c => c.Name).Should().Equal("Lightning Bolt");
    }

    [Fact]
    public void ItStaysThroughLaterPumpsUntilAcknowledged()
    {
        Reveal(Bot, "Lightning Bolt");
        _vm.Pump();
        for (var i = 0; i < 100; i++) _vm.Pump();

        _vm.Reveals.Current.Should().NotBeNull();
        _vm.AcknowledgeReveal();
        _vm.Reveals.Current.Should().BeNull();
    }

    [Fact]
    public void ARevealedHand_IsOneNotice_WithEveryCard()
    {
        Reveal(Bot, "Lightning Bolt");
        Reveal(Bot, "Goblin Guide");
        Reveal(Bot, "Mountain");
        _vm.Pump();

        _vm.Reveals.Count.Should().Be(1);
        _vm.Reveals.Current!.Cards.Select(c => c.Name).Should().Equal("Lightning Bolt", "Goblin Guide", "Mountain");
    }

    [Fact]
    public void CardsOfAnotherPileOrPlayer_AreAnotherNotice_ShownOneAfterTheOther()
    {
        Reveal(Bot, "Lightning Bolt");
        Reveal(Me, "Mountain", "Library");
        _vm.Pump();

        _vm.Reveals.Count.Should().Be(2);
        _vm.Reveals.Current!.PlayerId.Should().Be(Bot);
        _vm.AcknowledgeReveal();
        _vm.Reveals.Current!.PlayerId.Should().Be(Me);
        _vm.AcknowledgeReveal();
        _vm.Reveals.Current.Should().BeNull();
    }

    [Fact]
    public void ALookAtYourLibrary_IsALookNotice()
    {
        Reveal(Me, "Island", "Library", viewers: [Me]);
        _vm.Pump();

        _vm.Reveals.Current!.Kind.Should().Be(RevealKind.Look);
        _vm.Reveals.Current.Cards.Single().Name.Should().Be("Island");
    }

    [Fact]
    public void AReveal_TheViewerCannotSee_ShowsNothing()
    {
        Reveal(Bot, "", "Library", viewers: [Bot], hidden: true);
        _vm.Pump();

        _vm.Reveals.Current.Should().BeNull();
    }

    [Fact]
    public void ALookOnlyTheOpponentMaySee_ShowsNothing_EvenWhenSentUnmasked()
    {
        Reveal(Bot, "Secret Card", "Library", viewers: [Bot]);
        _vm.Pump();

        _vm.Reveals.Current.Should().BeNull();
    }

    [Fact]
    public void Acknowledging_WithNothingShown_DoesNothing()
    {
        _vm.AcknowledgeReveal();
        _vm.Reveals.Current.Should().BeNull();
    }

    [Fact]
    public void AMoreCardInTheSameRevealLaterWhileShown_JoinsTheShownNotice_AndChangesItsVersion()
    {
        Reveal(Bot, "Lightning Bolt");
        _vm.Pump();
        var before = _vm.Reveals.Version;
        Reveal(Bot, "Goblin Guide");
        _vm.Pump();

        _vm.Reveals.Count.Should().Be(1);
        _vm.Reveals.Version.Should().NotBe(before);
        _vm.Reveals.Current!.Cards.Should().HaveCount(2);
    }


    [Fact]
    public void TheRevealsAtTheEndOfTheGame_AreNoNotice_ButAreKeptForTheGameOverScreen()
    {
        // Majik-Gaming/majik#6020: every face-down object is shown once the game ends, with the known id in
        // cardId and the card's own id in revealedCardId.
        var mineKnown = Guid.NewGuid();
        var theirsAlias = Guid.NewGuid();
        _session.Event("CardRevealedEvent", new { cardId = mineKnown, cardName = "Gurmag Angler", playerId = Me, from = "Battlefield", reason = "GameEnd", revealedCardId = Guid.NewGuid() });
        _session.Event("CardRevealedEvent", new { cardId = theirsAlias, cardName = "Grizzly Bears", playerId = Bot, from = "Battlefield", reason = "GameEnd", revealedCardId = Guid.NewGuid() });
        _session.Event("CardRevealedEvent", new { cardId = theirsAlias, cardName = "Grizzly Bears", playerId = Bot, from = "Battlefield", reason = "GameEnd", revealedCardId = Guid.NewGuid() });
        _session.End(Majik.Client.Session.GameOutcome.Won, Me);
        _vm.Pump();

        _vm.Reveals.Current.Should().BeNull("a modal in front of the result would only hide it");
        _vm.Reveals.EndReveals.Select(r => (r.PlayerId, r.Name)).Should().Equal((Me, "Gurmag Angler"), (Bot, "Grizzly Bears"));
        var recap = _vm.Recap(200)!;
        recap.EndRevealLine(_vm.View).Should().Be("Face-down cards turned up at the end: your Gurmag Angler, Bot's Grizzly Bears.");
    }

    [Fact]
    public void GameEndOnlyNamesPublicRevealsOfSpellsAndPermanents()
    {
        var secret = new { playerId = Bot, cardId = Guid.NewGuid(), revealedCardId = Guid.NewGuid(),
            cardName = "Secret", from = "Battlefield", reason = "GameEnd", viewerIds = (Guid[]?)null, hidden = false };
        _session.Event("CardRevealedEvent", secret with { viewerIds = [Bot] });
        _session.Event("CardRevealedEvent", secret with { hidden = true });
        _session.Event("CardRevealedEvent", secret with { from = "Exile" });
        _session.Event("CardRevealedEvent", secret with { revealedCardId = Guid.Empty });
        _session.Event("CardRevealedEvent", secret with { from = "Stack", cardName = "Air Elemental" });
        _session.End(Majik.Client.Session.GameOutcome.Won, Me);
        _vm.Pump();

        _vm.Log.Should().NotContain(l => l.Text.Contains("Secret", StringComparison.Ordinal));
        _vm.Reveals.Current.Should().BeNull();
        _vm.Recap(200)!.EndRevealLine(_vm.View).Should().Be("Face-down cards turned up at the end: Bot's Air Elemental.");
    }

    [Fact]
    public void AGameWithNoFaceDownCard_HasNoEndRevealLine()
    {
        _session.End(Majik.Client.Session.GameOutcome.Won, Me);
        _vm.Pump();
        _vm.Recap(200)!.EndRevealLine(_vm.View).Should().BeNull();
    }

    [Fact]
    public void AnOrdinaryReveal_StillWaitsForAnAcknowledgement_WhateverItsReasonIs()
    {
        _session.Event("CardRevealedEvent", new { cardId = Guid.NewGuid(), cardName = "Lightning Bolt", playerId = Bot, from = "Hand", reason = "Reveal" });
        _vm.Pump();
        _vm.Reveals.Current.Should().NotBeNull();
        _vm.Reveals.EndReveals.Should().BeEmpty();
    }
}
