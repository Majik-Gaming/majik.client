using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>What a player does in a zone fan (#166): focus, step, select, and the words over it.</summary>
public class FanPickTests
{
    private static readonly Guid[] Ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();

    private static FanPick Pick(params int[] choosable) => new(Ids, choosable.Select(i => Ids[i]).ToHashSet());

    [Fact]
    public void OnlySomeChoosable_ThoseRise_TheRestDim()
    {
        var pick = Pick(1, 3);

        Enumerable.Range(0, 5).Where(pick.Rises).Should().Equal(1, 3);
        Enumerable.Range(0, 5).Where(pick.Dimmed).Should().Equal(0, 2, 4);
        pick.Risen.Should().BeEquivalentTo([1, 3]);
    }

    [Fact]
    public void AllChoosable_NothingRisesOrDims()
    {
        var pick = Pick(0, 1, 2, 3, 4);

        pick.Risen.Should().BeEmpty();
        Enumerable.Range(0, 5).Should().OnlyContain(i => !pick.Dimmed(i) && pick.Choosable(i));
    }

    [Fact]
    public void NothingChoosable_EverythingDims()
    {
        var pick = Pick();

        pick.Risen.Should().BeEmpty();
        Enumerable.Range(0, 5).Should().OnlyContain(i => pick.Dimmed(i));
        pick.Click(2).Should().BeFalse();
        pick.Selected.Should().BeNull();
    }

    [Fact]
    public void TheFirstStep_FocusesTheFirstChoosableCard_ThenOneCardAtATime()
    {
        var pick = Pick(2, 4);

        pick.Step(+1);
        pick.FocusedIndex.Should().Be(2);
        pick.Step(+1);
        pick.FocusedIndex.Should().Be(3, "stepping visits every card");
        pick.Step(-1);
        pick.Step(-1);
        pick.Step(-1);
        pick.Step(-1);
        pick.FocusedIndex.Should().Be(0);
    }

    [Fact]
    public void TheFirstStepBack_AlsoStartsAtTheFirstChoosableCard()
    {
        var pick = Pick(2);

        pick.Step(-1);

        pick.FocusedIndex.Should().Be(2);
    }

    [Fact]
    public void WithNothingChoosable_TheFirstStepIsTheFirstCard()
    {
        var pick = Pick();

        pick.Step(+1);

        pick.FocusedIndex.Should().Be(0);
    }

    [Fact]
    public void Click_SelectsAChoosableCard_AndNoOther()
    {
        var pick = Pick(1, 3);

        pick.Click(0).Should().BeFalse();
        pick.Selected.Should().BeNull();
        pick.Click(3).Should().BeTrue();
        pick.Selected.Should().Be(Ids[3]);
        pick.SelectedIndex.Should().Be(3);
        pick.Click(1).Should().BeTrue();
        pick.Selected.Should().Be(Ids[1]);
    }

    [Fact]
    public void Enter_SelectsTheFocusedCard_OnlyIfItCanBeChosen()
    {
        var pick = Pick(1);

        pick.SelectFocused().Should().BeFalse("nothing is focused yet");
        pick.PointAt(0);
        pick.SelectFocused().Should().BeFalse();
        pick.PointAt(1);
        pick.SelectFocused().Should().BeTrue();
        pick.Selected.Should().Be(Ids[1]);
    }

    [Fact]
    public void ThePointerLeavingTheArc_ReturnsFocusToTheSelection_ElseClearsIt()
    {
        var pick = Pick(1, 3);

        pick.PointAt(4);
        pick.PointAt(null);
        pick.FocusedIndex.Should().BeNull();

        pick.Click(3);
        pick.PointAt(1);
        pick.FocusedIndex.Should().Be(1);
        pick.PointAt(null);
        pick.FocusedIndex.Should().Be(3);
    }

    [Fact]
    public void AClick_TakesTheCardPreviewed_AlsoWhenTheKeysMovedItUnderARestingPointer()
    {
        var pick = Pick(1, 3);

        pick.Taken(null).Should().BeNull("a click off the cards takes none");
        pick.Taken(2).Should().Be(2, "nothing is previewed yet");
        pick.PointAt(2);
        pick.Step(1);
        pick.Taken(2).Should().Be(3);
        pick.Taken(null).Should().BeNull();
    }

    // ── Several picks, casts, browsing ──────────────────────────────────

    [Fact]
    public void AControllersMarks_AreAllGold_AndTheRestKeepTheirOffer()
    {
        var pick = Pick(0, 1, 3);
        pick.Mark([Ids[3], Ids[0]]);

        pick.ChosenIndices.Should().BeEquivalentTo([0, 3]);
        pick.Selected.Should().Be(Ids[0], "the last one chosen");
        pick.Glow(0).Should().Be(CardGlow.Playable);
        pick.Glow(1).Should().Be(CardGlow.Selectable);
        pick.Glow(2).Should().Be(CardGlow.None);

        pick.Mark([]);
        pick.ChosenIndices.Should().BeEmpty();
        pick.Glow(0).Should().Be(CardGlow.Selectable);
    }

    [Fact]
    public void Casting_GlowsGoldOnEveryCastableCard_EvenWhenAllAre()
    {
        var pick = new FanPick(Ids, Ids.ToHashSet(), offer: CardGlow.Playable, glowAll: true, dims: false);

        pick.Risen.Should().BeEmpty();
        Enumerable.Range(0, Ids.Length).Should().OnlyContain(i => pick.Glow(i) == CardGlow.Playable && !pick.Dimmed(i));
    }

    [Fact]
    public void Browsing_DimsNothing()
    {
        var pick = new FanPick(Ids, new HashSet<Guid>(), dims: false);

        Enumerable.Range(0, Ids.Length).Should().OnlyContain(i => !pick.Dimmed(i) && pick.Glow(i) == CardGlow.None);
    }

    [Fact]
    public void OverALiveBoard_ThePointerLeaving_ClearsTheMagnifier()
    {
        var pick = new FanPick(Ids, Ids.ToHashSet(), returnsToChosen: false);
        pick.Click(2);
        pick.PointAt(1);
        pick.PointAt(null);

        pick.FocusedIndex.Should().BeNull();
    }

    // ── Words ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(3, 44, "3 of 44 cards can be chosen. They rise out of the deck.")]
    [InlineData(1, 44, "1 of 44 cards can be chosen. It rises out of the deck.")]
    [InlineData(44, 44, "Any of your 44 cards can be chosen.")]
    [InlineData(1, 1, "The 1 card in your library can be chosen.")]
    [InlineData(0, 44, "Nothing here can be chosen.")]
    [InlineData(0, 0, "Nothing here can be chosen.")]
    public void TheSubLine_SaysWhatCanBeChosen(int choosable, int total, string expected) =>
        FanCopy.LibrarySub(choosable, total).Should().Be(expected);

    [Fact]
    public void ALookIsHeadedAsALook() => FanCopy.LookEyebrow(4).Should().Be("You look at 4 cards");

    [Theory]
    [InlineData(3, 44, "Move along the deck to riffle · wheel or ← → to step · click a glowing card")]
    [InlineData(44, 44, "Move along the deck to riffle · wheel or ← → to step · click a card to choose it")]
    [InlineData(0, 44, "Move along the deck to riffle · wheel or ← → to step")]
    public void TheHint_OnlyAsksForAGlowingCard_WhenSomeGlow(int choosable, int total, string expected) =>
        FanCopy.Hint(choosable, total).Should().Be(expected);

    // ── Staying open for the next pick ──────────────────────────────────

    private static PromptModel Search(string zone, Guid owner)
    {
        var card = Make.Snapshot("Mountain") with { Zone = zone, OwnerId = owner };
        return PromptClassifier.Classify(Make.Dto(nameof(ChooseLibraryPickCommand)) with { Candidates = [card], LibraryView = [card] });
    }

    [Fact]
    public void TheNextSearchOfTheSameZoneAndOwner_KeepsTheFanOpen() =>
        FanContinuity.Continues(Search("Library", Make.Me), Search("Library", Make.Me)).Should().BeTrue();

    [Fact]
    public void AnotherOwner_OrZone_OrPromptType_ClosesTheFan()
    {
        var first = Search("Library", Make.Me);

        FanContinuity.Continues(first, Search("Library", Make.Bot)).Should().BeFalse();
        FanContinuity.Continues(first, Search("Graveyard", Make.Me)).Should().BeFalse();
        FanContinuity.Continues(first, Make.Priority()).Should().BeFalse();
        FanContinuity.Continues(null, first).Should().BeFalse();
    }

    // ── Routing ─────────────────────────────────────────────────────────

    [Fact]
    public void ASearch_IsAnsweredInTheFan_WhereEveryCandidateHasItsHome()
    {
        var prompt = Search("Library", Make.Me);
        var id = ((LibraryPickPrompt)prompt).Candidates[0].InstanceId;

        PromptSurfaces.For(prompt).Should().Be(PromptSurface.Fan);
        PickHomes.HomeOf(id, prompt, Make.View()).Kind.Should().Be(PickHomeKind.Fan);
        PickHomes.Unhomed(prompt, Make.View()).Should().BeEmpty();
        PromptReach.Check(prompt, Make.View()).Should().BeEmpty();
    }
}
