using Majik.Client.Session;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

/// <summary>#183: what deck select offers and says when a deck is illegal in the chosen format,
/// and what a card's preview says. The verdicts are given here; the engine's are Session's.</summary>
public sealed class FormatOfferTests
{
    private static readonly DeckAvailability Burn = DeckAvailability.Whole("Burn");
    private static readonly DeckAvailability Yawg = DeckAvailability.Whole("Yawg");
    private static readonly DeckAvailability Prowess = DeckAvailability.Whole("Prowess") with
    {
        Illegal = new IllegalInFormat("Legacy", ["Expressive Iteration: banned in Legacy", "main deck has 59 cards; minimum 60"]),
    };

    private static readonly IReadOnlyList<DeckAvailability> Decks = [Burn, Yawg, Prowess];

    [Fact]
    public void AnIllegalDeck_IsMarkedWithTheReason()
    {
        DeckOffer.Reason(Prowess).Should().Be("Not legal in Legacy");
        DeckOffer.Problems(Prowess).Should().Be("Expressive Iteration: banned in Legacy · 1 more");
        DeckOffer.Detail(Prowess).Should().Be(
            "Not legal in Legacy\nExpressive Iteration: banned in Legacy\nmain deck has 59 cards; minimum 60");
    }

    [Fact]
    public void ADeckThatIsNotAvailableEither_SaysThatFirst_AndKeepsTheFormatReason()
    {
        // It can't be played in any format yet, so that is its line; the format's reason is not lost.
        var deck = DeckAvailability.Short("Prowess", 25, 60, new RefusedDeckCard("Mutagenic Growth", 4, "reason", false))
            with { Illegal = new IllegalInFormat("Legacy", ["Expressive Iteration: banned in Legacy"]) };

        DeckOffer.Reason(deck).Should().Be("Not available yet: 25 of 60 cards are playable");
        DeckOffer.Problems(deck).Should().Be("Expressive Iteration: banned in Legacy");
        DeckOffer.Detail(deck).Should().Be(
            "Not available yet: 25 of 60 cards are playable\nWaiting on:\n4  Mutagenic Growth\n"
            + "Not legal in Legacy:\nExpressive Iteration: banned in Legacy");
    }

    [Fact]
    public void AnIllegalDeck_CanBeLookedAt_ButNeverDealt()
    {
        // Choosable, so its list and every reason can be opened; no game starts with it.
        DeckOffer.CanChoose(Decks, "Prowess").Should().BeTrue();
        DeckOffer.CanDeal(Decks, "Prowess").Should().BeFalse();
        DeckOffer.Available(Decks).Should().Equal("Burn", "Yawg");
        DeckOffer.Choice(Decks, "Prowess").Should().Be("Prowess", "your remembered deck stays, with its reason");
    }

    [Fact]
    public void Start_RefusesYourIllegalDeck_WithEveryReason()
    {
        var plan = DeckOffer.Start(Decks, "Prowess", "Burn", randomBot: false, seed: 1, label: d => d);
        plan.CanStart.Should().BeFalse();
        plan.Blocked.Should().Be("Not legal in Legacy: Expressive Iteration: banned in Legacy · 1 more");
    }

    // #219: online the format is only the one you would host; a joined game is in the host's.
    [Fact]
    public void Online_ADeckIllegalInTheHostingFormat_MayStillBeTakenToJoin()
    {
        var plan = DeckOffer.StartOnline(Decks, "Prowess");

        plan.CanStart.Should().BeTrue();
        plan.PlayerDeck.Should().Be("Prowess");
        plan.Notice.Should().Be("Not legal in Legacy, so you can't host with this deck. You can still join a game whose format allows it.");
        DeckOffer.StartOnline(Decks, "Burn").Notice.Should().BeNull();
    }

    [Fact]
    public void Online_WithNoDeckLegalInTheHostingFormat_YouCanStillJoin()
    {
        var illegal = new IllegalInFormat("Standard", ["Mountain Goat: not legal in Standard"]);
        IReadOnlyList<DeckAvailability> decks = [Burn with { Illegal = illegal }, DeckAvailability.Short("Yawg", 12)];

        DeckOffer.StartOnline(decks, "Burn").CanStart.Should().BeTrue();
        DeckOffer.CountOnline(decks).Should().Be("1 of 2 available", "the format decides nothing about which decks you may take online");
        DeckOffer.CountOnline(Decks).Should().BeEmpty();
        DeckOffer.Count(Decks).Should().Be("2 of 3 available");
    }

    [Fact]
    public void TheBot_NeverPlaysAnIllegalDeck()
    {
        DeckOffer.Start(Decks, "Burn", "Prowess", randomBot: false, seed: 1, label: d => d).BotDeck.Should().Be("Burn");
        for (var seed = 0; seed < 50; seed++)
            DeckOffer.RandomBot(Decks, seed).Should().NotBe("Prowess");
    }

    [Fact]
    public void WithNoLegalDeck_TheLineSaysSo()
    {
        var illegal = new IllegalInFormat("Standard", ["Mountain Goat: not legal in Standard"]);
        IReadOnlyList<DeckAvailability> none = [Burn with { Illegal = illegal }, DeckAvailability.Short("Yawg", 12)];
        var plan = DeckOffer.Start(none, "Burn", "Burn", randomBot: false, seed: 1, label: d => d);
        plan.CanStart.Should().BeFalse();
        plan.Blocked.Should().Be("Not legal in Standard: Mountain Goat: not legal in Standard");
    }

    [Fact]
    public void ACardsPreview_SaysWhatTheFormatSaysOfIt_AfterItsOwnState()
    {
        var face = new CardFace("Ancestral Recall", "{U}", "Instant", "", null, null, null, false);
        PreviewNote.For(face, null, MatchFormat.Find("vintage")!).Should().Be("Restricted in Vintage");
        PreviewNote.For(face, "On the stack", MatchFormat.Modern).Should().Be("On the stack. Not legal in Modern");
        PreviewNote.For(face with { Name = "Mountain" }, null, MatchFormat.Modern).Should().BeNull();
        PreviewNote.For(CardFace.Hidden, "Face-down permanent", MatchFormat.Modern).Should().Be("Face-down permanent");
    }
}
