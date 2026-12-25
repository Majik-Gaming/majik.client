using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Audit;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

public class InteractionTests
{
    // ── Prompt → surface ────────────────────────────────────────────────

    public static TheoryData<string, PromptSurface> Surfaces => new()
    {
        { "priority", PromptSurface.Board },
        { "targets", PromptSurface.Board },
        { "targets-empty", PromptSurface.Board },
        { "attackers", PromptSurface.Board },
        { "blockers", PromptSurface.Board },
        { "mana", PromptSurface.Board },
        { "mana-floating", PromptSurface.ManaUnits },
        { "mulligan", PromptSurface.ModalRow },
        { "bottom", PromptSurface.ModalRow },
        { "library", PromptSurface.Fan },
        { "reveal", PromptSurface.ModalRow },
        { "scry", PromptSurface.ModalPiles },
        { "surveil", PromptSurface.ModalPiles },
        { "mode", PromptSurface.ModalList },
        { "mode-empty", PromptSurface.Unknown },
        { "triggers", PromptSurface.ModalList },
        { "x", PromptSurface.Number },
        { "damage", PromptSurface.Number },
        { "yesno", PromptSurface.Question },
        { "choice-yesno", PromptSurface.Question },
        { "choice-cards", PromptSurface.ModalRow },
        { "choice-players", PromptSurface.ModalList },
        { "choice-order", PromptSurface.ModalList },
        { "choice-ordered-pick", PromptSurface.ModalList },
        { "choice-split", PromptSurface.ModalPiles },
        { "unknown", PromptSurface.Unknown },
    };

    [Theory]
    [MemberData(nameof(Surfaces))]
    public void EveryPromptModel_HasASurface(string which, PromptSurface expected) =>
        PromptSurfaces.For(Prompt(which)).Should().Be(expected);

    internal static PromptModel Prompt(string which)
    {
        var card = Make.Snapshot("Mountain");
        var choice = new ChoiceOptionDto(card.InstanceId, "Card", "Mountain");
        PromptDto d(string kind) => Make.Dto(kind);
        var dto = which switch
        {
            "priority" => d(nameof(PassPriorityCommand)),
            "targets" => d(nameof(ChooseTargetsCommand)) with { Candidates = [card] },
            "targets-empty" => d(nameof(ChooseTargetsCommand)),
            "attackers" => d(nameof(DeclareAttackersCommand)) with { EligibleAttackerIds = [card.InstanceId] },
            "blockers" => d(nameof(DeclareBlockersCommand)) with { AttackerIds = [Guid.NewGuid()], EligibleBlockerIds = [card.InstanceId] },
            "mana" => Make.Dto(nameof(ChooseManaCommand), nameof(CancelCastCommand)),
            "mana-floating" => Make.Dto(nameof(ChooseManaCommand), nameof(CancelCastCommand)) with
            {
                ManaPayment = new ManaPaymentViewDto(null, card.InstanceId, "Grizzly Bears", "{1}{G}", "{0}", true)
                {
                    FloatingChoice = new FloatingManaChoiceDto(["u0"], [["{G}", "{1}"]]),
                },
            },
            "mulligan" => d(nameof(MulliganCommand)),
            "bottom" => d(nameof(ChooseCardsToBottomCommand)) with { BottomCount = 1 },
            "library" => d(nameof(ChooseLibraryPickCommand)) with { Candidates = [card] },
            "reveal" => d(nameof(ChooseFromRevealedCommand)) with { RevealView = new RevealView([card], new HashSet<Guid> { card.InstanceId }, false, "Pick") },
            "scry" => d(nameof(ChooseScryCommand)) with { ScryView = [card] },
            "surveil" => d(nameof(ChooseSurveilCommand)) with { SurveilView = [card] },
            "mode" => d(nameof(ChooseModeCommand)) with { ModeOptions = [new ModeOptionDto(0, "Deal 2")] },
            "mode-empty" => d(nameof(ChooseModeCommand)) with { ModeOptions = [] },
            "triggers" => d(nameof(OrderTriggersCommand)) with { TriggerOptions = [new TriggerOptionDto(Guid.NewGuid(), null, "A", "a")] },
            "x" => d(nameof(ChooseXCommand)) with { MinX = 0, MaxX = 3 },
            "damage" => d(nameof(ChooseDamageDivisionCommand)) with { DamageDivisionView = new DamageDivisionViewDto("Arc", 2, [new DamageDivisionTargetDto(Guid.NewGuid(), "Bear")]) },
            "yesno" => d(nameof(ChooseYesNoCommand)) with { YesNoView = new YesNoViewDto("Pay 2 life?") },
            "choice-yesno" => d(nameof(ChoiceCommand)) with { ChoiceView = new ChoiceViewDto("YesNo", 0, 1) },
            "choice-cards" => d(nameof(ChoiceCommand)) with { ChoiceView = new ChoiceViewDto("PickOne", 1, 1), ChoiceOptions = [choice], Candidates = [card] },
            "choice-players" => d(nameof(ChoiceCommand)) with { ChoiceView = new ChoiceViewDto("PickOne", 1, 1), ChoiceOptions = [new ChoiceOptionDto(Guid.NewGuid(), "Player", "Bot")] },
            "choice-order" => d(nameof(ChoiceCommand)) with { ChoiceView = new ChoiceViewDto("Order", 1, 1), ChoiceOptions = [choice], Candidates = [card] },
            "choice-ordered-pick" => d(nameof(ChoiceCommand)) with { ChoiceView = new ChoiceViewDto("OrderedPickN", 1, 1), ChoiceOptions = [choice], Candidates = [card] },
            "choice-split" => d(nameof(ChoiceCommand)) with { ChoiceView = new ChoiceViewDto("SplitIntoPiles", 0, 1), ChoiceOptions = [choice], Candidates = [card] },
            _ => d("SomethingNewCommand"),
        };
        return PromptClassifier.Classify(dto);
    }

    [Fact]
    public void CancelCast_OnlyWhenTheEngineOffersIt()
    {
        PromptSurfaces.CanCancelCast(Prompt("mana")).Should().BeTrue();
        PromptSurfaces.CanCancelCast(Prompt("targets")).Should().BeFalse();
    }

    // ── Selections ──────────────────────────────────────────────────────

    [Fact]
    public void Targets_OnlyOfferedIdsSelect_ThenConfirm()
    {
        var prompt = (TargetsPrompt)Prompt("targets");
        var pick = new TargetPick(prompt);
        var offered = prompt.CandidateIds[0];

        pick.Toggle(Guid.NewGuid()).Should().BeFalse();
        pick.CanConfirm.Should().BeFalse();
        pick.Toggle(offered).Should().BeTrue();
        pick.Command().Should().BeEquivalentTo(new ChooseTargetsCommand([offered]));
    }

    private static TargetPick UpTo(int min, int max, int candidates, out Guid[] ids)
    {
        var cards = Enumerable.Range(0, candidates).Select(i => Make.Snapshot($"Bear {i}")).ToArray();
        ids = cards.Select(c => c.InstanceId).ToArray();
        return new TargetPick((TargetsPrompt)PromptClassifier.Classify(Make.Dto(nameof(ChooseTargetsCommand)) with
        {
            Candidates = cards, TargetsView = new TargetsViewDto(min, max, 0, 1),
        }));
    }

    private static string Name(Guid id) => "a card";

    [Fact]
    public void Targets_UpToOne_ConfirmsWithNoTarget()
    {
        // #116: Yawgmoth's "up to one target creature" (CR 115.1b): none is a legal answer.
        var pick = UpTo(0, 1, 2, out var ids);

        pick.CanConfirm.Should().BeTrue();
        pick.PrimaryLabel(Name).Should().Be("No target");
        pick.Command().Should().BeEquivalentTo(new ChooseTargetsCommand([]));
        pick.Toggle(ids[0]);
        pick.CanConfirm.Should().BeTrue();
        pick.PrimaryLabel(_ => "Bear 0").Should().Be("Target Bear 0");
    }

    [Fact]
    public void Targets_UpToOne_ANewPickReplacesTheOldOne()
    {
        var pick = UpTo(0, 1, 2, out var ids);
        pick.Toggle(ids[0]);
        pick.Toggle(ids[1]).Should().BeTrue();
        pick.Selected.Should().Equal(ids[1]);
    }

    [Fact]
    public void Targets_AtTheMaximum_APickBeyondItDropsTheOldest()
    {
        // The engine refuses more than MaxTargets (#4356); the client never sends it.
        var pick = UpTo(0, 2, 3, out var ids);
        pick.Toggle(ids[0]);
        pick.Toggle(ids[1]);
        pick.Toggle(ids[2]).Should().BeTrue();
        pick.Selected.Should().Equal(ids[1], ids[2]);
        pick.CanConfirm.Should().BeTrue();
    }

    [Fact]
    public void Targets_UpToSeveral_ConfirmAtAnyCountInRange_AndNoneReadsChooseNone()
    {
        var pick = UpTo(0, 3, 4, out var ids);
        pick.PrimaryLabel(Name).Should().Be("Choose none");
        pick.Toggle(ids[0]);
        pick.Toggle(ids[1]);
        pick.CanConfirm.Should().BeTrue();
        pick.PrimaryLabel(Name).Should().Be("Confirm 2 targets");
    }

    [Fact]
    public void Targets_BelowTheMinimum_CannotConfirm_AndSayHowManyMore()
    {
        var pick = UpTo(2, 2, 3, out var ids);
        pick.CanConfirm.Should().BeFalse();
        pick.PrimaryLabel(Name).Should().Be("Click a target");
        pick.Toggle(ids[0]);
        pick.CanConfirm.Should().BeFalse();
        pick.PrimaryLabel(Name).Should().Be("Choose 1 more");
        pick.Toggle(ids[1]);
        pick.CanConfirm.Should().BeTrue();
    }

    [Fact]
    public void Targets_AnyNumber_IsCappedAtTheCandidatesOffered()
    {
        var pick = UpTo(0, int.MaxValue, 2, out var ids);
        pick.Max.Should().Be(2);
        pick.Toggle(ids[0]);
        pick.Toggle(ids[1]);
        pick.Selected.Should().Equal(ids[0], ids[1]);
        pick.CanConfirm.Should().BeTrue();
    }

    [Fact]
    public void Targets_WithoutATargetsView_NeedAtLeastOne()
    {
        var pick = new TargetPick((TargetsPrompt)Prompt("targets"));
        pick.Min.Should().Be(1);
        pick.CanConfirm.Should().BeFalse();
    }

    [Fact]
    public void Targets_WithNoCandidateList_AreFree()
    {
        var pick = new TargetPick((TargetsPrompt)Prompt("targets-empty"));
        pick.IsFree.Should().BeTrue();
        pick.Toggle(Guid.NewGuid()).Should().BeTrue();
    }

    [Fact]
    public void Attack_ToggleAndAll_AttackTheDefender()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var plan = new AttackPlan(new AttackersPrompt(Make.Dto(nameof(DeclareAttackersCommand)), [a, b]));

        plan.Command(Make.Bot).Should().BeEquivalentTo(new DeclareAttackersCommand([]));
        plan.Toggle(Guid.NewGuid()).Should().BeFalse("not eligible");
        plan.Toggle(a);
        plan.Command(Make.Bot).Should().BeEquivalentTo(new DeclareAttackersCommand([new AttackerDeclarationDto(a, Make.Bot)]));
        plan.All();
        plan.Attackers.Should().Equal(a, b);
        plan.Toggle(a);
        plan.Attackers.Should().Equal(b);
    }

    [Fact]
    public void Block_ArmBlocker_ThenClickAttacker_AssignsTheBlock()
    {
        var mine = Guid.NewGuid();
        var theirs = Guid.NewGuid();
        var plan = new BlockPlan(new BlockersPrompt(Make.Dto(nameof(DeclareBlockersCommand)), [theirs], [mine]));

        plan.Click(theirs).Should().BeFalse("no blocker armed yet");
        plan.Click(mine).Should().BeTrue();
        plan.Armed.Should().Be(mine);
        plan.Click(theirs).Should().BeTrue();
        plan.Blocks.Should().Equal((mine, theirs));
        plan.IsBlocked(theirs).Should().BeTrue();
        plan.Command().Should().BeEquivalentTo(new DeclareBlockersCommand([new BlockerDeclarationDto(mine, theirs)]));

        plan.Click(mine).Should().BeTrue("clicking an assigned blocker removes the block");
        plan.Command().Should().BeEquivalentTo(new DeclareBlockersCommand([]));
    }

    [Fact]
    public void PickSet_RespectsMinAndMax_AndSinglePickReplaces()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        var one = new PickSet(ids, 1, 1);
        one.Toggle(ids[0]);
        one.Toggle(ids[1]);
        one.Picked.Should().Equal(ids[1]);

        var two = new PickSet(ids, 2, 2);
        two.Toggle(ids[0]);
        two.CanConfirm.Should().BeFalse();
        two.Toggle(ids[1]);
        two.Toggle(ids[2]).Should().BeFalse("already at the maximum");
        two.CanConfirm.Should().BeTrue();
    }

    [Fact]
    public void Piles_ScryMovesCards_AndKeepsTopOrder()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var piles = new PileSort([a, b, c]);
        piles.Move(b);
        piles.Earlier(c);

        piles.Scry().Should().BeEquivalentTo(new ChooseScryCommand([b], [c, a]), o => o.WithStrictOrdering());
        piles.Surveil().Should().BeEquivalentTo(new ChooseSurveilCommand([b], [c, a]), o => o.WithStrictOrdering());
    }

    [Fact]
    public void OrderList_MovesItems()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var list = new OrderList([a, b]);
        list.MoveDown(0).Should().BeTrue();
        list.Items.Should().Equal(b, a);
        list.MoveUp(0).Should().BeFalse();
    }

    [Fact]
    public void DamageSplit_StartsEven_AndMustSumToTheTotal()
    {
        var t1 = Guid.NewGuid();
        var t2 = Guid.NewGuid();
        var prompt = new DamageDivisionPrompt(Make.Dto(nameof(ChooseDamageDivisionCommand)), "Arc", 3,
            [new DamageDivisionTarget(t1, "A", 1), new DamageDivisionTarget(t2, "B", 1)]);
        var split = new DamageSplit(prompt);

        split.Amounts.Should().Equal(2, 1);
        split.CanConfirm.Should().BeTrue();
        split.Increase(1).Should().BeFalse("nothing left to assign");
        split.Decrease(1).Should().BeFalse("each target gets at least 1 (CR 601.2d)");
        split.Decrease(0);
        split.CanConfirm.Should().BeFalse();
        split.Increase(1);
        split.Command().Should().BeEquivalentTo(new ChooseDamageDivisionCommand(
            [new DamageDivisionAllocationDto(t1, 1), new DamageDivisionAllocationDto(t2, 2)]));
    }

    [Fact]
    public void DamageSplit_UsesSuggestionsAndEachRecipientsMinimum()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var split = new DamageSplit(new DamageDivisionPrompt(Make.Dto(nameof(ChooseDamageDivisionCommand)), "Source", 4,
            [new DamageDivisionTarget(first, "Blocker", 0, 1), new DamageDivisionTarget(second, "Blocker", 2, 3)]));

        split.Amounts.Should().Equal(1, 3);
        split.CanConfirm.Should().BeTrue();
        split.Decrease(1).Should().BeTrue();
        split.Decrease(1).Should().BeFalse();
        split.CanConfirm.Should().BeFalse();
        split.Increase(1).Should().BeTrue();
        split.Decrease(0).Should().BeTrue();
        split.Decrease(0).Should().BeFalse();
        split.Increase(1).Should().BeTrue();
        split.CanConfirm.Should().BeTrue();
        split.Command().Should().BeOfType<ChooseDamageDivisionCommand>().Which.Allocations
            .Should().Equal(new DamageDivisionAllocationDto(first, 0), new DamageDivisionAllocationDto(second, 4));
    }

    [Fact]
    public void DamageSplit_KeepsTheAttackedPlaneswalkerAndDefendingPlayerDistinct()
    {
        var planeswalker = Guid.NewGuid();
        var player = Guid.NewGuid();
        var split = new DamageSplit(new DamageDivisionPrompt(Make.Dto(nameof(ChooseDamageDivisionCommand)),
            "Thrasta, Tempest's Roar", 7,
            [new DamageDivisionTarget(planeswalker, "Liliana of the Veil", 3, 3),
             new DamageDivisionTarget(player, "Bob", 0, 4)]));

        split.TrySetAmount(0, 2).Should().BeFalse();
        split.TrySetAmount(1, 2).Should().BeTrue();
        split.TrySetAmount(0, 5).Should().BeTrue();
        split.CanConfirm.Should().BeTrue();
        split.Command().Should().BeOfType<ChooseDamageDivisionCommand>().Which.Allocations.Should().Equal(
            new DamageDivisionAllocationDto(planeswalker, 5), new DamageDivisionAllocationDto(player, 2));
    }

    [Fact]
    public void DamageSplit_CanEnterLargeAmountsAcrossReorderedRecipientIds()
    {
        var blocker = Guid.NewGuid();
        var defender = Guid.NewGuid();
        var old = new DamageSplit(new DamageDivisionPrompt(Make.Dto(nameof(ChooseDamageDivisionCommand)), "Source", int.MaxValue,
            [new DamageDivisionTarget(blocker, "Creature", 0, int.MaxValue), new DamageDivisionTarget(defender, "Player", 0, 0)]));

        var player = Guid.NewGuid();
        var reopened = new DamageSplit(new DamageDivisionPrompt(Make.Dto(nameof(ChooseDamageDivisionCommand)), "Source", int.MaxValue,
            [new DamageDivisionTarget(player, "Player", 0, 0), new DamageDivisionTarget(blocker, "Creature", 1, int.MaxValue)]));
        reopened.TrySetAmount(0, int.MaxValue - 1).Should().BeTrue();
        reopened.Remaining.Should().Be(1L - int.MaxValue);
        reopened.CanConfirm.Should().BeFalse();
        reopened.TrySetAmount(1, 0).Should().BeFalse();
        reopened.TrySetAmount(1, 1).Should().BeTrue();
        reopened.CanConfirm.Should().BeTrue();
        reopened.Command().Should().BeOfType<ChooseDamageDivisionCommand>().Which.Allocations.Should().Equal(
            new DamageDivisionAllocationDto(player, int.MaxValue - 1), new DamageDivisionAllocationDto(blocker, 1));
        old.Amounts.Should().Equal(int.MaxValue, 0);
    }

    [Fact]
    public void NumberEntry_Clamps()
    {
        var x = new NumberEntry(1, 3);
        x.Decrease();
        x.Value.Should().Be(1);
        x.Set(9);
        x.Value.Should().Be(3);
        new NumberEntry(0, null).Max.Should().BeNull();
    }

    // ── Pass preference ─────────────────────────────────────────────────

    private static readonly HashSet<string> Stops = ["End"];

    [Fact]
    public void AutoPass_OnlyManaAbilities_Passes()
    {
        var prompt = Make.Priority(abilities: [Make.Ability("Mana")]);
        AutoPass.ShouldPass(prompt, Make.View(), false, Stops).Should().BeTrue();
    }

    [Fact]
    public void AutoPass_AnythingToPlay_DoesNotPass()
    {
        AutoPass.ShouldPass(Make.Priority(lands: [Guid.NewGuid()]), Make.View(), false, Stops).Should().BeFalse();
        AutoPass.ShouldPass(Make.Priority(casts: [Guid.NewGuid()]), Make.View(), false, Stops).Should().BeFalse();
        AutoPass.ShouldPass(Make.Priority(abilities: [Make.Ability("Activated")]), Make.View(), false, Stops).Should().BeFalse();
    }

    [Fact]
    public void AutoPass_FullControl_AndPhaseStops_KeepThePrompt()
    {
        var prompt = Make.Priority();
        AutoPass.ShouldPass(prompt, Make.View(), true, Stops).Should().BeFalse("full control");
        AutoPass.ShouldPass(prompt, Make.View(yourTurn: false, phase: "End"), false, Stops).Should().BeFalse("stop at the bot's end step");
        AutoPass.ShouldPass(prompt, Make.View(yourTurn: true, phase: "End"), false, Stops).Should().BeTrue("stops apply to the bot's turn");
    }

    [Fact]
    public void AutoPass_WithoutAnActionList_NeverPasses()
    {
        var prompt = (PriorityPrompt)PromptClassifier.Classify(Make.Dto(nameof(PassPriorityCommand)));
        AutoPass.ShouldPass(prompt, Make.View(), false, Stops).Should().BeFalse();
    }

    [Fact]
    public void PriorityHint_NothingInHandToPlay_NamesTheAbilityInstead()
    {
        // Nothing glows in hand: the hint never says "click a glowing card"; it names what can be used.
        var mire = Make.Card("Bloodstained Mire");
        var view = Make.View().WithPlayer(Make.Me, p => p with { Lands = [mire] });
        var prompt = Make.Priority(abilities: [new AbilityRefDto(mire.InstanceId, Guid.NewGuid(), "Activated")]);
        PriorityCopy.Hint(prompt, view).Should().Be("Nothing to play: pass, or use Bloodstained Mire.");
    }

    [Fact]
    public void PriorityHint_WithSomethingToPlay_SaysClickAGlowingCard()
    {
        PriorityCopy.Hint(Make.Priority(casts: [Guid.NewGuid()]), Make.View()).Should().Be("Click a glowing card to play it, or pass.");
        PriorityCopy.Hint(Make.Priority(), Make.View()).Should().Be("Pass to move on.");
    }

    [Fact]
    public void PriorityHint_OnlyAnAbility_WhileTheirSpellIsOnTheStack()
    {
        var mire = Make.Card("Bloodstained Mire");
        var bolt = new StackItemView(Guid.NewGuid(), "Spell", Make.Bot, "Lightning Bolt", false);
        var view = Make.View(stack: [bolt]).WithPlayer(Make.Me, p => p with { Lands = [mire] });
        var prompt = Make.Priority(abilities: [new AbilityRefDto(mire.InstanceId, Guid.NewGuid(), "Activated")]);
        PriorityCopy.Hint(prompt, view).Should().Be("Use Bloodstained Mire to respond, or pass to let it resolve.");
    }

    [Fact]
    public void PriorityCopy_TheirSpellOnTop_SaysItResolvesIfYouPass_AndTheButtonPasses()
    {
        var bolt = new StackItemView(Guid.NewGuid(), "Spell", Make.Bot, "Lightning Bolt", false);
        var view = Make.View(stack: [bolt]);
        PriorityCopy.Heading(Make.Priority(), view).Should().Be("Bot's Lightning Bolt will resolve if you pass");
        PriorityCopy.Primary(view).Should().Be("Pass");
    }

    [Fact]
    public void PriorityCopy_TheirTriggerOnTop_NamesIt()
    {
        var trigger = new StackItemView(Guid.NewGuid(), "TriggeredAbility", Make.Bot, "Thundering Falls trigger", false);
        var view = Make.View(stack: [trigger]);
        PriorityCopy.Heading(Make.Priority(), view).Should().Be("Bot's Thundering Falls trigger will resolve if you pass");
        PriorityCopy.Primary(view).Should().Be("Pass");
    }

    [Fact]
    public void PriorityCopy_YourSpellOnTop_ResolvesWhenBothPass()
    {
        var dart = new StackItemView(Guid.NewGuid(), "Spell", Make.Me, "Lava Dart", false);
        var view = Make.View(stack: [dart]);
        PriorityCopy.Heading(Make.Priority(), view).Should().Be("Your Lava Dart resolves if Bot passes too");
        PriorityCopy.Primary(view).Should().Be("Resolve");
    }

    // ── Priority with your own spell on the stack (CR 117.3c) ──────────
    // After you cast, priority comes back to you. The rule: with nothing else to cast or activate
    // (only mana abilities), the client passes for you, so a cast never needs a second click; with
    // something castable (you may want to respond to your own spell), it stops on "Resolve". Full
    // control always stops.

    [Fact]
    public void AutoPass_YourSpellOnTop_NothingElseToCast_Passes()
    {
        var dart = new StackItemView(Guid.NewGuid(), "Spell", Make.Me, "Lava Dart", false);
        var view = Make.View(stack: [dart]);
        AutoPass.ShouldPass(Make.Priority(abilities: [Make.Ability("Mana")]), view, false, Stops).Should().BeTrue();
        AutoPass.ShouldPass(Make.Priority(abilities: [Make.Ability("Mana")]), view, true, Stops).Should().BeFalse("full control");
    }

    [Fact]
    public void AutoPass_YourSpellOnTop_SomethingCastable_StopsOnResolve()
    {
        var dart = new StackItemView(Guid.NewGuid(), "Spell", Make.Me, "Lava Dart", false);
        var view = Make.View(stack: [dart]);
        var prompt = Make.Priority(casts: [Guid.NewGuid()]);
        AutoPass.ShouldPass(prompt, view, false, Stops).Should().BeFalse();
        PriorityCopy.Heading(prompt, view).Should().Be("Your Lava Dart resolves if Bot passes too");
        PriorityCopy.Hint(prompt, view).Should().Be("Click a glowing card to respond first, or pass.");
        PriorityCopy.Primary(view).Should().Be("Resolve");
    }

    // ── Cast options (CR 601.2b) ────────────────────────────────────────

    private static PriorityPrompt WithOptions(Guid[] casts, params CastOptionDto[] options) =>
        (PriorityPrompt)PromptClassifier.Classify(Make.Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], casts, [], options),
        });

    [Fact]
    public void CastChoice_OneWay_CastsAtOnce_WithItsId_NoneListed_CastsFromHand()
    {
        var bolt = Guid.NewGuid();
        CastChoice.For(WithOptions([bolt], new CastOptionDto("n", bolt, "Hand", "Normal", "{R}", "Cast Lightning Bolt")), bolt)
            .Should().Be(new CastChoice.Direct("n"));
        CastChoice.For(Make.Priority(casts: [bolt]), bolt).Should().Be(new CastChoice.Direct(null));
    }

    [Fact]
    public void CastChoice_OneWayThatTakesAPermanent_AsksAndKeepsItsIdAndCost()
    {
        var card = Make.Card("Lava Dart", land: false);
        var option = new CastOptionDto("flashback", card.InstanceId, "Graveyard", "Flashback", "{0}",
            "Flashback — Sacrifice a Mountain", SpendsOtherPermanents: true);
        var prompt = WithOptions([card.InstanceId], option);
        var rows = CardActions.For(prompt, card, null, "Graveyard");
        CardActions.ActsAtOnce(rows).Should().BeFalse();
        CastChoice.For(prompt, card.InstanceId).Should().BeOfType<CastChoice.Ask>();
        var row = rows.Should().ContainSingle().Which;
        row.Command.Should().BeOfType<CastSpellCommand>().Which.CastOptionId.Should().Be(option.Id);
        row.Text.Should().Be(option.Label);
        CardActions.Sheet(card.Name, rows).Question.Should().Be("Pay this cost?");
    }

    [Fact]
    public void CastChoice_SeveralWays_AsksWithTheEnginesLabels_InItsOrder()
    {
        var force = Guid.NewGuid();
        var prompt = WithOptions([force],
            new CastOptionDto("n", force, "Hand", "Normal", "{1}{U}{U}", "Cast Force of Negation"),
            new CastOptionDto("p1", force, "Hand", "Pitch", "{0}", "Exile Brazen Borrower instead"),
            new CastOptionDto("p2", force, "Hand", "Pitch", "{0}", "Exile Consider instead"));
        CastChoice.For(prompt, force).Should().BeOfType<CastChoice.Ask>()
            .Which.Options.Select(o => o.Label).Should().Equal("Cast Force of Negation", "Exile Brazen Borrower instead", "Exile Consider instead");
    }

    [Theory]
    [InlineData("Cast Force of Negation", "{1}{U}{U}", "Cast Force of Negation  {1}{U}{U}")]
    [InlineData("Flashback — {2}{R}", "{2}{R}", "Flashback — {2}{R}")]
    [InlineData("Flashback — Sacrifice a Mountain", "{0}", "Flashback — Sacrifice a Mountain")]
    [InlineData("Exile Opt from your hand rather than pay Force of Negation's mana cost", "", "Exile Opt from your hand rather than pay Force of Negation's mana cost")]
    // Engine #3833: the cost is the true total. Under Trinisphere a free pitch costs {3}; a
    // printed-cost label gets the total beside it when they differ.
    [InlineData("Exile Opt from your hand rather than pay Force of Negation's mana cost", "{3}", "Exile Opt from your hand rather than pay Force of Negation's mana cost  {3}")]
    [InlineData("Cast Skewer the Critics for its spectacle cost {R}", "{1}{R}", "Cast Skewer the Critics for its spectacle cost {R}  (total {1}{R})")]
    public void CastChoice_RowText_AddsTheCost_OnlyWhenTheLabelHasNone(string label, string cost, string expected) =>
        CastChoice.RowText(new CastOptionDto("o", Guid.NewGuid(), "Hand", "Normal", cost, label)).Should().Be(expected);

    [Fact]
    public void CastableFrom_CountsEachGraveyardOrExileCardOnce()
    {
        var dart = Guid.NewGuid();
        var other = Guid.NewGuid();
        var prompt = WithOptions([dart, other],
            new CastOptionDto("f1", dart, "Graveyard", "Flashback", "{0}", "Flashback: sacrifice a Mountain"),
            new CastOptionDto("f2", dart, "Graveyard", "Flashback", "{0}", "Flashback: sacrifice another Mountain"),
            new CastOptionDto("x", other, "Exile", "FromExile", "{2}", "Cast from exile"));
        prompt.CastableFrom("Graveyard").Should().Equal(dart);
        CastChoice.CountFrom(prompt, "Exile").Should().Be(1);
        CastChoice.CountFrom(prompt, "Hand").Should().Be(0);
        CastChoice.CountFrom(null, "Graveyard").Should().Be(0);
    }

    [Fact]
    public void PriorityCopy_EmptyStack_KeepsPass_TheDataDoesNotSayWhatComesNext() =>
        PriorityCopy.Primary(Make.View()).Should().Be("Pass");
}

public class RejectionTextTests
{
    [Fact]
    public void CommandNameDropped_IdsBecomeNames_UnknownIdsSaySo()
    {
        var bolt = Guid.NewGuid();
        var reason = $"ChooseTargetsCommand selected instance {bolt}, which is not in the offered pool; also {Guid.NewGuid()}.";

        RejectionText.For(reason, id => id == bolt ? "Lightning Bolt" : null)
            .Should().Be("Not allowed: Selected Lightning Bolt, which is not in the offered pool; also an unknown object.");
    }

    [Fact]
    public void NoReason_IsNull() => RejectionText.For(null, _ => null).Should().BeNull();

    [Fact]
    public void ANotice_SaysTheActionWasTakenBack_WithNames()
    {
        // CR 734.1: the engine reversed the player's last cast and says why, once.
        var bolt = Guid.NewGuid();
        RejectionText.Notice($"Cannot cast {bolt}: no legal target (CR 601.2c).", id => id == bolt ? "Lightning Bolt" : null)
            .Should().Be("Taken back: Cannot cast Lightning Bolt: no legal target (CR 601.2c).");
        RejectionText.Notice(null, _ => null).Should().BeNull();
    }
}

public class KeyHintTests
{
    [Theory]
    [InlineData("Pass  ·  Space", "Pass", "Space")]
    [InlineData("Attack with 1  ·  Space", "Attack with 1", "Space")]
    [InlineData("Clear blocks  ·  Esc", "Clear blocks", "Esc")]
    [InlineData("Concede", "Concede", null)]
    [InlineData("Bot · Burn", "Bot · Burn", null)]
    public void Split_TheActionFromItsKey(string text, string label, string? key) =>
        Majik.Client.Ui.Interaction.KeyHint.Split(text).Should().Be((label, key));


    [Fact]
    public void AGrantedManaAbilityDoesNotHideATurnUpOnTheSamePermanent()
    {
        var mana = Make.Ability("Mana");
        var card = Make.Card("Face-down permanent", land: false, id: mana.PermanentInstanceId,
            activatable: [mana], highlight: CardHighlight.Playable) with { IsFaceDown = true };
        var view = Make.View();
        view = view.WithPlayer(Make.Me, p => p with { NonLands = [card] });
        var offer = new TurnFaceUpOptionDto("a/1/f0", card.InstanceId, "Turn face up", "{G}");
        var prompt = Make.Priority(abilities: [mana], turnUp: [offer]);
        CardVisuals.Default(card, BoardZone.Battlefield, prompt).Glow.Should().Be(CardGlow.Playable);
        LayoutAuditRules.AllowedGlows(view, prompt)[card.InstanceId].Should().Equal(CardGlow.Playable);
        CardVisuals.Default(card, BoardZone.Battlefield, Make.Priority(abilities: [mana])).Glow.Should().Be(CardGlow.None);
    }

    [Fact]
    public void AutoPass_AWindowWhoseOnlyActionIsATurnUp_IsNeverPassed()
    {
        // CR 116.2b: the engine lists it beside the mana abilities; the client must not pass the window for you.
        var option = new TurnFaceUpOptionDto("a/1/f0", Guid.NewGuid(), "Turn face up", "{1}{G}");
        var prompt = Make.Priority(abilities: [Make.Ability("Mana")], turnUp: [option]);
        var stops = new HashSet<string> { "End" };

        AutoPass.ShouldPass(prompt, Make.View(), false, stops).Should().BeFalse();
        AutoPass.ShouldPass(Make.Priority(abilities: [Make.Ability("Mana")], turnUp: []), Make.View(), false, stops).Should().BeTrue("nothing to turn up: as before");
    }

    [Fact]
    public void PriorityCopy_OnlyATurnUp_SaysSo_WithOrWithoutASpellOnTheStack()
    {
        var option = new TurnFaceUpOptionDto("a/1/f0", Guid.NewGuid(), "Turn face up", "{1}{G}");
        var prompt = Make.Priority(turnUp: [option]);

        PriorityCopy.Heading(prompt, Make.View()).Should().Be("Your turn: main phase");
        PriorityCopy.Hint(prompt, Make.View()).Should().Be("Nothing to play: pass, or click a glowing face-down permanent to turn it face up (nothing goes on the stack).");
        var onStack = Make.View(stack: [new StackItemView(Guid.NewGuid(), "Spell", Make.Bot, "Lightning Bolt", false)]);
        PriorityCopy.Hint(prompt, onStack).Should().Be("Click a glowing face-down permanent to turn it face up (nothing goes on the stack), or pass to let it resolve.");
    }
}
