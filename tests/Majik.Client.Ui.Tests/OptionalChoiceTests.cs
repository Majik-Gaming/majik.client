using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>
/// #115: a "you may" answered while a spell or ability resolves is not a cancel. The owner activated
/// Grist's −2 and pressed "No" to "Sacrifice a creature?", taking it for Cancel: the ability resolved
/// doing nothing and Grist had used its loyalty ability for the turn (CR 606.3). Each answer says what
/// it does, the prompt says what is resolving, and Cancel / Esc appear only where the engine lists
/// <c>CancelCastCommand</c>.
/// </summary>
public class OptionalChoiceTests
{
    private const string Grist = "Sacrifice a creature? When you do, destroy target creature or planeswalker (Grist, the Hunger Tide)";

    [Theory]
    [InlineData(Grist, "Sacrifice a creature", "Don't sacrifice")]
    [InlineData("Pay 2 life for Overgrown Tomb to enter untapped?", "Pay 2 life", "Don't pay")]
    [InlineData("Pay 2 life so this land enters untapped?", "Pay 2 life", "Don't pay")]
    [InlineData("Overgrown Tomb: pay 2 life?", "Pay 2 life", "Don't pay")]
    [InlineData("Pay {2}{B} or lose the game?", "Pay {2}{B}", "Don't pay")]
    [InlineData("Pay {1}?", "Pay {1}", "Don't pay")]
    [InlineData("Dredge?", "Dredge", "Don't dredge")]
    [InlineData("Promise the gift?", "Promise the gift", "Don't promise")]
    [InlineData("Search your library for a basic land card?", "Search your library", "Don't search")]
    [InlineData("Solemn Simulacrum: search your library for a basic land card?", "Search your library", "Don't search")]
    [InlineData("Cascade: cast Ardent Plea without paying its mana cost?", "Cast Ardent Plea", "Don't cast")]
    [InlineData("Survival — search your library for a card to mill?", "Search your library", "Don't search")]
    [InlineData("Landfall — you may draw a card?", "Draw a card", "Don't draw")]
    [InlineData("Keep Island on top of your library?", "Keep Island", "Don't keep")]
    [InlineData("Exile a colorless card (MV 7+) from your hand to imprint on Chrome Mox?", "Exile a colorless card", "Don't exile")]
    [InlineData("Mill 3 cards?", "Mill 3 cards", "Don't mill")]
    [InlineData("Sacrifice a creature to counter Lightning Bolt?", "Sacrifice a creature", "Don't sacrifice")]
    public void AYesNoQuestion_IsAnsweredInItsOwnWords(string question, string yes, string no) =>
        OptionalChoice.Answers(question).Should().Be((yes, no));

    [Theory]
    [InlineData("Have Grim Lavamancer deal 2 damage to you?")]
    [InlineData("Is this the card?")]
    [InlineData("")]
    [InlineData("no question mark")]
    public void AQuestionThatIsNotAnAction_KeepsYesAndNo(string question) =>
        OptionalChoice.Answers(question).Should().Be(("Yes", "No"));

    [Fact]
    public void TheEnginesOwnAnswers_Win() =>
        OptionalChoice.Answers("Pay 3 life for Soporific Springs to enter untapped?", "Pay 3 life", "Enter tapped")
            .Should().Be(("Pay 3 life", "Enter tapped"));

    [Fact]
    public void AnAction_IsCutAtItsFirstConnective() =>
        OptionalChoice.Answers("Put a land card from your hand or graveyard and a creature onto the battlefield?")
            .Should().Be(("Put a land card", "Don't put"));

    [Fact]
    public void AnActionTooLongForAButton_IsNamedByItsVerb() =>
        OptionalChoice.Answers("Exile target nonland permanent an opponent controls?")
            .Should().Be(("Exile", "Don't exile"));

    private static PromptDto Dto(params string[] kinds) => new(Guid.NewGuid(), Make.Me, kinds);

    private static CardSnapshotDto Card(string name) => Make.Snapshot(name);

    /// <summary>Every kind of prompt whose answer may decline, asked while something resolves (no
    /// <c>CancelCastCommand</c>), with the extra kinds it lists.</summary>
    public static TheoryData<string> OptionalKinds => new() { "YesNo", "ChoiceYesNo", "Reveal", "LibraryPick", "ChoiceUpTo", "HandPickUpTo" };

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void ALibraryPick_CanBeDeclined_OnlyWithAMinimumOfZero(int min, bool declinable)
    {
        // Engine #5199 (CR 608.2d): a card that must be taken has no "Find nothing".
        var card = Card("Forest");
        var prompt = PromptClassifier.Classify(Dto(nameof(ChooseLibraryPickCommand)) with
        {
            Candidates = [card], LibraryView = [card], ChoiceView = new ChoiceViewDto("PickOne", min, 1), SearchedLibraryOf = Make.Me,
        });

        (OptionalChoice.Decline(prompt) == OptionalChoice.FindNothing).Should().Be(declinable);
    }

    [Fact]
    public void APickAmongCardsLookedAt_IsDeclinedByTakingNothing()
    {
        // CR 701.20e: nothing was searched for, so nothing is "found".
        var card = Card("Forest");
        var prompt = PromptClassifier.Classify(Dto(nameof(ChooseLibraryPickCommand)) with { Candidates = [card], LibraryView = [card] });

        OptionalChoice.Decline(prompt).Should().Be(OptionalChoice.TakeNothing);
    }

    private static PromptModel Optional(string kind, bool cancellable = false)
    {
        var extra = cancellable ? new[] { nameof(CancelCastCommand) } : [];
        var a = Card("Island");
        return PromptClassifier.Classify(kind switch
        {
            "YesNo" => Dto([nameof(ChooseYesNoCommand), .. extra]) with { YesNoView = new YesNoViewDto(Grist, SourceCardName: "Grist, the Hunger Tide") },
            "ChoiceYesNo" => Dto([nameof(ChoiceCommand), .. extra]) with { Label = "Pay {2} for Eidolon of the Great Revel?", ChoiceView = new ChoiceViewDto("YesNo", 0, 0) },
            "Reveal" => Dto([nameof(ChooseFromRevealedCommand), .. extra]) with { RevealView = new RevealView([a], new HashSet<Guid> { a.InstanceId }, true, "Put a revealed card into your hand") },
            "LibraryPick" => Dto([nameof(ChooseLibraryPickCommand), .. extra]) with { Label = "basic land card", Candidates = [a], LibraryView = [a], SearchedLibraryOf = Make.Me },
            "ChoiceUpTo" => Dto([nameof(ChoiceCommand), .. extra]) with
            {
                Label = "Choose up to one creature", ChoiceView = new ChoiceViewDto("PickN", 0, 1), Candidates = [a],
                ChoiceOptions = [new ChoiceOptionDto(a.InstanceId, "Card", "Island")],
            },
            "HandPickUpTo" => Dto([nameof(ChoiceCommand), .. extra]) with
            {
                Label = "Discard up to one card", ChoiceView = new ChoiceViewDto("PickN", 0, 1), Candidates = [a],
                ChoiceOptions = [new ChoiceOptionDto(a.InstanceId, "Card", "Island")],
            },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        });
    }

    [Theory]
    [MemberData(nameof(OptionalKinds))]
    public void EveryOptionalChoice_SaysWhatDecliningDoes_NeverCancel(string kind)
    {
        var prompt = Optional(kind);
        var decline = OptionalChoice.Decline(prompt);
        decline.Should().NotBeNullOrWhiteSpace($"{kind} can be declined");
        decline.Should().NotContainEquivalentOf("cancel");
        decline.Should().NotContainEquivalentOf("esc");
        decline.Should().NotBe("No", "a bare No read as Cancel in the owner's game");
        OptionalChoice.CancelLabel(prompt).Should().BeNull("the engine offers no CancelCastCommand at a resolution");
    }

    [Theory]
    [MemberData(nameof(OptionalKinds))]
    public void CancelAppears_OnlyWhereTheEngineOffersCancelCast(string kind)
    {
        var prompt = Optional(kind, cancellable: true);
        OptionalChoice.CancelLabel(prompt).Should().StartWith("Cancel");
        OptionalChoice.Decline(prompt).Should().NotContainEquivalentOf("cancel");
    }

    [Fact]
    public void TheDeclineWords_AreTheOnesEachKindShows()
    {
        OptionalChoice.Decline(Optional("YesNo")).Should().Be("Don't sacrifice");
        OptionalChoice.Decline(Optional("ChoiceYesNo")).Should().Be("Don't pay");
        OptionalChoice.Decline(Optional("Reveal")).Should().Be(OptionalChoice.TakeNothing);
        OptionalChoice.Decline(Optional("LibraryPick")).Should().Be(OptionalChoice.FindNothing);
        OptionalChoice.Decline(Optional("ChoiceUpTo")).Should().Be("Choose none");
        OptionalChoice.Decline(Optional("HandPickUpTo")).Should().Be("Discard none");
    }

    [Fact]
    public void AChoiceThatMustBeMade_HasNoDecline()
    {
        var a = Card("Frogmite");
        var pick = PromptClassifier.Classify(Dto(nameof(ChoiceCommand)) with
        {
            Label = "Choose a permanent to sacrifice", ChoiceView = new ChoiceViewDto("PickOne", 1, 1), Candidates = [a],
            ChoiceOptions = [new ChoiceOptionDto(a.InstanceId, "Card", "Frogmite")],
        });
        OptionalChoice.Decline(pick).Should().BeNull();
        OptionalChoice.Decline(Make.Priority()).Should().BeNull();
    }

    private static readonly MatchView View = Make.View();

    [Fact]
    public void YourResolvingAbility_IsNamed_AndCannotBeTakenBack()
    {
        var grist = new ResolvingObject(Guid.NewGuid(), Make.Me, "ActivatedAbility",
            "Grist, the Hunger Tide: You may sacrifice a creature. When you do, destroy target creature or planeswalker.");
        OptionalChoice.Resolving(grist, View).Should().Be("Your Grist, the Hunger Tide ability is resolving. It can't be taken back now.");
    }

    [Fact]
    public void TheOpponentsResolvingSpell_IsNamedAsTheirs() =>
        OptionalChoice.Resolving(new ResolvingObject(Guid.NewGuid(), Make.Bot, "Spell", "Browbeat"), View)
            .Should().Be("Bot's Browbeat is resolving.");

    [Fact]
    public void AResolvingTrigger_IsNamedByItsSource() =>
        OptionalChoice.Resolving(new ResolvingObject(Guid.NewGuid(), Make.Me, "TriggeredAbility", "Young Wolf trigger"), View)
            .Should().Be("Your Young Wolf trigger is resolving. It can't be taken back now.");

    [Fact]
    public void NothingResolving_SaysNothing() => OptionalChoice.Resolving(null, View).Should().BeNull();

    [Fact]
    public void TheQuestionsEyebrow_SaysResolving_WhileSomethingIs()
    {
        var yesNo = (YesNoPrompt)Optional("YesNo");
        OptionalChoice.Eyebrow(yesNo.SourceCardName, null).Should().Be("Grist, the Hunger Tide");
        OptionalChoice.Eyebrow(yesNo.SourceCardName, new ResolvingObject(Guid.NewGuid(), Make.Me, "ActivatedAbility", "x"))
            .Should().Be("Resolving · Grist, the Hunger Tide");
        OptionalChoice.Eyebrow(null, null).Should().Be("Question");
        OptionalChoice.Eyebrow(null, new ResolvingObject(Guid.NewGuid(), Make.Bot, "Spell", "Browbeat")).Should().Be("Resolving · Browbeat");
        OptionalChoice.Eyebrow(null, new ResolvingObject(Guid.NewGuid(), Make.Me, "Ability", "")).Should().Be("Resolving");
    }

    /// <summary>The owner's prompt as the engine sends it (a yes / no <c>ChoiceCommand</c>, no card
    /// name), with what the view model saw resolving in a real game.</summary>
    [Fact]
    public void GristsMinusTwo_AsTheEngineAsksIt_SaysResolvingAndDontSacrifice()
    {
        var prompt = PromptClassifier.Classify(Dto(nameof(ChoiceCommand)) with { Label = Grist, ChoiceView = new ChoiceViewDto("YesNo", 0, 0) });
        var grist = new ResolvingObject(Guid.NewGuid(), Make.Me, "ActivatedAbility",
            "Grist, the Hunger Tide: You may sacrifice a creature. When you do, destroy target creature or planeswalker.");
        OptionalChoice.AnswersOf(prompt).Should().Be(("Sacrifice a creature", "Don't sacrifice"));
        OptionalChoice.Eyebrow(null, grist).Should().Be("Resolving · Grist, the Hunger Tide");
        OptionalChoice.CancelLabel(prompt).Should().BeNull();
    }

    [Theory]
    [InlineData("ActivatedAbility", "Young Wolf: Yawgmoth, Thran Physician: proliferate", "Young Wolf")]
    [InlineData("ActivatedAbility", "Verdant Catacombs: search library for Swamp or Forest and put onto battlefield", "Verdant Catacombs")]
    [InlineData("TriggeredAbility", "Dredger's Insight trigger", "Dredger's Insight")]
    [InlineData("Spell", "Green Sun's Zenith", "Green Sun's Zenith")]
    public void AResolvingObjectsSource_IsItsCard(string kind, string description, string source) =>
        OptionalChoice.Source(new ResolvingObject(Guid.NewGuid(), Make.Me, kind, description)).Should().Be(source);
}
