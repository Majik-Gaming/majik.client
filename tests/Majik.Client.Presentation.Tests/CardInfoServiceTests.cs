using Majik.Client.Presentation.Cards;

namespace Majik.Client.Presentation.Tests;

public class CardInfoServiceTests
{
    private readonly ICardInfoService _cards = CardInfoService.Shared;

    [Fact]
    public void KnownName_ReturnsPrintedText()
    {
        var bolt = _cards.Get("Lightning Bolt");

        bolt.Should().NotBeNull();
        bolt!.Name.Should().Be("Lightning Bolt");
        bolt.ManaCost.Should().Be("{R}");
        bolt.TypeLine.Should().Be("Instant");
        bolt.OracleText.Should().Contain("3 damage");
        bolt.Power.Should().BeNull();
    }

    [Fact]
    public void Creature_HasPrintedPowerAndToughness()
    {
        var goyf = _cards.Get("Tarmogoyf")!;
        goyf.TypeLine.Should().StartWith("Creature");
        goyf.Power.Should().Be("*");
        goyf.Toughness.Should().Be("1+*");
    }

    [Fact]
    public void PrintedColours_AndColourIdentity_AsLetters()
    {
        _cards.Get("Lightning Bolt")!.Colors.Should().Be("R");
        _cards.Get("Expressive Iteration")!.Colors.Should().Be("UR");
        _cards.Get("Steam Vents")!.Colors.Should().BeEmpty();
        _cards.Get("Steam Vents")!.ColorIdentity.Should().Be("UR");
        _cards.Get("Mishra's Bauble")!.Colors.Should().BeEmpty();
    }

    [Fact]
    public void Planeswalker_HasPrintedLoyalty()
    {
        _cards.Get("Karn, the Great Creator")!.Loyalty.Should().Be(5);
        _cards.Get("Lightning Bolt")!.Loyalty.Should().BeNull();
    }

    [Fact]
    public void UnknownName_IsNull()
    {
        _cards.Get("Definitely Not A Magic Card").Should().BeNull();
        _cards.Get("(hidden)").Should().BeNull();
        _cards.Get("").Should().BeNull();
    }

    [Fact]
    public void DoubleFacedCard_ResolvesByFrontName()
    {
        var delver = _cards.Get("Delver of Secrets");

        delver.Should().NotBeNull();
        delver!.Name.Should().StartWith("Delver of Secrets");
        delver.TypeLine.Should().Contain("Creature");
    }

    [Fact]
    public void Face_OfASplitCardOrAnAdventure_HasThatFacesCostAndType()
    {
        // Engine #3813: on the stack a split half or an adventure is named as that face.
        var tear = _cards.GetFace("Tear")!;
        tear.Name.Should().Be("Tear");
        tear.ManaCost.Should().Be("{W}");
        tear.TypeLine.Should().Be("Instant");
        _cards.GetFace("Wear")!.ManaCost.Should().Be("{1}{R}");
        var stomp = _cards.GetFace("Stomp")!;
        stomp.ManaCost.Should().Be("{1}{R}");
        stomp.TypeLine.Should().Contain("Adventure");
        stomp.Power.Should().BeNull("the adventure is an instant");
        _cards.GetFace("Not A Card Name").Should().BeNull();
    }

    [Fact]
    public void BackFace_HasItsOwnTypeLine_AndNothingOfTheFronts()
    {
        // #176: engine #4417 names a transformed permanent after its back face (CR 712.8e).
        _cards.Get("Insectile Aberration").Should().BeNull("Get finds whole and front names only");

        var back = _cards.GetFace("Insectile Aberration")!;

        back.Name.Should().Be("Insectile Aberration");
        back.TypeLine.Should().Be("Creature — Human Insect");
        back.ManaCost.Should().BeEmpty();
        back.IsDoubleFaced.Should().BeTrue();
        back.IsBackFace.Should().BeTrue();
        back.FaceOfCard.Should().Be("Delver of Secrets // Insectile Aberration");
    }

    [Fact]
    public void SecondFace_NeverReusesTheFirstFacesPowerToughnessOrText()
    {
        // The pool's one power/toughness and loyalty are the first face's.
        _cards.GetFace("Akki Lavarunner")!.Power.Should().Be("1");
        var flipped = _cards.GetFace("Tok-Tok, Volcano Born")!;
        flipped.TypeLine.Should().Contain("Creature");
        flipped.Power.Should().BeNull();
        flipped.Toughness.Should().BeNull();

        var whole = new CardInfo("A // B", "", "Creature — Ant // Creature — Bee", "Front text\n//\nBack text", "1", "1") { IsDoubleFaced = true, Loyalty = 4 };
        var b = CardInfoService.FaceOf(whole, "B", 1)!;
        b.OracleText.Should().Be("Back text");
        (b.Power, b.Toughness, b.Loyalty).Should().Be((null, null, null));
    }

    [Fact]
    public void Printed_IsTheNamedFaceOfADoubleFacedCard_AndTheWholeOfAOneSidedOne()
    {
        _cards.Printed("Insectile Aberration")!.TypeLine.Should().Be("Creature — Human Insect");
        // CR 712.8a: front face up, it has only the front face's characteristics.
        _cards.Printed("Delver of Secrets")!.TypeLine.Should().Be("Creature — Human Wizard");
        _cards.Printed("Soporific Springs")!.TypeLine.Should().Be("Land");
        _cards.Printed("Sink into Stupor")!.TypeLine.Should().Be("Instant");
        // Split and adventure cards are printed on one side: the card shows both.
        _cards.Printed("Brazen Borrower")!.TypeLine.Should().Contain(" // ");
        _cards.Printed("Wear // Tear")!.ManaCost.Should().Be("{1}{R} // {W}");
        _cards.Printed("Petty Theft")!.TypeLine.Should().Contain("Adventure");
        _cards.Printed("Lightning Bolt")!.ManaCost.Should().Be("{R}");
        // A card of its own beats a face of the same name.
        _cards.Printed("Blood Crypt")!.TypeLine.Should().NotContain(" // ");
        _cards.Printed("Definitely Not A Magic Card").Should().BeNull();
    }

    [Fact]
    public void DeckImageNames_IncludeBackFaces_OfDoubleFacedCardsOnly()
    {
        _cards.WithBackFaces(["Delver of Secrets", "Lightning Bolt", "Brazen Borrower", "Wear // Tear", "Sink into Stupor", "Delver of Secrets"])
            .Should().Equal("Delver of Secrets", "Insectile Aberration", "Lightning Bolt", "Brazen Borrower", "Wear // Tear",
                "Sink into Stupor", "Soporific Springs");
    }

    // Deck builder: the pool keeps no rules text of its own for a card of several faces.
    [Theory]
    [InlineData("Brazen Borrower")]
    [InlineData("Wear // Tear")]
    [InlineData("Delver of Secrets")]
    public void ACardOfSeveralFaces_HasTheTextOfEachFace(string name)
    {
        var card = _cards.Get(name)!;

        var faces = card.OracleText.Split("\n//\n");
        faces.Should().HaveCount(2).And.OnlyContain(t => t.Length > 0);
        _cards.GetFace(card.Name.Split(" // ")[1])!.OracleText.Should().Be(faces[1]);
    }
}
