using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

/// <summary>Saved decks in the pickers, and each bot seat's own choice.</summary>
public class SavedDeckOfferTests
{
    private static readonly SavedDeck Sixty = new("a", "Sixty", "modern", [], [new(60, "Mountain")], []);
    private static readonly SavedDeck Commander = new("c", "Isamaru", "commander", ["Isamaru, Hound of Konda"],
        [new(1, "Isamaru, Hound of Konda"), new(99, "Plains")], []);

    private static string Label(string deck) => deck;

    private static readonly DeckAvailability[] Decks =
    [
        DeckAvailability.Whole("Burn"), DeckAvailability.Whole("Prowess"), DeckAvailability.Whole(DeckKey.Saved("a")),
        DeckAvailability.Whole(DeckKey.Saved("x")) with { Illegal = new IllegalInFormat("Modern", ["no"]) { Headline = "2 cards can't be played yet" } },
    ];

    [Fact]
    public void EachBotSeat_HasItsOwnDeck_OrAMix()
    {
        var mine = DeckKey.Saved("a");

        var dealt = DeckOffer.BotDecks(Decks, [mine, "Burn", null], seed: 5);

        dealt[0].Should().Be(mine);
        dealt[1].Should().Be("Burn");
        dealt[2].Should().Be("Prowess", "a mixed seat takes a deck no seat chose");
    }

    [Fact]
    public void AMix_DrawsOnSavedDecksToo_AndNeverOnARefusedOne()
    {
        var dealt = DeckOffer.BotDecks(Decks, [null, null, null], seed: 1);

        dealt.Should().BeEquivalentTo("Burn", "Prowess", DeckKey.Saved("a"));
    }

    [Fact]
    public void ARefusedSavedDeck_ChosenForABot_StartsNoGame_AndIsNotSwapped()
    {
        var plan = DeckOffer.Start(Decks, "Burn", [null, DeckKey.Saved("x")], seed: 1, Label);

        plan.CanStart.Should().BeFalse();
        plan.Blocked.Should().Be($"Bot 2's deck, {DeckKey.Saved("x")}: 2 cards can't be played yet");
    }

    [Fact]
    public void ARefusedSavedDeck_ChosenForYou_StartsNoGame_WithTheReason()
    {
        DeckOffer.CanChoose(Decks, DeckKey.Saved("x")).Should().BeTrue("its list says why");

        DeckOffer.Start(Decks, DeckKey.Saved("x"), ["Burn"], seed: 1, Label)
            .Blocked.Should().Be("2 cards can't be played yet: no");
    }

    [Fact]
    public void ASavedDeck_IsOfferedByTheCheck_AndSaysWhileThereIsNoAnswer()
    {
        SavedDeckOffer.Of(Sixty, null, MatchFormat.Modern).Illegal!.Headline.Should().Be(SavedDeckOffer.Checking);
        SavedDeckOffer.Of(Sixty, DeckImport.Check(Sixty, MatchFormat.Modern, 2), MatchFormat.Modern).Illegal.Should().BeNull();
        var failed = SavedDeckOffer.Of(Sixty, null, MatchFormat.Modern, failed: true);
        failed.Illegal!.Headline.Should().Be(SavedDeckOffer.NotChecked);
        DeckOffer.CanDeal([failed], failed.Deck).Should().BeFalse();
        DeckOffer.Start([failed, Decks[0]], failed.Deck, ["Burn"], seed: 1, Label).Blocked.Should().Be(SavedDeckOffer.NotChecked, "it is said once");
        var short59 = Sixty with { Main = [new(59, "Mountain")] };
        SavedDeckOffer.Of(short59, DeckImport.Check(short59, MatchFormat.Modern, 2), MatchFormat.Modern)
            .Illegal!.Headline.Should().Be("Not legal in Modern");
    }

    [Fact]
    public void RefusedCardsAlone_AreCounted()
    {
        var check = DeckImport.Check(Sixty, MatchFormat.Modern, 2) with { Deck = null, Refused = [new("Prava", 3, "Not yet proved in a game")] };

        var offered = SavedDeckOffer.Of(Sixty, check, MatchFormat.Modern);

        offered.Illegal!.Headline.Should().Be("3 cards can't be played yet");
        offered.Illegal.Problems.Should().Contain("3 Prava: Not yet proved in a game");
    }

    [Fact]
    public void ADeck_IsCheckedInItsOwnFormat_WhenEitherHasACommander_AtTheTablesSeats()
    {
        SavedDeckOffer.CheckFormat(Sixty, MatchFormat.Find("legacy")!).Id.Should().Be("legacy");
        SavedDeckOffer.CheckFormat(Commander, MatchFormat.Modern).Should().Be(MatchFormat.Commander);
        SavedDeckOffer.CheckFormat(Sixty, MatchFormat.Commander).Should().Be(MatchFormat.Modern);
        SavedDeckOffer.Seats(MatchFormat.Commander, 4).Should().Be(4);
        SavedDeckOffer.Seats(MatchFormat.Modern, 4).Should().Be(2);
    }

    [Fact]
    public void ADeckOfTheOtherKind_SaysWhichFormatToChoose()
    {
        SavedDeckOffer.OtherKind(Commander, MatchFormat.Modern)!.Illegal!.Headline
            .Should().Be("This is a Commander deck. Choose that format to play it.");
        SavedDeckOffer.OtherKind(Commander, MatchFormat.Commander).Should().BeNull();
        SavedDeckOffer.OtherKind(Sixty, MatchFormat.Find("legacy")!).Should().BeNull();
        SavedDeckOffer.OtherKind(Sixty, MatchFormat.Commander).Should().NotBeNull();
    }
}
