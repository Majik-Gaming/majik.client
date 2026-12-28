using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Tests;

/// <summary>One test per prompt model, each from a hand-made <see cref="PromptDto"/>.</summary>
public class PromptClassifierTests
{
    private static readonly Guid Me = Guid.NewGuid();

    private static PromptDto Prompt(params string[] kinds) => new(Guid.NewGuid(), Me, kinds);

    private static CardSnapshotDto Card(string name = "Card") => Fixtures.Card(name);

    [Fact]
    public void Priority_CarriesTheEngineLegalActions()
    {
        var land = Guid.NewGuid(); var spell = Guid.NewGuid(); var perm = Guid.NewGuid();
        var ability = new AbilityRefDto(perm, Guid.NewGuid(), "Activated");
        var raw = Prompt(nameof(PassPriorityCommand), nameof(PlayLandCommand), nameof(CastSpellCommand)) with
        {
            LegalActions = new LegalActionsDto([land], [spell], [ability, new AbilityRefDto(Guid.NewGuid(), Guid.Empty, "Mana")]),
        };

        var model = PromptClassifier.Classify(raw).Should().BeOfType<PriorityPrompt>().Subject;

        model.Raw.Should().BeSameAs(raw);
        model.PlayableLandIds.Should().Equal(land);
        model.CastableCardIds.Should().Equal(spell);
        model.Abilities.Should().HaveCount(2);
        model.AbilitiesOf(perm).Should().Equal(ability);
        model.HasActionList.Should().BeTrue();
        model.IsEmptyRequired.Should().BeFalse();
    }

    [Fact]
    public void Priority_CarriesTheTurnFaceUpOptions_AsASpecialActionNotAnAbility()
    {
        // CR 116.2b (engine #6129): LegalActionsDto.TurnFaceUpOptions, never ActivatableAbilities.
        var perm = Guid.NewGuid(); var other = Guid.NewGuid();
        var option = new TurnFaceUpOptionDto("a/1/f0", perm, "Turn face up", "{1}{G}");
        var raw = Prompt(nameof(PassPriorityCommand), nameof(TurnFaceUpCommand)) with
        {
            LegalActions = new LegalActionsDto([], [], [], TurnFaceUpOptions: [option]),
        };

        var model = PromptClassifier.Classify(raw).Should().BeOfType<PriorityPrompt>().Subject;

        model.TurnUpOptions.Should().Equal(option);
        model.TurnUpOf(perm).Should().Equal(option);
        model.TurnUpOf(other).Should().BeEmpty();
        model.Abilities.Should().BeEmpty();
        model.AbilitiesOf(perm).Should().BeEmpty("it is no ability of the permanent");
        model.HasNonManaAction.Should().BeTrue("a prompt whose only action is a turn-up is a window with something to do");
        model.Text.Should().NotBe("Pass priority");
    }

    [Fact]
    public void Priority_WithoutLegalActions_OffersOnlyPass()
    {
        var model = PromptClassifier.Classify(Prompt(nameof(PassPriorityCommand))).Should().BeOfType<PriorityPrompt>().Subject;
        model.HasActionList.Should().BeFalse();
        model.PlayableLandIds.Should().BeEmpty();
        model.Text.Should().Be("Pass priority");
    }

    [Fact]
    public void Mulligan() => PromptClassifier.Classify(Prompt(nameof(MulliganCommand))).Should().BeOfType<MulliganPrompt>();

    [Fact]
    public void BottomCards_CarriesTheCount() =>
        PromptClassifier.Classify(Prompt(nameof(ChooseCardsToBottomCommand)) with { BottomCount = 2 })
            .Should().BeOfType<BottomCardsPrompt>().Which.Count.Should().Be(2);

    [Fact]
    public void BottomCards_WithoutACount_IsUnknown() =>
        PromptClassifier.Classify(Prompt(nameof(ChooseCardsToBottomCommand))).Should().BeOfType<UnknownPrompt>();

    [Fact]
    public void Targets_CarriesCardsPlayersAndSpells()
    {
        var card = Card();
        var player = new PlayerCandidateDto(Guid.NewGuid(), "Bot", 20);
        var spell = new StackCandidateDto(Guid.NewGuid(), "Bolt", Guid.NewGuid());
        var model = PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand)) with
        {
            Candidates = [card], PlayerCandidates = [player], StackCandidates = [spell], Label = "any target",
        }).Should().BeOfType<TargetsPrompt>().Subject;

        model.CandidateIds.Should().Equal(card.InstanceId, player.Id, spell.Id);
        model.Text.Should().Contain("any target");
        model.IsEmptyRequired.Should().BeFalse();
    }

    [Fact]
    public void Targets_WithoutATargetsView_KeepTheOldWordsAndAtLeastOne()
    {
        var model = (TargetsPrompt)PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand)) with { Candidates = [Card()], Label = "any target" });

        model.MinTargets.Should().Be(1);
        model.MaxTargets.Should().BeNull();
        model.Step.Should().BeNull();
        model.Text.Should().Be("Choose targets: any target");
    }

    [Fact]
    public void Targets_ReadTheTargetsView_UpToOne()
    {
        // #116, engine #4356: Yawgmoth's "up to one target creature" (CR 115.1b) takes 0 or 1.
        var model = (TargetsPrompt)PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand)) with
        {
            Candidates = [Card()], Label = "up to one target creature", TargetsView = new TargetsViewDto(0, 1, 0, 1),
        });

        model.MinTargets.Should().Be(0);
        model.MaxTargets.Should().Be(1);
        model.Step.Should().BeNull("one requirement has no position to show");
        model.Text.Should().Be("Choose up to one target creature");
        model.IsEmptyRequired.Should().BeFalse();
    }

    [Fact]
    public void Targets_ALabelNamingItsSource_KeepsTheSourceFirst()
    {
        // As the engine labels an ability's requirement in a real game.
        PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand)) with
        {
            Candidates = [Card()], Label = "Yawgmoth, Thran Physician: up to one target creature", TargetsView = new TargetsViewDto(0, 1, 0, 1),
        }).Text.Should().Be("Yawgmoth, Thran Physician: choose up to one target creature");
    }

    [Fact]
    public void Targets_WithNoCandidatesAndMinimumZero_AreNotARequiredPickWithNothingOffered() =>
        PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand)) with { TargetsView = new TargetsViewDto(0, 1, 0, 1) })
            .IsEmptyRequired.Should().BeFalse();

    [Fact]
    public void Targets_OfTwoRequirements_SayWhichOneThisIs()
    {
        // Arc Trail: "2 damage to any target and 1 damage to any other target" (CR 601.2c).
        var model = (TargetsPrompt)PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand)) with
        {
            Candidates = [Card()], Label = "any other target", TargetsView = new TargetsViewDto(1, 1, 1, 2),
        });

        model.Step.Should().Be("Target 2 of 2");
        model.Text.Should().Be("Target 2 of 2 · Choose any other target");
    }

    [Theory]
    [InlineData(1, 1, null, "Choose a target")]
    [InlineData(0, 1, null, "Choose up to one target")]
    [InlineData(2, 2, null, "Choose 2 targets")]
    [InlineData(0, 3, null, "Choose up to 3 targets")]
    [InlineData(1, 3, null, "Choose 1 to 3 targets")]
    [InlineData(0, int.MaxValue, null, "Choose any number of targets")]
    [InlineData(0, 1, "a creature", "Choose up to one target: a creature")]
    public void Targets_CountWords_ComeFromTheView(int min, int max, string? label, string expected) =>
        PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand)) with
        {
            Candidates = [Card()], Label = label, TargetsView = new TargetsViewDto(min, max, 0, 1),
        }).Text.Should().Be(expected);

    [Fact]
    public void ChooseX_CarriesTheBounds()
    {
        var model = PromptClassifier.Classify(Prompt(nameof(ChooseXCommand)) with { MinX = 0, MaxX = 3 })
            .Should().BeOfType<ChooseXPrompt>().Subject;
        model.Min.Should().Be(0);
        model.Max.Should().Be(3);
    }

    [Fact]
    public void Mode_CarriesTheModes()
    {
        var modes = new[] { new ModeOptionDto(0, "Counter target spell"), new ModeOptionDto(1, "Destroy target creature") };
        var model = PromptClassifier.Classify(Prompt(nameof(ChooseModeCommand)) with { ModeOptions = modes, MinModes = 1, MaxModes = 1 })
            .Should().BeOfType<ModePrompt>().Subject;
        model.Modes.Should().Equal(modes);
        model.MinModes.Should().Be(1);
        model.MaxModes.Should().Be(1);
    }

    [Fact]
    public void PayMana_KnowsWhetherCancelIsOffered()
    {
        PromptClassifier.Classify(Prompt(nameof(ChooseManaCommand), nameof(CancelCastCommand)))
            .Should().BeOfType<PayManaPrompt>().Which.CanCancel.Should().BeTrue();
        PromptClassifier.Classify(Prompt(nameof(ChooseManaCommand)))
            .Should().BeOfType<PayManaPrompt>().Which.CanCancel.Should().BeFalse();
    }

    [Theory]
    [InlineData(nameof(ChooseTargetsCommand))]
    [InlineData(nameof(ChooseModeCommand))]
    [InlineData(nameof(ChooseXCommand))]
    [InlineData(nameof(ChoiceCommand))]
    [InlineData(nameof(ChooseManaCommand))]
    public void EveryCastingPrompt_KnowsWhetherCancelIsOffered(string kind)
    {
        // CR 601.2: the engine lists CancelCastCommand at each casting step while a cast is in
        // progress (targets, modes, X, a cost choice, payment).
        PromptDto With(params string[] kinds) => Prompt(kinds) with { ChoiceView = new ChoiceViewDto("PickOne", 1, 1), ChoiceOptions = [] };
        PromptClassifier.Classify(With(kind, nameof(CancelCastCommand))).CanCancelCast.Should().BeTrue();
        PromptClassifier.Classify(With(kind)).CanCancelCast.Should().BeFalse();
    }

    [Fact]
    public void Notice_IsCarriedOnAnyPrompt()
    {
        // CR 734.1: why the player's last cast was reversed, shown once on their next prompt.
        var raw = Prompt(nameof(PassPriorityCommand)) with { Notice = "Lightning Bolt has no legal target." };
        PromptClassifier.Classify(raw).Notice.Should().Be("Lightning Bolt has no legal target.");
        PromptClassifier.Classify(Prompt(nameof(PassPriorityCommand))).Notice.Should().BeNull();
    }

    [Fact]
    public void SacrificeCostChoice_IsACardChoiceOverTheArtifacts()
    {
        // Arcbound Ravager: "Sacrifice an artifact: ..." asks which artifact (CR 602.2b, 118.3).
        var bauble = Card("Mishra's Bauble");
        var frogmite = Card("Frogmite");
        var raw = Prompt(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            Label = "Sacrifice an artifact",
            Candidates = [bauble, frogmite],
            ChoiceOptions = [new ChoiceOptionDto(bauble.InstanceId, "Card", bauble.Name), new ChoiceOptionDto(frogmite.InstanceId, "Card", frogmite.Name)],
        };
        var model = PromptClassifier.Classify(raw).Should().BeOfType<ChoicePrompt>().Subject;
        model.Cards.Select(c => c.Name).Should().Equal("Mishra's Bauble", "Frogmite");
        model.Min.Should().Be(1);
        model.Max.Should().Be(1);
        model.Text.Should().Contain("Sacrifice an artifact");
    }

    [Fact]
    public void OrderTriggers_CarriesTheTriggers()
    {
        var t = new TriggerOptionDto(Guid.NewGuid(), Guid.NewGuid(), "Chancellor of the Tangle", "Add {G}.");
        PromptClassifier.Classify(Prompt(nameof(OrderTriggersCommand)) with { TriggerOptions = [t] })
            .Should().BeOfType<OrderTriggersPrompt>().Which.Triggers.Should().Equal(t);
    }

    [Fact]
    public void Attackers_CarriesTheEligibleIds()
    {
        var a = Guid.NewGuid();
        PromptClassifier.Classify(Prompt(nameof(DeclareAttackersCommand)) with { EligibleAttackerIds = [a] })
            .Should().BeOfType<AttackersPrompt>().Which.EligibleAttackerIds.Should().Equal(a);
    }

    [Fact]
    public void Blockers_CarriesAttackersAndEligibleBlockers()
    {
        var attacker = Guid.NewGuid(); var blocker = Guid.NewGuid();
        var model = PromptClassifier.Classify(Prompt(nameof(DeclareBlockersCommand)) with { AttackerIds = [attacker], EligibleBlockerIds = [blocker] })
            .Should().BeOfType<BlockersPrompt>().Subject;
        model.AttackerIds.Should().Equal(attacker);
        model.EligibleBlockerIds.Should().Equal(blocker);
    }

    [Fact]
    public void Scry() =>
        PromptClassifier.Classify(Prompt(nameof(ChooseScryCommand)) with { ScryView = [Card(), Card()] })
            .Should().BeOfType<ScryPrompt>().Which.Cards.Should().HaveCount(2);

    [Fact]
    public void Surveil() =>
        PromptClassifier.Classify(Prompt(nameof(ChooseSurveilCommand)) with { SurveilView = [Card()] })
            .Should().BeOfType<SurveilPrompt>().Which.Cards.Should().HaveCount(1);

    [Theory]
    [InlineData(1, "Surveil 1: put it into your graveyard or leave it on top", "Scry 1: put it on the bottom of your library or leave it on top")]
    [InlineData(2, "Surveil 2: put each into your graveyard or leave it on top", "Scry 2: put each on the bottom of your library or leave it on top")]
    public void SurveilAndScry_SayWhatTheChoicesDo(int count, string surveil, string scry)
    {
        var cards = Enumerable.Range(0, count).Select(_ => Card()).ToList();
        PromptClassifier.Classify(Prompt(nameof(ChooseSurveilCommand)) with { SurveilView = cards }).Text.Should().Be(surveil);
        PromptClassifier.Classify(Prompt(nameof(ChooseScryCommand)) with { ScryView = cards }).Text.Should().Be(scry);
    }

    [Fact]
    public void APickAmongCardsLookedAt_IsNotWordedAsASearch()
    {
        var look = PromptClassifier.Classify(Prompt(nameof(ChooseLibraryPickCommand)) with { LibraryView = [Card()] })
            .Should().BeOfType<LibraryPickPrompt>().Subject;
        look.IsSearch.Should().BeFalse();
        look.Text.Should().Be("Choose a card you look at");

        var search = (LibraryPickPrompt)PromptClassifier.Classify(Prompt(nameof(ChooseLibraryPickCommand)) with { SearchedLibraryOf = Guid.NewGuid() });
        search.IsSearch.Should().BeTrue();
        search.Text.Should().Be("Search your library");
    }

    [Fact]
    public void Scry_WithoutAView_IsUnknown() =>
        PromptClassifier.Classify(Prompt(nameof(ChooseScryCommand))).Should().BeOfType<UnknownPrompt>();

    [Fact]
    public void LibraryPick_CarriesCandidatesAndTheLibrary()
    {
        var a = Card(); var b = Card();
        var model = PromptClassifier.Classify(Prompt(nameof(ChooseLibraryPickCommand)) with { Candidates = [a], LibraryView = [a, b], Label = "basic land" })
            .Should().BeOfType<LibraryPickPrompt>().Subject;
        model.Candidates.Should().Equal(a);
        model.Library.Should().Equal(a, b);
    }

    [Fact]
    public void Reveal_CarriesTheEligibleSet_AndDecline()
    {
        var a = Card(); var b = Card();
        var model = PromptClassifier.Classify(Prompt(nameof(ChooseFromRevealedCommand)) with
        {
            RevealView = new RevealView([a, b], new HashSet<Guid> { b.InstanceId }, Optional: false, "Creature card"),
        }).Should().BeOfType<RevealPrompt>().Subject;
        model.Revealed.Should().Equal(a, b);
        model.EligibleIds.Should().BeEquivalentTo([b.InstanceId]);
        model.CanDecline.Should().BeFalse();
    }

    [Fact]
    public void CardName_KeepsTheQuestionRankedSuggestionsAndConstraint()
    {
        var raw = Prompt(nameof(ChooseCardNameCommand)) with
        {
            CardNameView = new CardNameViewDto("Meddling Mage: choose a nonland card name",
                ["Karn Liberated", "Lightning Bolt"], true, "Meddling Mage"),
        };
        var model = PromptClassifier.Classify(raw).Should().BeOfType<CardNamePrompt>().Subject;
        model.Text.Should().Be(raw.CardNameView.Label);
        model.Suggested.Should().Equal("Karn Liberated", "Lightning Bolt");
        model.NonlandOnly.Should().BeTrue();
        model.SourceCardName.Should().Be("Meddling Mage");
        model.PlayerId.Should().Be(raw.PlayerId);
        PromptClassifier.Classify(raw with { CardNameView = null }).Should().BeOfType<UnknownPrompt>();
    }

    [Fact]
    public void YesNo()
    {
        var model = PromptClassifier.Classify(Prompt(nameof(ChooseYesNoCommand)) with
        {
            YesNoView = new YesNoViewDto("Pay 2 life?", "Pay 2 life", "Enter tapped", "Overgrown Tomb"),
        }).Should().BeOfType<YesNoPrompt>().Subject;
        model.YesLabel.Should().Be("Pay 2 life");
        model.Text.Should().Be("Overgrown Tomb: Pay 2 life?");
    }

    [Fact]
    public void Choice_CarriesKindBoundsAndOptions()
    {
        var options = new[] { new ChoiceOptionDto(Guid.NewGuid(), "Value", "White"), new ChoiceOptionDto(Guid.NewGuid(), "Value", "Blue") };
        var model = PromptClassifier.Classify(Prompt(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1), ChoiceOptions = options, Label = "Choose a colour",
        }).Should().BeOfType<ChoicePrompt>().Subject;
        model.Kind.Should().Be("PickOne");
        model.Options.Should().Equal(options);
        model.IsEmptyRequired.Should().BeFalse();
        model.Text.Should().Be("Choose a colour");
    }

    [Fact]
    public void DamageDivision()
    {
        var targets = new[] { new DamageDivisionTargetDto(Guid.NewGuid(), "Goblin"), new DamageDivisionTargetDto(Guid.NewGuid(), "Bot") };
        var model = PromptClassifier.Classify(Prompt(nameof(ChooseDamageDivisionCommand)) with
        {
            DamageDivisionView = new DamageDivisionViewDto("Arc Lightning", 3, targets),
        }).Should().BeOfType<DamageDivisionPrompt>().Subject;
        model.TotalDamage.Should().Be(3);
        model.Targets.Should().Equal(targets.Select(t => new DamageDivisionTarget(t.TargetId, t.Name, 1)));
        model.Text.Should().Be("Arc Lightning: divide 3 damage");
    }

    [Fact]
    public void DamageDivision_KeepsTheChoosingSeatAndEngineLabel()
    {
        var raw = Prompt(nameof(ChooseDamageDivisionCommand)) with
        {
            Label = "Revise the division. Assign lethal damage before trampling over.",
            DamageDivisionView = new DamageDivisionViewDto("Attacker", 1,
                [new DamageDivisionTargetDto(Guid.NewGuid(), "Blocker", LethalDamage: 0, SuggestedAmount: 0),
                 new DamageDivisionTargetDto(Guid.NewGuid(), "Defender", SuggestedAmount: 1)],
                Combat: true, Trample: true, MinimumPerTarget: 0),
        };
        var model = PromptClassifier.Classify(raw).Should().BeOfType<DamageDivisionPrompt>().Subject;
        model.PlayerId.Should().Be(raw.PlayerId);
        model.Text.Should().Be(raw.Label);
        model.Targets.Select(t => (t.MinimumAmount, t.SuggestedAmount)).Should().Equal((0, (int?)0), (0, (int?)1));
    }

    [Fact]
    public void Unrecognised_IsUnknownPrompt()
    {
        var raw = Prompt("SomeFutureCommand");
        var model = PromptClassifier.Classify(raw).Should().BeOfType<UnknownPrompt>().Subject;
        model.Raw.Should().BeSameAs(raw);
        model.Text.Should().Contain("SomeFutureCommand");
        model.Reason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void RequiredPickWithNoCandidates_IsFlaggedEmpty()
    {
        var model = PromptClassifier.Classify(Prompt(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1), ChoiceOptions = [],
        });
        model.Should().BeOfType<ChoicePrompt>();
        model.IsEmptyRequired.Should().BeTrue();

        PromptClassifier.Classify(Prompt(nameof(ChooseTargetsCommand))).IsEmptyRequired.Should().BeTrue();
        PromptClassifier.Classify(Prompt(nameof(ChooseModeCommand)) with { ModeOptions = [] }).IsEmptyRequired.Should().BeTrue();
        // An optional pick with nothing offered is not a defect.
        PromptClassifier.Classify(Prompt(nameof(ChoiceCommand)) with { ChoiceView = new ChoiceViewDto("PickN", 0, 2), ChoiceOptions = [] })
            .IsEmptyRequired.Should().BeFalse();
    }
}
