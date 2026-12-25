using Majik.Client.Session.Scripting;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Tests;

/// <summary>One test per prompt shape the engine can raise, built from hand-made DTOs.</summary>
public class SimplePromptAnswererTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Opponent = Guid.NewGuid();
    private readonly SimplePromptAnswerer _answerer = new();

    private static CardSnapshotDto Card(string name = "Card") =>
        new(Guid.NewGuid(), name, "", ["Instant"], null, null, false, false, []);

    private static GameStateDto State(params CardSnapshotDto[] myHand)
    {
        static ZoneDto Z(params CardSnapshotDto[] c) => new(c);
        var me = new PlayerDto(Me, "Me", 20, false, ManaPoolDto.Empty, Z(myHand), Z(), Z(), Z(), Z());
        var opp = new PlayerDto(Opponent, "Bot", 20, false, ManaPoolDto.Empty, Z(), Z(), Z(), Z(), Z());
        return new GameStateDto(Guid.NewGuid(), 1, "PreCombatMain", Me, [me, opp], [], Me);
    }

    private static PromptDto Prompt(params string[] kinds) => new(Guid.NewGuid(), Me, kinds);

    private GameCommand Answer(PromptDto prompt, GameStateDto? state = null)
    {
        var command = _answerer.Answer(prompt, state ?? State());
        command.PlayerId.Should().Be(Me);
        return command;
    }

    [Fact]
    public void Mulligan_Keeps() =>
        Answer(Prompt(nameof(MulliganCommand))).Should().Be(new MulliganCommand(true) { PlayerId = Me });

    [Fact]
    public void BottomCards_PutsTheFirstNHandCardsOnTheBottom()
    {
        var hand = new[] { Card("a"), Card("b"), Card("c") };
        var cmd = Answer(Prompt(nameof(ChooseCardsToBottomCommand)) with { BottomCount = 2 }, State(hand));
        cmd.Should().BeOfType<ChooseCardsToBottomCommand>()
            .Which.CardInstanceIds.Should().Equal(hand[0].InstanceId, hand[1].InstanceId);
    }

    [Fact]
    public void BottomCards_WithoutACount_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt(nameof(ChooseCardsToBottomCommand)), State(Card())))
            .Should().Throw<UnanswerablePromptException>();

    [Fact]
    public void Priority_Passes() =>
        Answer(Prompt(nameof(PassPriorityCommand), nameof(PlayLandCommand), nameof(CastSpellCommand)))
            .Should().BeOfType<PassPriorityCommand>();

    [Fact]
    public void PayMana_WhenTheEngineSaysAutoPayCannotPay_CancelsTheCast() =>
        Answer(Prompt(nameof(ChooseManaCommand), nameof(CancelCastCommand)) with
        {
            ManaPayment = new ManaPaymentViewDto(null, Guid.NewGuid(), "Kozilek's Command", "{X}{C}{C}", "{X}{C}{C}", AutoPayAvailable: false),
        }).Should().BeOfType<CancelCastCommand>();

    [Fact]
    public void PayMana_WhenAutoPayCannotPay_NamesOfferedSourcesOnce_ThenCancels()
    {
        ManaSourceOptionDto Treasure() => new(Guid.NewGuid(), "Treasure", ["R"], SpendsPermanent: true, CostNote: null);
        var sources = new[] { Treasure(), Treasure(), Treasure(), Treasure() };
        var prompt = Prompt(nameof(ChooseManaCommand), nameof(CancelCastCommand)) with
        {
            ManaPayment = new ManaPaymentViewDto(Guid.NewGuid(), Guid.NewGuid(), "Spell", "{2}{R}", "{2}{R}",
                AutoPayAvailable: false, PayableSources: sources),
        };
        var answerer = new SimplePromptAnswerer(AnswerPolicy.Active);

        answerer.Answer(prompt, State()).Should().BeOfType<ChooseManaCommand>()
            .Which.SourceInstanceIds.Should().Equal(sources.Take(3).Select(s => s.PermanentId));
        answerer.Answer(prompt, State()).Should().BeOfType<CancelCastCommand>("naming them did not pay it");
    }

    [Fact]
    public void Mode_WhenNoModeCanBeChosen_CancelsTheCast_IfOffered()
    {
        // CR 601.2: Drown in the Loch with neither mode choosable; the engine offers the cancel.
        ModeOptionDto Off(int i) => new(i, "mode") { IsChoosable = false, UnavailableReason = "No legal target" };
        Answer(Prompt(nameof(ChooseModeCommand), nameof(CancelCastCommand)) with { ModeOptions = [Off(0), Off(1)] })
            .Should().BeOfType<CancelCastCommand>();
        FluentActions.Invoking(() => Answer(Prompt(nameof(ChooseModeCommand)) with { ModeOptions = [Off(0), Off(1)] }))
            .Should().Throw<UnanswerablePromptException>();
    }

    [Fact]
    public void Targets_WithNoCandidates_CancelsTheCast_IfOffered() =>
        Answer(Prompt(nameof(ChooseTargetsCommand), nameof(CancelCastCommand)))
            .Should().BeOfType<CancelCastCommand>();

    [Fact]
    public void PayMana_AutoPays() =>
        Answer(Prompt(nameof(ChooseManaCommand), nameof(CancelCastCommand)))
            .Should().BeOfType<ChooseManaCommand>().Which.SourceInstanceIds.Should().BeEmpty();

    [Fact]
    public void Targets_PicksTheFirstCardCandidate()
    {
        var a = Card("a");
        var prompt = Prompt(nameof(ChooseTargetsCommand)) with
        {
            Candidates = [a, Card("b")],
            PlayerCandidates = [new PlayerCandidateDto(Opponent, "Bot", 20)],
        };
        Answer(prompt).Should().BeOfType<ChooseTargetsCommand>().Which.TargetInstanceIds.Should().Equal(a.InstanceId);
    }

    [Fact]
    public void Targets_PicksAPlayerWhenNoCardIsOffered()
    {
        var prompt = Prompt(nameof(ChooseTargetsCommand)) with { PlayerCandidates = [new PlayerCandidateDto(Opponent, "Bot", 20)] };
        Answer(prompt).Should().BeOfType<ChooseTargetsCommand>().Which.TargetInstanceIds.Should().Equal(Opponent);
    }

    [Fact]
    public void Targets_PicksAStackObjectWhenThatIsAllThereIs()
    {
        var spell = Guid.NewGuid();
        var prompt = Prompt(nameof(ChooseTargetsCommand)) with { StackCandidates = [new StackCandidateDto(spell, "Bolt", Opponent)] };
        Answer(prompt).Should().BeOfType<ChooseTargetsCommand>().Which.TargetInstanceIds.Should().Equal(spell);
    }

    // #116: an "up to" requirement (CR 115.1b, engine #4356 TargetsView MinTargets 0) is sometimes
    // answered with no target, so full games and click games reach the "No target" path.
    private static PromptDto UpToOne(CardSnapshotDto card) => Prompt(nameof(ChooseTargetsCommand)) with
    {
        Candidates = [card], TargetsView = new TargetsViewDto(0, 1, 0, 1),
    };

    [Fact]
    public void Targets_UpTo_AlternateNoneAndOne_StartingWithNoneForSeedZero()
    {
        var card = Card();
        var answers = Enumerable.Range(0, 4)
            .Select(_ => ((ChooseTargetsCommand)Answer(UpToOne(card))).TargetInstanceIds.Count).ToList();
        answers.Should().Equal(0, 1, 0, 1);
    }

    [Fact]
    public void Targets_UpTo_TheSeedDecidesWhichComesFirst()
    {
        var card = Card();
        var odd = new SimplePromptAnswerer(AnswerPolicy.Active, seed: 1);
        var even = new SimplePromptAnswerer(AnswerPolicy.Active, seed: 2);
        ((ChooseTargetsCommand)odd.Answer(UpToOne(card), State())).TargetInstanceIds.Should().Equal(card.InstanceId);
        ((ChooseTargetsCommand)even.Answer(UpToOne(card), State())).TargetInstanceIds.Should().BeEmpty();
    }

    [Fact]
    public void Targets_UpTo_WithNoCandidates_AnswersNoneRatherThanCancel() =>
        Answer(Prompt(nameof(ChooseTargetsCommand), nameof(CancelCastCommand)) with { TargetsView = new TargetsViewDto(0, 1, 0, 1) })
            .Should().BeOfType<ChooseTargetsCommand>().Which.TargetInstanceIds.Should().BeEmpty();

    [Fact]
    public void Targets_TakeTheMinimum_WhenItIsMoreThanOne()
    {
        var a = Card("A");
        var b = Card("B");
        var c = Card("C");
        Answer(Prompt(nameof(ChooseTargetsCommand)) with { Candidates = [a, b, c], TargetsView = new TargetsViewDto(2, 3, 0, 1) })
            .Should().BeOfType<ChooseTargetsCommand>().Which.TargetInstanceIds.Should().Equal(a.InstanceId, b.InstanceId);
    }

    [Fact]
    public void Targets_WithNoCandidates_SubmitsNone() =>
        Answer(Prompt(nameof(ChooseTargetsCommand)))
            .Should().BeOfType<ChooseTargetsCommand>().Which.TargetInstanceIds.Should().BeEmpty();

    [Fact]
    public void ChooseX_IsTheEngineMinimum() =>
        Answer(Prompt(nameof(ChooseXCommand)) with { MinX = 1, MaxX = 4 }).Should().Be(new ChooseXCommand(1) { PlayerId = Me });

    [Fact]
    public void ChooseX_WithoutAMinimum_IsZero() =>
        Answer(Prompt(nameof(ChooseXCommand))).Should().Be(new ChooseXCommand(0) { PlayerId = Me });

    [Fact]
    public void ChooseMode_SkipsModesThatCannotBeChosen() =>
        Answer(Prompt(nameof(ChooseModeCommand)) with
        {
            ModeOptions = [new ModeOptionDto(0, "counter target spell", false, "No legal target: target spell."), new ModeOptionDto(1, "draw a card")],
            MinModes = 1, MaxModes = 1,
        }).Should().Be(new ChooseModeCommand(1) { PlayerId = Me });

    [Fact]
    public void ChooseMode_NoChoosableMode_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt(nameof(ChooseModeCommand)) with
        {
            ModeOptions = [new ModeOptionDto(0, "counter target spell", false, "No legal target")], MinModes = 1, MaxModes = 1,
        })).Should().Throw<UnanswerablePromptException>();

    [Fact]
    public void ChooseModes_PicksOnlyChoosableOnes()
    {
        var options = new List<ChoiceOptionDto> { new(Guid.NewGuid(), "Value", "counter"), new(Guid.NewGuid(), "Value", "damage"), new(Guid.NewGuid(), "Value", "draw") };
        var cmd = Answer(Prompt(nameof(ChoiceCommand)) with
        {
            ChoiceOptions = options,
            ChoiceView = new ChoiceViewDto("PickN", 2, 2),
            ModeOptions = [new ModeOptionDto(0, "counter", false, "No legal target"), new ModeOptionDto(1, "damage"), new ModeOptionDto(2, "draw")],
            MinModes = 2, MaxModes = 2,
        }).Should().BeOfType<ChoiceCommand>().Subject;
        cmd.SelectedInstanceIds.Should().Equal(options[1].Id, options[2].Id);
    }

    [Fact]
    public void ChooseMode_IsTheFirstOfferedMode() =>
        Answer(Prompt(nameof(ChooseModeCommand)) with
        {
            ModeOptions = [new ModeOptionDto(2, "third"), new ModeOptionDto(0, "first")], MinModes = 1, MaxModes = 1,
        }).Should().Be(new ChooseModeCommand(2) { PlayerId = Me });

    [Fact]
    public void ChooseMode_WithoutModes_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt(nameof(ChooseModeCommand))))
            .Should().Throw<UnanswerablePromptException>();

    [Fact]
    public void OrderTriggers_ListsEveryTriggerInTheOrderShown()
    {
        var a = new TriggerOptionDto(Guid.NewGuid(), Guid.NewGuid(), "Chancellor of the Tangle", "Add {G}.");
        var b = new TriggerOptionDto(Guid.NewGuid(), Guid.NewGuid(), "Chancellor of the Tangle", "Add {G}.");
        Answer(Prompt(nameof(OrderTriggersCommand)) with { TriggerOptions = [a, b] })
            .Should().BeOfType<OrderTriggersCommand>().Which.StackObjectIdsInOrder.Should().Equal(a.TriggerId, b.TriggerId);
    }

    [Fact]
    public void OrderTriggers_WithoutTriggerOptions_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt(nameof(OrderTriggersCommand))))
            .Should().Throw<UnanswerablePromptException>().Which.Prompt.ExpectedKinds.Should().Contain(nameof(OrderTriggersCommand));

    [Fact]
    public void Attackers_DeclaresNone() =>
        Answer(Prompt(nameof(DeclareAttackersCommand))).Should().BeOfType<DeclareAttackersCommand>().Which.Attackers.Should().BeEmpty();

    [Fact]
    public void Blockers_DeclaresNone() =>
        Answer(Prompt(nameof(DeclareBlockersCommand))).Should().BeOfType<DeclareBlockersCommand>().Which.Blockers.Should().BeEmpty();

    [Fact]
    public void Blockers_UsesOrderedEngineDefaultWithTheSameBlockerTwice()
    {
        var blocker = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        BlockerDeclarationDto[] pairs = [new(blocker, second), new(blocker, first)];
        var prompt = Prompt(nameof(DeclareBlockersCommand)) with
        {
            BlockOptions = [new(blocker, [first, second], false, MaxAttackers: 2, RequirementWeights: [1, 1])],
            RequirementsToObey = 2,
            DefaultBlocks = pairs,
        };
        Answer(prompt).Should().BeOfType<DeclareBlockersCommand>().Which.Blockers.Should().Equal(pairs);
        Answer(prompt with { ProposedBlockers = [pairs[1], pairs[0]] })
            .Should().BeOfType<DeclareBlockersCommand>().Which.Blockers.Should().Equal(pairs[1], pairs[0]);
    }

    [Fact]
    public void Scry_KeepsEverythingOnTopInOrder()
    {
        var a = Card("a"); var b = Card("b");
        var cmd = Answer(Prompt(nameof(ChooseScryCommand)) with { ScryView = [a, b] }).Should().BeOfType<ChooseScryCommand>().Subject;
        cmd.ToBottomInstanceIds.Should().BeEmpty();
        cmd.TopOrderInstanceIds.Should().Equal(a.InstanceId, b.InstanceId);
    }

    [Fact]
    public void Surveil_KeepsEverythingOnTopInOrder()
    {
        var a = Card("a"); var b = Card("b");
        var cmd = Answer(Prompt(nameof(ChooseSurveilCommand)) with { SurveilView = [a, b] }).Should().BeOfType<ChooseSurveilCommand>().Subject;
        cmd.ToGraveyardInstanceIds.Should().BeEmpty();
        cmd.TopOrderInstanceIds.Should().Equal(a.InstanceId, b.InstanceId);
    }

    [Fact]
    public void LibraryPick_TakesTheFirstCandidate()
    {
        var a = Card("a");
        Answer(Prompt(nameof(ChooseLibraryPickCommand)) with { Candidates = [a, Card("b")], LibraryView = [a] })
            .Should().Be(new ChooseLibraryPickCommand(a.InstanceId) { PlayerId = Me });
    }

    [Fact]
    public void LibraryPick_WithNoCandidates_FindsNothing() =>
        Answer(Prompt(nameof(ChooseLibraryPickCommand)) with { Candidates = [], LibraryView = [] })
            .Should().Be(new ChooseLibraryPickCommand(null) { PlayerId = Me });

    [Fact]
    public void Reveal_Optional_Declines()
    {
        var a = Card("a");
        var view = new RevealView([a], new HashSet<Guid> { a.InstanceId }, Optional: true, "pick");
        Answer(Prompt(nameof(ChooseFromRevealedCommand)) with { RevealView = view })
            .Should().Be(new ChooseFromRevealedCommand(null) { PlayerId = Me });
    }

    [Fact]
    public void Reveal_Mandatory_PicksTheFirstEligibleInRevealOrder()
    {
        var a = Card("a"); var b = Card("b"); var c = Card("c");
        var view = new RevealView([a, b, c], new HashSet<Guid> { c.InstanceId, b.InstanceId }, Optional: false, "pick");
        Answer(Prompt(nameof(ChooseFromRevealedCommand)) with { RevealView = view })
            .Should().Be(new ChooseFromRevealedCommand(b.InstanceId) { PlayerId = Me });
    }

    [Fact]
    public void Reveal_MandatoryWithNothingEligible_Declines()
    {
        var a = Card("a");
        var view = new RevealView([a], new HashSet<Guid>(), Optional: false, "pick");
        Answer(Prompt(nameof(ChooseFromRevealedCommand)) with { RevealView = view })
            .Should().Be(new ChooseFromRevealedCommand(null) { PlayerId = Me });
    }

    [Fact]
    public void YesNo_SaysNo() =>
        Answer(Prompt(nameof(ChooseYesNoCommand)) with { YesNoView = new YesNoViewDto("Pay 2 life?") })
            .Should().Be(new ChooseYesNoCommand(false) { PlayerId = Me });

    [Theory]
    [InlineData("PickOne", 1, 1, 1)]
    [InlineData("PickN", 2, 3, 2)]
    [InlineData("PickN", 0, 3, 0)]
    [InlineData("OrderedPickN", 2, 2, 2)]
    [InlineData("SplitIntoPiles", 0, 3, 0)]
    public void Choice_PicksTheFirstMinimumOptions(string kind, int min, int max, int expected)
    {
        var options = Options("Card", "a", "b", "c");
        var cmd = Answer(Prompt(nameof(ChoiceCommand)) with { ChoiceOptions = options, ChoiceView = new ChoiceViewDto(kind, min, max) })
            .Should().BeOfType<ChoiceCommand>().Subject;
        cmd.Kind.Should().Be(kind);
        cmd.SelectedInstanceIds.Should().Equal(options.Take(expected).Select(o => o.Id));
    }

    [Fact]
    public void Choice_OverValueOptions_PicksBySyntheticId()
    {
        // A colour choice: no card candidates at all, only value options.
        var options = Options("Value", "White", "Blue");
        var cmd = Answer(Prompt(nameof(ChoiceCommand)) with { ChoiceOptions = options, ChoiceView = new ChoiceViewDto("PickOne", 1, 1) })
            .Should().BeOfType<ChoiceCommand>().Subject;
        cmd.SelectedInstanceIds.Should().Equal(options[0].Id);
    }

    [Fact]
    public void Choice_Order_ListsEveryOption()
    {
        var options = Options("Card", "a", "b");
        var cmd = Answer(Prompt(nameof(ChoiceCommand)) with { ChoiceOptions = options, ChoiceView = new ChoiceViewDto("Order", 2, 2) })
            .Should().BeOfType<ChoiceCommand>().Subject;
        cmd.SelectedInstanceIds.Should().Equal(options.Select(o => o.Id));
    }

    [Fact]
    public void Choice_YesNo_SaysNo()
    {
        var cmd = Answer(Prompt(nameof(ChoiceCommand)) with { ChoiceOptions = [], ChoiceView = new ChoiceViewDto("YesNo", 0, 1) })
            .Should().BeOfType<ChoiceCommand>().Subject;
        cmd.Kind.Should().Be("YesNo");
        cmd.YesNo.Should().BeFalse();
        cmd.SelectedInstanceIds.Should().BeEmpty();
    }

    [Fact]
    public void Choice_RequiredPickWithNoOptions_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt(nameof(ChoiceCommand)) with { ChoiceOptions = [], ChoiceView = new ChoiceViewDto("PickOne", 1, 1) }))
            .Should().Throw<UnanswerablePromptException>();

    [Fact]
    public void Choice_WithoutAView_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt(nameof(ChoiceCommand)) with { ChoiceOptions = Options("Card", "a") }))
            .Should().Throw<UnanswerablePromptException>();

    [Fact]
    public void Choice_WithoutOptions_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt(nameof(ChoiceCommand)) with { Candidates = [Card()], ChoiceView = new ChoiceViewDto("PickOne", 1, 1) }))
            .Should().Throw<UnanswerablePromptException>();

    private static List<ChoiceOptionDto> Options(string kind, params string[] labels) =>
        labels.Select(l => new ChoiceOptionDto(Guid.NewGuid(), kind, l)).ToList();

    // A card pick as the engine sends it: one option per candidate card, by its instance id.
    private static PromptDto CardPick(int min, int max, params string[] zones)
    {
        var cards = zones.Select(z => Card(z) with { Zone = z }).ToArray();
        return Prompt(nameof(ChoiceCommand)) with
        {
            Candidates = cards,
            ChoiceOptions = cards.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToList(),
            ChoiceView = new ChoiceViewDto("PickOne", min, max),
        };
    }

    private static IReadOnlyList<Guid> Picked(SimplePromptAnswerer answerer, PromptDto prompt) =>
        answerer.Answer(prompt, State()).Should().BeOfType<ChoiceCommand>().Subject.SelectedInstanceIds;

    [Theory]
    [InlineData(AnswerPolicy.Active)]
    [InlineData(AnswerPolicy.Thorough)]
    public void OptionalPickFromOutsideTheGameOrExile_TakesACard_EveryOtherTimeBySeed(AnswerPolicy policy)
    {
        // #169: Karn, the Great Creator −2 and the Wishes ("you may", engine #4400).
        var prompt = CardPick(0, 1, "Sideboard", "Exile");
        var first = new[] { prompt.Candidates![0].InstanceId };
        var odd = new SimplePromptAnswerer(policy, seed: 1);
        var even = new SimplePromptAnswerer(policy, seed: 2);

        Picked(odd, prompt).Should().Equal(first);
        Picked(odd, prompt).Should().BeEmpty("\"Choose none\" stays covered");
        Picked(odd, prompt).Should().Equal(first);
        Picked(even, prompt).Should().BeEmpty();
        Picked(even, prompt).Should().Equal(first);
        Picked(new SimplePromptAnswerer(policy, seed: 1), CardPick(0, 1, "Exile")).Should().HaveCount(1);
    }

    [Fact]
    public void OptionalPickFromOutsideTheGame_Passive_TakesNothing()
    {
        var passive = new SimplePromptAnswerer(AnswerPolicy.Passive, seed: 1);
        Picked(passive, CardPick(0, 1, "Sideboard")).Should().BeEmpty();
        Picked(passive, CardPick(0, 1, "Sideboard")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Hand")]
    [InlineData("Graveyard")]
    public void OptionalPickFromAHandOrGraveyard_TakesACard_EveryOtherTimeBySeed(string zone)
    {
        // Engine #5199: "you may" picks arrive with minimum 0 (CR 608.2d).
        var prompt = CardPick(0, 1, zone);
        var odd = new SimplePromptAnswerer(AnswerPolicy.Active, seed: 1);

        Picked(odd, prompt).Should().Equal(prompt.Candidates![0].InstanceId);
        Picked(odd, prompt).Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, "Library")]
    [InlineData(1, "Sideboard", "Battlefield")]
    [InlineData(2, "Exile", "Exile")] // "up to two": not this rule
    public void OtherOptionalCardPicks_StillTakeNothing(int max, params string[] zones) =>
        Picked(new SimplePromptAnswerer(AnswerPolicy.Thorough, seed: 1), CardPick(0, max, zones)).Should().BeEmpty();

    [Fact]
    public void OptionalValueChoice_StillTakesNothing() =>
        Picked(new SimplePromptAnswerer(AnswerPolicy.Thorough, seed: 1), Prompt(nameof(ChoiceCommand)) with
        {
            ChoiceOptions = Options("Value", "a"),
            ChoiceView = new ChoiceViewDto("PickOne", 0, 1),
        }).Should().BeEmpty();

    [Theory]
    [InlineData(5, 2, new[] { 3, 2 })]
    [InlineData(4, 2, new[] { 2, 2 })]
    [InlineData(3, 3, new[] { 1, 1, 1 })]
    [InlineData(7, 3, new[] { 3, 2, 2 })]
    public void DamageDivision_SplitsEvenly(int total, int targets, int[] expected)
    {
        var rows = Enumerable.Range(0, targets).Select(i => new DamageDivisionTargetDto(Guid.NewGuid(), $"t{i}")).ToList();
        var cmd = Answer(Prompt(nameof(ChooseDamageDivisionCommand)) with
        {
            DamageDivisionView = new DamageDivisionViewDto("Arc Lightning", total, rows),
        }).Should().BeOfType<ChooseDamageDivisionCommand>().Subject;
        cmd.Allocations.Select(a => a.TargetId).Should().Equal(rows.Select(r => r.TargetId));
        cmd.Allocations.Select(a => a.Amount).Should().Equal(expected);
    }

    [Fact]
    public void DamageDivision_UsesTheEnginesCombatSuggestion()
    {
        var blocker = Guid.NewGuid();
        var player = Guid.NewGuid();
        var cmd = Answer(Prompt(nameof(ChooseDamageDivisionCommand)) with
        {
            DamageDivisionView = new DamageDivisionViewDto("Attacker", 6,
                [new DamageDivisionTargetDto(blocker, "Blocker", SuggestedAmount: 5),
                 new DamageDivisionTargetDto(player, "Defender", SuggestedAmount: 1)],
                Combat: true, MinimumPerTarget: 0),
        }).Should().BeOfType<ChooseDamageDivisionCommand>().Subject;
        cmd.Allocations.Should().Equal(new DamageDivisionAllocationDto(blocker, 5), new DamageDivisionAllocationDto(player, 1));
    }

    // ── Active policy ────────────────────────────────────────────────────────

    private static PromptDto Priority(LegalActionsDto legal) =>
        Prompt(nameof(PassPriorityCommand), nameof(PlayLandCommand), nameof(CastSpellCommand)) with { LegalActions = legal };

    private static LegalActionsDto Legal(Guid[]? lands = null, Guid[]? casts = null) =>
        new(lands ?? [], casts ?? [], []);

    [Fact]
    public void Passive_IgnoresLegalActions_AndPasses() =>
        Answer(Priority(Legal([Guid.NewGuid()], [Guid.NewGuid()]))).Should().BeOfType<PassPriorityCommand>();

    [Fact]
    public void Active_PlaysTheFirstPlayableLand_BeforeCasting()
    {
        var land = Guid.NewGuid();
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        active.Answer(Priority(Legal([land, Guid.NewGuid()], [Guid.NewGuid()])), State())
            .Should().Be(new PlayLandCommand(land) { PlayerId = Me });
    }

    [Fact]
    public void Active_CastsTheFirstCastableCard_WhenNoLandIsPlayable()
    {
        var spell = Guid.NewGuid();
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        active.Answer(Priority(Legal(casts: [spell, Guid.NewGuid()])), State())
            .Should().Be(new CastSpellCommand(spell, [], null, null) { PlayerId = Me });
    }

    [Fact]
    public void Active_PassesWhenNothingIsOffered()
    {
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        active.Answer(Priority(Legal()), State()).Should().BeOfType<PassPriorityCommand>();
        active.Answer(Prompt(nameof(PassPriorityCommand)), State()).Should().BeOfType<PassPriorityCommand>();
    }

    [Fact]
    public void Active_DoesNotRetryAnActionAtTheSameWindow()
    {
        // A listed cast can still fail (targets are not prechecked) and come back to the same
        // window with the same offer; trying it again would loop forever.
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        var state = State();
        active.Answer(Priority(Legal(casts: [first, second])), state).Should().BeOfType<CastSpellCommand>()
            .Which.CardInstanceId.Should().Be(first);
        active.Answer(Priority(Legal(casts: [first, second])), state).Should().BeOfType<CastSpellCommand>()
            .Which.CardInstanceId.Should().Be(second);
        active.Answer(Priority(Legal(casts: [first, second])), state).Should().BeOfType<PassPriorityCommand>();

        // A new window (here: the next turn) may try again.
        active.Answer(Priority(Legal(casts: [first])), state with { TurnNumber = 2 }).Should().BeOfType<CastSpellCommand>();
    }

    [Fact]
    public void Active_CastsByTheEnginesCastOption_EachWayOncePerWindow()
    {
        // CR 601.2b: a card with several ways to cast (printed cost, pitch, flashback) is cast by
        // echoing the option's id; each way is tried once at a window, then the next card.
        var force = Guid.NewGuid();
        var dart = Guid.NewGuid();
        var legal = new LegalActionsDto([], [force, dart], [],
        [
            new CastOptionDto("force:normal", force, "Hand", "Normal", "{1}{U}{U}", "Cast Force of Negation"),
            new CastOptionDto("force:pitch", force, "Hand", "Pitch", "{0}", "Exile a blue card instead"),
            new CastOptionDto("dart:flashback", dart, "Graveyard", "Flashback", "{0}", "Flashback: sacrifice a Mountain"),
        ]);
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        var state = State();
        // Each cast is taken back by the engine (CR 734.1: the prompt comes back with a notice).
        var takenBack = Priority(legal) with { Notice = "Taken back" };
        active.Answer(Priority(legal), state).Should().Be(new CastSpellCommand(force, [], null, null, "force:normal") { PlayerId = Me });
        active.Answer(takenBack, state).Should().Be(new CastSpellCommand(force, [], null, null, "force:pitch") { PlayerId = Me });
        active.Answer(takenBack, state).Should().Be(new CastSpellCommand(dart, [], null, null, "dart:flashback") { PlayerId = Me });
        active.Answer(takenBack, state).Should().BeOfType<PassPriorityCommand>();
        active.Findings.Should().BeEmpty("a cast taken back is not a no-op");
    }

    [Fact]
    public void Active_ARefusedCast_IsNotRetried_NorReportedAsANoOp()
    {
        // The engine refuses the cast ("X is not supported yet", #3626): the same prompt stays and
        // the state does not move.
        var sink = Card("Sink into Stupor");
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        var state = State(sink);
        var legal = Legal(casts: [sink.InstanceId]);
        active.Answer(Priority(legal), state).Should().BeOfType<CastSpellCommand>();
        active.Answer(Priority(legal), state).Should().BeOfType<PassPriorityCommand>();
        active.Findings.Should().BeEmpty();
    }

    [Fact]
    public void Active_ACastThatChangesNothing_IsNotRetriedInTheStep_AndIsReported()
    {
        // A spell accepted and resolved to nothing comes back to the same offer once the stack
        // empties again (Majik-Gaming-LLC/majik#3623). The stack growing and emptying must not reopen it.
        var sink = Card("Sink into Stupor");
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        var state = State(sink);
        var legal = Legal(casts: [sink.InstanceId]);
        active.Answer(Priority(legal), state).Should().BeOfType<CastSpellCommand>();
        var onStack = state with { Stack = [new StackObjectDto(Guid.NewGuid(), "Spell", Me, "Sink into Stupor")] };
        active.Answer(Priority(Legal()), onStack with { Seq = state.Seq + 1 }).Should().BeOfType<PassPriorityCommand>();
        active.Answer(Priority(legal), state with { Seq = state.Seq + 2 }).Should().BeOfType<PassPriorityCommand>("never the same cast twice in a step");
        active.Findings.Should().ContainSingle().Which.Should().Contain("Sink into Stupor");
    }

    [Fact]
    public void Active_ASpellReturnedToHandByAnotherObject_IsNotReportedAsANoOp()
    {
        // The bot's Sink into Stupor returns our Psychic Frog spell to hand: the Frog is offered
        // again in the same step, but something moved it; not a no-op.
        var frog = Card("Psychic Frog");
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        var state = State(frog);
        var legal = Legal(casts: [frog.InstanceId]);
        active.Answer(Priority(legal), state).Should().BeOfType<CastSpellCommand>();
        var spell = new StackObjectDto(Guid.NewGuid(), "Spell", Me, "Psychic Frog", SourceCardId: frog.InstanceId);
        var sink = new StackObjectDto(Guid.NewGuid(), "Spell", Opponent, "Sink into Stupor", Targets: [new TargetRefDto(spell.Id, "Spell")]);
        active.Answer(Priority(Legal()), state with { Seq = state.Seq + 1, Stack = [spell, sink] }).Should().BeOfType<PassPriorityCommand>();
        active.Answer(Priority(legal), state with { Seq = state.Seq + 2 }).Should().BeOfType<PassPriorityCommand>("never the same cast twice in a step");
        active.Findings.Should().BeEmpty();
    }

    [Fact]
    public void Active_AttacksWithEveryEligibleCreature_AtTheOpponent()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var active = new SimplePromptAnswerer(AnswerPolicy.Active);
        var cmd = active.Answer(Prompt(nameof(DeclareAttackersCommand)) with { EligibleAttackerIds = [a, b] }, State())
            .Should().BeOfType<DeclareAttackersCommand>().Subject;
        cmd.Attackers.Should().Equal(new AttackerDeclarationDto(a, Opponent), new AttackerDeclarationDto(b, Opponent));
    }

    [Fact]
    public void Active_AttackPromptWithoutEligibleList_IsUnanswerable() =>
        FluentActions.Invoking(() => new SimplePromptAnswerer(AnswerPolicy.Active).Answer(Prompt(nameof(DeclareAttackersCommand)), State()))
            .Should().Throw<UnanswerablePromptException>();

    [Fact]
    public void Active_NeverBlocks() =>
        new SimplePromptAnswerer(AnswerPolicy.Active)
            .Answer(Prompt(nameof(DeclareBlockersCommand)) with { AttackerIds = [Guid.NewGuid()], EligibleBlockerIds = [Guid.NewGuid()] }, State())
            .Should().BeOfType<DeclareBlockersCommand>().Which.Blockers.Should().BeEmpty();

    [Fact]
    public void UnknownKind_IsUnanswerable() =>
        FluentActions.Invoking(() => Answer(Prompt("SomeFutureCommand")))
            .Should().Throw<UnanswerablePromptException>().Which.Message.Should().Contain("SomeFutureCommand");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Attackers_AtATable_AreDividedAmongTheOpponentsLeft_OnlyWhenAsked(bool spread)
    {
        static ZoneDto Z() => new([]);
        PlayerDto Seat(Guid id, string name, bool lost = false) =>
            new(id, name, 20, lost, ManaPoolDto.Empty, Z(), Z(), Z(), Z(), Z());
        Guid b = Guid.NewGuid(), c = Guid.NewGuid(), gone = Guid.NewGuid();
        var state = new GameStateDto(Guid.NewGuid(), 1, "DeclareAttackers", Me,
            [Seat(Me, "Me"), Seat(gone, "Out", lost: true), Seat(b, "B"), Seat(c, "C")], [], Me);
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), tied = Guid.NewGuid();
        var prompt = Prompt(nameof(DeclareAttackersCommand)) with
        {
            EligibleAttackerIds = [first, second, tied],
            // The third may attack only the next opponent, so it stays there.
            AttackOptions =
            [
                new AttackOptionDto(first, [b, c], false, false),
                new AttackOptionDto(second, [b, c], false, false),
                new AttackOptionDto(tied, [b], false, false),
            ],
        };
        var answerer = new SimplePromptAnswerer(AnswerPolicy.Active) { SpreadAttacks = spread };

        var attacks = answerer.Answer(prompt, state).Should().BeOfType<DeclareAttackersCommand>().Subject.Attackers;

        attacks.Select(x => x.AttackerInstanceId).Should().Equal(first, second, tied);
        attacks.Select(x => x.DefenderId).Should().Equal(spread ? [c, b, b] : [b, b, b]);
    }
}
