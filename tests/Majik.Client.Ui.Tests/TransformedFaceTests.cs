using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Ui.Board;

namespace Majik.Client.Ui.Tests;

/// <summary>#176: the engine names a transformed permanent after the face that is up (engine #4417,
/// CR 712.6d); the card on screen is that face, and the front face again afterwards (CR 712.6a, 712.6c).</summary>
public class TransformedFaceTests
{
    private static readonly ICardInfoService Pool = CardInfoService.Shared;

    private static CardView Delver() => Make.Card("Delver of Secrets", land: false, power: 1, toughness: 1) with
    {
        ManaCost = "{U}",
        Colors = ["Blue"],
    };

    // As engine #4417 snapshots it: the back face's name, and the front's mana value as generic mana.
    private static CardView Aberration() => Delver() with
    {
        Name = "Insectile Aberration", ManaCost = "{1}", Power = 3, Toughness = 2, Keywords = ["Flying"],
    };

    [Fact]
    public void TransformedPermanent_IsItsBackFace()
    {
        var face = CardFace.From(Aberration(), Pool);

        face.Name.Should().Be("Insectile Aberration");
        face.ImageName.Should().Be("Insectile Aberration");
        face.TypeLine.Should().Be("Creature — Human Insect");
        face.ManaCost.Should().BeEmpty("a back face has no mana cost");
        face.PowerToughness.Should().Be("3/2");
        face.PrintedPowerToughness.Should().BeNull("never the front's 1/1");
        face.StateNote.Should().BeNull("Flying is native to the back face: the engine says so, the pool's missing text does not");
        face.Added.Should().BeEmpty();
        face.Tint.Should().Be(FrameTint.For("U", false));
    }

    [Fact]
    public void TransformedBack_OrGone_IsTheFrontFaceAgain()
    {
        var face = CardFace.From(Delver(), Pool);

        face.ImageName.Should().Be("Delver of Secrets");
        face.TypeLine.Should().Be("Creature — Human Wizard");
        face.ManaCost.Should().Be("{U}");
        face.Tint.Should().Be(FrameTint.For("U", false));
    }

    [Fact]
    public void DoubleFacedFace_WithNoColoursFromTheState_IsTintedByTheCardsIdentity()
    {
        // The pool has no colours for a double-faced card; a modal card (FromName) has no state.
        CardFace.FromName("Sink into Stupor", Pool).Tint.Should().Be(FrameTint.For("U", false));
        CardFace.FromName("Insectile Aberration", Pool).Tint.Should().Be(FrameTint.For("U", false));
        CardFace.From(Delver() with { Colors = null }, Pool).Tint.Should().Be(FrameTint.For("U", false));
        // A two-colour identity does not say which face is which colour: no guess.
        CardFace.FromName("Ajani, Nacatl Pariah", Pool).Tint.Should().Be(FrameTint.For("", false));
        // The state's answer wins, colourless included.
        CardFace.From(Delver() with { Colors = [] }, Pool).Tint.Should().Be(FrameTint.For("", false));
    }

    [Fact]
    public void BackFace_PrintsItsOwnRulesText_NotTheFronts()
    {
        var whole = new CardInfo("A // B", "", "Creature — Ant // Creature — Bee", "Front text\n//\nBack text", "1", "1") { IsDoubleFaced = true };
        var cards = new DoubleFacedCards(whole);

        var back = CardFace.From(Make.Card("B", land: false, power: 4, toughness: 4) with { ManaCost = "{2}" }, cards);
        back.RulesText.Should().Be("Back text");
        back.ManaCost.Should().BeEmpty();
        back.PrintedPowerToughness.Should().BeNull();

        CardFace.From(Make.Card("A", land: false, power: 1, toughness: 1), cards).RulesText.Should().Be("Front text");
        CardFace.FromName("B", cards).PowerToughness.Should().BeNull();
    }

    private sealed class DoubleFacedCards(CardInfo whole) : ICardInfoService
    {
        public CardInfo? Get(string cardName) => cardName == "A" || cardName == whole.Name ? whole : null;
        public CardInfo? GetFace(string faceName) =>
            faceName is "A" or "B" ? CardInfoService.FaceOf(whole, faceName, faceName == "A" ? 0 : 1) : null;
    }

    [Fact]
    public void CardsKnownOnlyByName_ResolveABackFace()
    {
        // Modals, reveals, the game-over card: FromName.
        var face = CardFace.FromName("Insectile Aberration", Pool, 3, 2);

        face.TypeLine.Should().Be("Creature — Human Insect");
        face.PowerToughness.Should().Be("3/2");
        face.ImageName.Should().Be("Insectile Aberration");
    }

    [Fact]
    public void AbilityOfATransformedPermanent_IsDrawnOverTheBackFace()
    {
        var item = new StackItemView(Guid.NewGuid(), "TriggeredAbility", Make.Me, "Trigger", false, []);

        var face = CardFace.ForStackItem(item, Pool, Aberration());

        face.Source!.ImageName.Should().Be("Insectile Aberration");
        face.Source.TypeLine.Should().Be("Creature — Human Insect");
    }

    [Theory]
    [InlineData("Tear", "Wear // Tear")]
    [InlineData("Petty Theft", "Brazen Borrower // Petty Theft")]
    [InlineData("Delver of Secrets", "Delver of Secrets")]
    public void StackSpell_ImageIsTheSideItIsPrintedOn(string spell, string image)
    {
        var face = CardFace.ForStackItem(new StackItemView(Guid.NewGuid(), "Spell", Make.Me, spell, false, []), Pool);

        face.Name.Should().Be(spell);
        face.ImageName.Should().Be(image);
    }
}
