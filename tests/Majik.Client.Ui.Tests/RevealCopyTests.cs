using Majik.Client.Presentation.Match;
using Majik.Client.Ui.Interaction;

namespace Majik.Client.Ui.Tests;

public class RevealCopyTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();
    private static string? Name(Guid id) => id == Bot ? "Bot" : id == Me ? "You" : null;

    private static RevealNotice Notice(RevealKind kind, Guid owner, string from, int cards = 1) =>
        new(kind, owner, from, "x", Enumerable.Range(0, cards).Select(i => new RevealedCard(Guid.NewGuid(), $"Card {i}")).ToList());

    [Theory]
    [InlineData(RevealKind.Look, true, "Library", "You look at your library")]
    [InlineData(RevealKind.Look, false, "Hand", "You look at Bot's hand")]
    [InlineData(RevealKind.Reveal, true, "Hand", "You reveal from your hand")]
    [InlineData(RevealKind.Reveal, false, "Hand", "Bot reveals from their hand")]
    [InlineData(RevealKind.Reveal, false, "Library", "Bot reveals from their library")]
    public void Title_SaysWhoSeesWhat(RevealKind kind, bool yours, string from, string expected) =>
        RevealCopy.Title(Notice(kind, yours ? Me : Bot, from), Me, Name).Should().Be(expected);

    [Fact]
    public void AFoldedHandLook_HeadsTheQuestionAsALook() =>
        RevealCopy.Question(Notice(RevealKind.Look, Bot, "Hand", 3), Me, Name).Should().Be("You look at Bot's hand: choose a card");

    [Fact]
    public void Eyebrow_NamesTheKind()
    {
        RevealCopy.Eyebrow(Notice(RevealKind.Look, Me, "Library")).Should().Be("Look");
        RevealCopy.Eyebrow(Notice(RevealKind.Reveal, Bot, "Hand")).Should().Be("Revealed");
    }

    [Fact]
    public void Sub_CountsTheCards()
    {
        RevealCopy.Sub(Notice(RevealKind.Reveal, Bot, "Hand")).Should().Be("1 card");
        RevealCopy.Sub(Notice(RevealKind.Reveal, Bot, "Hand", 5)).Should().Be("5 cards");
    }

    [Fact]
    public void AnUnknownPlayerName_ReadsAnotherPlayer() =>
        RevealCopy.Title(Notice(RevealKind.Reveal, Guid.NewGuid(), "Hand"), Me, Name).Should().Be("Another player reveals from their hand");
}
