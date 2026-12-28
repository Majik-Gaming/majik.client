using System.Text.Json;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using static Majik.Client.Presentation.Tests.Fixtures;

namespace Majik.Client.Presentation.Tests;

public class MatchViewBuilderTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();

    private static PromptModel Classify(PromptDto p) => PromptClassifier.Classify(p);

    private static PromptDto Prompt(params string[] kinds) => new(Guid.NewGuid(), Me, kinds);

    [Fact]
    public void PhasedOutSnapshot_DoesNotPlaceThePermanentOnTheLiveBoard()
    {
        var card = Creature("Hill Giant", 3, 3);
        var seat = Player(Bot, "Bot") with
        {
            PhasedOut = [new(card.InstanceId, "Hill Giant", false, Me, false) { IsToken = true }],
        };
        var view = MatchViewBuilder.Build(State(Me, Player(Me, "Me"), seat), Me, null);

        view.OtherName(Bot).Should().Be("Bot");
        view.FindCard(card.InstanceId).Should().BeNull();
        view.HolderOf(card.InstanceId).Should().BeNull();
        view.You.PhasedOut.Should().BeEmpty();
        view.Player(Bot)!.PhasedOut.Should().ContainSingle().Which.Should()
            .Be(new PhasedPermanentView(card.InstanceId, "Hill Giant", false, Me, false, null, true));
        view.PhasedOut(card.InstanceId).Should().Be(view.Player(Bot)!.PhasedOut.Single());
    }

    [Fact]
    public void SameNamedTokenAndLegacyCard_KeepDistinctIdentityAndMaskedHand()
    {
        // This is the JSON shape sent before the optional IsToken field was added.
        var original = JsonSerializer.Deserialize<CardSnapshotDto>(
            """{"instanceId":"02338376-a791-462c-80c8-01782044d0dc","name":"Ornithopter","manaCost":"{0}","types":["Artifact","Creature"],"power":0,"toughness":2,"abilities":[]}""",
            JsonSerializerOptions.Web)!;
        var copy = original with { InstanceId = Guid.NewGuid(), IsToken = true };
        var concealed = Hidden() with { IsToken = true };
        var view = MatchViewBuilder.Build(State(Me, Player(Me, "Me", battlefield: Zone(original, copy)),
            Player(Bot, "Bot", hand: Zone(concealed))), Me, prompt: null);

        view.You.Creatures.Select(c => (c.InstanceId, c.Name, c.IsToken)).Should()
            .Equal((original.InstanceId, "Ornithopter", false), (copy.InstanceId, "Ornithopter", true));
        var hidden = view.Others.Single().Hand.Should().ContainSingle().Which;
        hidden.IsHidden.Should().BeTrue();
        hidden.IsToken.Should().BeFalse();
    }

    [Fact]
    public void Snapshot_BecomesPlayersZonesAndTurn_ForTheViewer_WhicheverSeatTheyAre()
    {
        var bear = Creature("Grizzly Bears", 2, 2, tapped: true) with { Counters = new Dictionary<string, int> { ["+1/+1"] = 1 } };
        var forest = Land();
        var dryad = new CardSnapshotDto(Guid.NewGuid(), "Dryad Arbor", "", ["Land", "Creature"], 1, 1, false, true, []);
        var hand = new[] { Card("Lightning Bolt"), Land("Mountain") };
        var me = Player(Me, "Me", 17, hand: Zone(hand), battlefield: Zone(forest, bear, dryad),
            graveyard: Zone(Card("Shock")), library: Zone(Hidden(), Hidden(), Hidden()),
            mana: new ManaPoolDto(0, 0, 0, 0, 1, 0, 0));
        var bot = Player(Bot, "Bot", 12, hand: Zone(Hidden(), Hidden()), exile: Zone(Card("Exiled")));
        // The viewer is listed second in the snapshot: nothing may assume seat order.
        var state = State(Me, me, bot, turn: 5, phase: "DeclareAttackers", active: Bot);

        var view = MatchViewBuilder.Build(state, Me, prompt: null);

        view.ViewerId.Should().Be(Me);
        view.TurnNumber.Should().Be(5);
        view.Phase.Should().Be("DeclareAttackers");
        view.ActivePlayerId.Should().Be(Bot);
        view.IsYourTurn.Should().BeFalse();
        view.Seq.Should().Be(42);

        view.You.Name.Should().Be("Me");
        view.You.Life.Should().Be(17);
        view.You.Mana.Red.Should().Be(1);
        view.You.HandCount.Should().Be(2);
        view.You.LibraryCount.Should().Be(3);
        view.You.GraveyardCount.Should().Be(1);
        view.You.Lands.Select(c => c.Name).Should().Equal("Forest");
        // A land creature sits with the creatures.
        view.You.NonLands.Select(c => c.Name).Should().Equal(new[] { "Grizzly Bears", "Dryad Arbor" });

        var bearView = view.You.NonLands[0];
        bearView.Tapped.Should().BeTrue();
        bearView.Power.Should().Be(2);
        bearView.Counters.Should().ContainKey("+1/+1");
        view.You.NonLands[1].SummoningSick.Should().BeTrue();

        view.Opponent.Name.Should().Be("Bot");
        view.Opponent.IsActive.Should().BeTrue();
        view.Opponent.Hand.Should().HaveCount(2).And.OnlyContain(c => c.IsHidden);
        view.Opponent.ExileCount.Should().Be(1);
        view.PriorityPlayerId.Should().BeNull();
    }

    [Fact]
    public void OnlyAPermanent_SaysItIsOnTheBattlefield()
    {
        var me = Player(Me, "Me", hand: Zone(Card("Shock")), battlefield: Zone(Creature("Grizzly Bears", 2, 2), Land()),
            graveyard: Zone(Card("Shock")));

        var view = MatchViewBuilder.Build(State(Me, me, Player(Bot, "Bot")), Me, null);

        view.You.Battlefield.Should().HaveCount(2).And.OnlyContain(c => c.OnBattlefield);
        view.You.Hand.Concat(view.You.Graveyard).Should().OnlyContain(c => !c.OnBattlefield);
    }

    [Fact]
    public void Stack_IsTopFirst()
    {
        // The wire stack is bottom-to-top: Bolt was cast first, Counterspell on top of it.
        var bolt = new StackObjectDto(Guid.NewGuid(), "Spell", Bot, "Lightning Bolt");
        var counter = new StackObjectDto(Guid.NewGuid(), "Spell", Me, "Counterspell");
        var state = State(Me, Player(Me, "Me"), Player(Bot, "Bot"), stack: [bolt, counter]);

        MatchViewBuilder.Build(state, Me, null).Stack.Select(s => s.Description).Should().Equal("Counterspell", "Lightning Bolt");
    }

    [Fact]
    public void StackItems_CarryTheirTargetsInAnnouncementOrder()
    {
        var bear = Creature("Grizzly Bears", 2, 2);
        var bolt = new StackObjectDto(Guid.NewGuid(), "Spell", Bot, "Lightning Bolt") { Targets = [new TargetRefDto(bear.InstanceId, "Card")] };
        var redirect = new StackObjectDto(Guid.NewGuid(), "Spell", Me, "Redirect")
        {
            Targets = [new TargetRefDto(bolt.Id, "Spell"), new TargetRefDto(Bot, "Player"), new TargetRefDto(Guid.Empty, "Card")],
        };
        var state = State(Me, Player(Me, "Me", battlefield: Zone(bear)), Player(Bot, "Bot"), stack: [bolt, redirect]);

        var stack = MatchViewBuilder.Build(state, Me, null).Stack;

        stack[0].Targets.Should().Equal(new StackTargetView(bolt.Id, "Spell"), new StackTargetView(Bot, "Player"), new StackTargetView(Guid.Empty, "Card"));
        stack[0].Targets[0].IsSpell.Should().BeTrue();
        stack[0].Targets[1].IsPlayer.Should().BeTrue();
        stack[0].Targets[2].IsHidden.Should().BeTrue();
        stack[1].Targets.Should().Equal(new StackTargetView(bear.InstanceId, "Card"));
    }

    [Fact]
    public void StackItem_WithoutTargets_HasAnEmptyList()
    {
        var state = State(Me, Player(Me, "Me"), Player(Bot, "Bot"), stack: [new StackObjectDto(Guid.NewGuid(), "Spell", Me, "Ponder")]);

        MatchViewBuilder.Build(state, Me, null).Stack.Single().Targets.Should().BeEmpty();
    }

    [Fact]
    public void PriorityHolder_ComesFromTheSnapshot_ForTheOpponentToo()
    {
        var state = State(Me, Player(Me, "Me"), Player(Bot, "Bot")) with { PriorityPlayerId = Bot };

        MatchViewBuilder.Build(state, Me, null).PriorityPlayerId.Should().Be(Bot);
        MatchViewBuilder.Build(state with { PriorityPlayerId = null }, Me, null).PriorityPlayerId.Should().BeNull();
    }

    [Fact]
    public void SpellBeingCast_IsOneTopStackItem_ThroughTargetingAndAfterTheCast()
    {
        var bear = Creature("Grizzly Bears", 2, 2);
        var below = new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", Bot, "Goblin Guide trigger");
        var casting = new StackObjectDto(Guid.NewGuid(), "Spell", Me, "Lightning Bolt") { Targets = [], IsBeingCast = true };
        var state = State(Me, Player(Me, "Me"), Player(Bot, "Bot", battlefield: Zone(bear)), stack: [below, casting]);
        var targets = Classify(Prompt(nameof(ChooseTargetsCommand)) with { Candidates = [bear] });

        var during = MatchViewBuilder.Build(state, Me, targets).Stack;
        during.Should().HaveCount(2);
        during[0].Should().Match<StackItemView>(s => s.Id == casting.Id && s.IsBeingCast && s.Targets.Count == 0);
        during[1].IsBeingCast.Should().BeFalse();

        // Target confirmed, then the cast completes: the same entry (same id), no longer casting.
        var chosen = casting with { Targets = [new TargetRefDto(bear.InstanceId, "Card")] };
        MatchViewBuilder.Build(state with { Stack = [below, chosen] }, Me, targets).Stack[0].Targets
            .Should().Equal(new StackTargetView(bear.InstanceId, "Card"));
        var cast = MatchViewBuilder.Build(state with { Stack = [below, chosen with { IsBeingCast = false }] }, Me, null).Stack;
        cast.Should().HaveCount(2);
        cast.Count(s => s.Id == casting.Id).Should().Be(1);
        cast[0].IsBeingCast.Should().BeFalse();
    }

    [Fact]
    public void Waiting_NullHolder_NoPrompt_SaysWhatTheEngineIsDoing_OrWorking()
    {
        var view = MatchViewBuilder.Build(State(Me, Player(Me, "Me"), Player(Bot, "Bot")) with { PriorityPlayerId = null }, Me, null);

        EngineActivity.Waiting(view, null, "Resolving Lightning Bolt").Should().Be(("Resolving Lightning Bolt", ""));
        EngineActivity.Waiting(view, null, null).Should().Be(("Working…", ""));
        view.PriorityPlayerId.Should().BeNull();
    }

    [Fact]
    public void Waiting_NullHolder_WithANonPriorityPromptForMe_ShowsThePrompt_NotAWaitingLine()
    {
        var bear = Creature("Grizzly Bears", 2, 2);
        var state = State(Me, Player(Me, "Me"), Player(Bot, "Bot", battlefield: Zone(bear))) with { PriorityPlayerId = null };
        var prompt = Classify(Prompt(nameof(ChooseTargetsCommand)) with { Candidates = [bear] });

        var view = MatchViewBuilder.Build(state, Me, prompt);

        EngineActivity.Waiting(view, prompt, "Resolving Lightning Bolt").Should().BeNull();
        view.PriorityPlayerId.Should().BeNull("nobody holds priority while targets are chosen");
        view.Opponent.Battlefield.Single().Highlight.Should().Be(CardHighlight.Selectable, "the prompt is never disabled by the holder");
    }

    [Fact]
    public void Waiting_OpponentHolds_SaysTheyAreDeciding_EvenWithAPromptForThemPending()
    {
        var bolt = new StackObjectDto(Guid.NewGuid(), "Spell", Me, "Lightning Bolt");
        var state = State(Me, Player(Me, "Me"), Player(Bot, "Bot"), stack: [bolt]) with { PriorityPlayerId = Bot };
        var view = MatchViewBuilder.Build(state, Me, null);

        view.PriorityPlayerId.Should().Be(Bot);
        EngineActivity.Waiting(view, null, "Casting Lightning Bolt").Should().Be(("Bot is deciding…", "It may respond to Lightning Bolt."));
    }

    [Fact]
    public void Waiting_OpponentMidCast_SaysWhatTheyAreCasting()
    {
        var casting = new StackObjectDto(Guid.NewGuid(), "Spell", Bot, "Lightning Bolt") { IsBeingCast = true };
        var view = MatchViewBuilder.Build(State(Me, Player(Me, "Me"), Player(Bot, "Bot"), stack: [casting]), Me, null);

        EngineActivity.Waiting(view, null, null)!.Value.Title.Should().Be("Bot is casting Lightning Bolt");
    }

    [Fact]
    public void Card_CarriesTheSnapshotsColours()
    {
        var card = Creature("Delver of Secrets", 1, 1) with { Colors = ["Blue"] };
        var state = State(Me, Player(Me, "Me", battlefield: Zone(card)), Player(Bot, "Bot"));

        MatchViewBuilder.Build(state, Me, null).You.Battlefield.Single().Colors.Should().Equal("Blue");
    }

    [Fact]
    public void FaceDown_ForTheOpponent_IsOnlyWhatTheDtoGives_ForTheController_CarriesTheRealCard()
    {
        var real = Creature("Gurmag Angler", 5, 5);
        var masked = Creature("Face-down permanent", 2, 2) with { IsFaceDown = true };
        var mine = Creature("Face-down permanent", 2, 2) with { IsFaceDown = true, FaceDownCard = real };
        var state = State(Me, Player(Me, "Me", battlefield: Zone(mine)), Player(Bot, "Bot", battlefield: Zone(masked)));

        var view = MatchViewBuilder.Build(state, Me, null);

        var theirs = view.Opponent.Battlefield.Single();
        theirs.Should().Match<CardView>(c => c.IsFaceDown && c.FaceDownCard == null && c.Name == "Face-down permanent" && c.Power == 2);
        var ours = view.You.Battlefield.Single();
        ours.IsFaceDown.Should().BeTrue();
        ours.FaceDownCard!.Name.Should().Be("Gurmag Angler");
    }

    [Fact]
    public void StackAbility_CarriesItsTextAndAbilityId()
    {
        var ability = Guid.NewGuid();
        var trigger = new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", Bot, "Thundering Falls trigger", RulesText: "When this land enters, surveil 1.", AbilityId: ability);
        var item = MatchViewBuilder.Build(State(Me, Player(Me, "Me"), Player(Bot, "Bot"), stack: [trigger]), Me, null).Stack.Single();
        item.RulesText.Should().Be("When this land enters, surveil 1.");
        item.AbilityId.Should().Be(ability);
    }

    [Fact]
    public void PayMana_WithItsPaymentView_SaysWhatItPaysFor()
    {
        var bolt = Guid.NewGuid();
        var entry = Guid.NewGuid();
        var prompt = Classify(Prompt(nameof(ChooseManaCommand), nameof(CancelCastCommand)) with
        {
            ManaPayment = new ManaPaymentViewDto(entry, bolt, "Lightning Bolt", "{1}{R}", "{R}", AutoPayAvailable: false),
        }).Should().BeOfType<PayManaPrompt>().Subject;

        prompt.Heading.Should().Be("Pay {1}{R} for Lightning Bolt");
        prompt.Remaining.Should().Be("Remaining: {R}");
        prompt.CanAutoPay.Should().BeFalse();
        prompt.PaysFor!.Value.StackEntryId.Should().Be(entry);
        prompt.PaysFor.Value.SourceCardId.Should().Be(bolt);
        prompt.CanCancel.Should().BeTrue();
    }

    // CR 601.2h: with a choice of floating mana the prompt is answered in its own window, so no
    // permanent on the board is lit to be picked.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PayMana_LightsSources_OnlyWithoutAChoiceOfFloatingMana(bool choice)
    {
        var prompt = Classify(Prompt(nameof(ChooseManaCommand)) with
        {
            ManaPayment = new ManaPaymentViewDto(null, Guid.NewGuid(), "Grizzly Bears", "{1}{G}", "{0}", true)
            {
                FloatingChoice = choice ? new FloatingManaChoiceDto(["u0"], [["{G}", "{1}"]]) : null,
            },
        }).Should().BeOfType<PayManaPrompt>().Subject;

        var forest = Land("Forest") with { ProducedManaColors = "G" };
        var state = State(Me, Player(Me, "Me", battlefield: Zone(forest)), Player(Bot, "Bot"));

        (prompt.FloatingChoice != null).Should().Be(choice);
        MatchViewBuilder.Build(state, Me, prompt).You.Battlefield.Single().Highlight
            .Should().Be(choice ? CardHighlight.None : CardHighlight.Selectable);
    }

    [Fact]
    public void PayMana_NothingPaidYet_OrNoView()
    {
        var full = (PayManaPrompt)Classify(Prompt(nameof(ChooseManaCommand)) with
        {
            ManaPayment = new ManaPaymentViewDto(null, Guid.NewGuid(), "Lava Dart", "{R}", "{R}", true),
        });
        full.Remaining.Should().BeNull("nothing is paid yet: the heading says the whole cost");
        full.CanAutoPay.Should().BeTrue();

        var bare = (PayManaPrompt)Classify(Prompt(nameof(ChooseManaCommand)));
        bare.Heading.Should().BeNull("the controller keeps today's wording");
        bare.Remaining.Should().BeNull();
        bare.CanAutoPay.Should().BeTrue();
        bare.PaysFor.Should().BeNull();
    }

    [Fact]
    public void Modes_ThatCannotBeChosen_CarryTheirReason()
    {
        var options = new[] { "Counter target spell.", "Destroy target creature." }.Select(m => new ChoiceOptionDto(Guid.NewGuid(), "Mode", m)).ToList();
        var dto = Prompt(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickN", 1, 2),
            ChoiceOptions = options,
            ModeOptions = [new ModeOptionDto(0, "Counter target spell.", false, "No legal target: target spell."), new ModeOptionDto(1, "Destroy target creature.")],
            MinModes = 1,
            MaxModes = 2,
        };

        var prompt = Classify(dto).Should().BeOfType<ChoicePrompt>().Subject;

        prompt.Unavailable(options[0].Id).Should().Be("No legal target: target spell.");
        prompt.Unavailable(options[1].Id).Should().BeNull();
        var single = Classify(Prompt(nameof(ChooseModeCommand)) with
        {
            ModeOptions = [new ModeOptionDto(0, "Counter target spell.", false, "No legal target: target spell."), new ModeOptionDto(1, "Draw.")],
        }).Should().BeOfType<ModePrompt>().Subject;
        single.Modes.Select(m => m.IsChoosable).Should().Equal(false, true);
    }

    [Fact]
    public void ChooseTwoModes_IsAChoiceOfModes_WithThePrintedPickWords()
    {
        var modes = new[] { "Target player reveals their hand.", "Target creature gets -2/-0.", "Sacrifice a creature.", "Draw a card." };
        var options = modes.Select((m, i) => new ChoiceOptionDto(Guid.NewGuid(), "Mode", m)).ToList();
        var dto = Prompt(nameof(ChoiceCommand)) with
        {
            Label = "Choose modes",
            ChoiceView = new ChoiceViewDto("PickN", 2, 2),
            ChoiceOptions = options,
            ModeOptions = modes.Select((m, i) => new ModeOptionDto(i, m)).ToList(),
            MinModes = 2,
            MaxModes = 2,
        };

        var prompt = Classify(dto).Should().BeOfType<ChoicePrompt>().Subject;

        prompt.IsModes.Should().BeTrue();
        prompt.Text.Should().Be("Choose two");
        (prompt.Min, prompt.Max).Should().Be((2, 2));
        var command = Intents.Choose(prompt, [options[0].Id, options[3].Id]).Should().BeOfType<ChoiceCommand>().Subject;
        command.Kind.Should().Be("PickN");
        command.SelectedInstanceIds.Should().Equal(options[0].Id, options[3].Id);
    }

    [Theory]
    [InlineData(1, 2, 2, "Choose one or both")]
    [InlineData(1, 3, 3, "Choose one or more")]
    [InlineData(2, 2, 4, "Choose two")]
    [InlineData(1, 1, 3, "Choose one")]
    [InlineData(1, 2, 4, "Choose one to two")]
    public void ModeWords(int min, int max, int count, string words) => ChoicePrompt.ModeWords(min, max, count).Should().Be(words);

    [Fact]
    public void PriorityPrompt_HighlightsExactlyTheListedActions()
    {
        var land = Land("Mountain"); var bolt = Card("Lightning Bolt"); var dead = Card("Uncastable");
        var fetch = Land("Bloodstained Mire");
        var ability = new AbilityRefDto(fetch.InstanceId, Guid.NewGuid(), "Activated");
        var state = State(Me, Player(Me, "Me", hand: Zone(land, bolt, dead), battlefield: Zone(fetch)), Player(Bot, "Bot"));
        var prompt = Classify(Prompt(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([land.InstanceId], [bolt.InstanceId], [ability]),
        });

        var view = MatchViewBuilder.Build(state, Me, prompt);

        view.PriorityPlayerId.Should().Be(Me);
        view.You.Hand.Single(c => c.Name == "Mountain").Highlight.Should().Be(CardHighlight.Playable);
        view.You.Hand.Single(c => c.Name == "Lightning Bolt").Highlight.Should().Be(CardHighlight.Playable);
        view.You.Hand.Single(c => c.Name == "Uncastable").IsHighlighted.Should().BeFalse();
        var fetchView = view.You.Lands.Single();
        fetchView.Highlight.Should().Be(CardHighlight.Playable);
        fetchView.Activatable.Should().Equal(ability);
    }

    [Fact]
    public void Card_CarriesTheColoursItsManaAbilitiesMake()
    {
        var foundry = Land("Sacred Foundry") with { ProducedManaColors = "WR" };
        var state = State(Me, Player(Me, "Me", battlefield: Zone(foundry)), Player(Bot, "Bot"));

        MatchViewBuilder.Build(state, Me, null).You.Lands.Single().ProducedManaColors.Should().Be("WR");
    }

    [Fact]
    public void TargetsPrompt_HighlightsCardsPlayersAndSpells()
    {
        var bear = Creature("Grizzly Bears", 2, 2); var other = Creature("Elf", 1, 1);
        var spell = new StackObjectDto(Guid.NewGuid(), "Spell", Bot, "Giant Growth");
        var state = State(Me, Player(Me, "Me"), Player(Bot, "Bot", battlefield: Zone(bear, other)), stack: [spell]);
        var prompt = Classify(Prompt(nameof(ChooseTargetsCommand)) with
        {
            Candidates = [bear],
            PlayerCandidates = [new PlayerCandidateDto(Bot, "Bot", 20)],
            StackCandidates = [new StackCandidateDto(spell.Id, "Giant Growth", Bot)],
        });

        var view = MatchViewBuilder.Build(state, Me, prompt);

        view.Opponent.NonLands.Single(c => c.Name == "Grizzly Bears").Highlight.Should().Be(CardHighlight.Selectable);
        view.Opponent.NonLands.Single(c => c.Name == "Elf").IsHighlighted.Should().BeFalse();
        view.Opponent.IsSelectable.Should().BeTrue();
        view.You.IsSelectable.Should().BeFalse();
        view.Stack.Single().IsSelectable.Should().BeTrue();
    }

    [Fact]
    public void CombatPrompts_HighlightEligibleAttackers_AndBlockersAgainstAttackers()
    {
        var mine = Creature("Bear", 2, 2); var sick = Creature("Fresh", 1, 1, sick: true);
        var theirs = Creature("Goblin", 1, 1);
        var state = State(Me, Player(Me, "Me", battlefield: Zone(mine, sick)), Player(Bot, "Bot", battlefield: Zone(theirs)));

        var attack = MatchViewBuilder.Build(state, Me,
            Classify(Prompt(nameof(DeclareAttackersCommand)) with { EligibleAttackerIds = [mine.InstanceId] }));
        attack.You.NonLands.Single(c => c.Name == "Bear").Highlight.Should().Be(CardHighlight.Playable, "a creature that can attack is actionable: gold");
        attack.You.NonLands.Single(c => c.Name == "Fresh").IsHighlighted.Should().BeFalse();

        var block = MatchViewBuilder.Build(state, Me,
            Classify(Prompt(nameof(DeclareBlockersCommand)) with { AttackerIds = [theirs.InstanceId], EligibleBlockerIds = [mine.InstanceId] }));
        block.Opponent.NonLands.Single().Highlight.Should().Be(CardHighlight.Attacking);
        block.You.NonLands.Single(c => c.Name == "Bear").Highlight.Should().Be(CardHighlight.Playable, "a creature that can block is actionable: gold");
    }

    [Fact]
    public void ChoiceAndBottomPrompts_HighlightTheirOptions()
    {
        var a = Creature("A", 1, 1); var b = Creature("B", 1, 1);
        var hand = Card("In hand");
        var state = State(Me, Player(Me, "Me", hand: Zone(hand), battlefield: Zone(a, b)), Player(Bot, "Bot", hand: Zone(Hidden())));

        var choice = MatchViewBuilder.Build(state, Me, Classify(Prompt(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = [new ChoiceOptionDto(a.InstanceId, "Card", "A"), new ChoiceOptionDto(Guid.NewGuid(), "Value", "Red")],
        }));
        choice.You.NonLands.Single(c => c.Name == "A").Highlight.Should().Be(CardHighlight.Selectable);
        choice.You.NonLands.Single(c => c.Name == "B").IsHighlighted.Should().BeFalse();

        var bottom = MatchViewBuilder.Build(state, Me, Classify(Prompt(nameof(ChooseCardsToBottomCommand)) with { BottomCount = 1 }));
        bottom.You.Hand.Single().Highlight.Should().Be(CardHighlight.Selectable);
        bottom.Opponent.Hand.Single().IsHighlighted.Should().BeFalse();
    }

    [Fact]
    public void APromptForAnotherSeat_HighlightsNothing()
    {
        var land = Land();
        var state = State(Me, Player(Me, "Me", hand: Zone(land)), Player(Bot, "Bot"));
        var theirs = Classify(new PromptDto(Guid.NewGuid(), Bot, [nameof(PassPriorityCommand)])
        {
            LegalActions = new LegalActionsDto([land.InstanceId], [], []),
        });

        var view = MatchViewBuilder.Build(state, Me, theirs);

        view.You.Hand.Single().IsHighlighted.Should().BeFalse();
        view.PriorityPlayerId.Should().BeNull();
    }

    [Fact]
    public void AnOpponentHandCardTheEngineSendsInFull_IsRevealed_InItsPosition()
    {
        // CR 701.20 / 402.3: the engine masks what the viewer may not see; a card it sends in
        // full is one the viewer may see now. Nothing is remembered from events.
        var me = Player(Me, "You", hand: Zone(Card("Bolt")));
        var bot = Player(Bot, "Bot", hand: Zone(Hidden(), Card("Thoughtseize"), Hidden()));
        var view = MatchViewBuilder.Build(State(Me, me, bot), Me, null);
        view.Opponent.Hand.Select(c => c.IsRevealed).Should().Equal(false, true, false);
        view.Opponent.Hand[1].Name.Should().Be("Thoughtseize");
        view.Opponent.Hand[0].IsHidden.Should().BeTrue();
        view.You.Hand[0].IsRevealed.Should().BeFalse("own cards are marked only when the engine says the opponent sees them");
    }

    [Fact]
    public void YourCardTheOpponentCanSee_IsMarkedRevealed()
    {
        var me = Player(Me, "You", hand: Zone(Card("Bolt"), Card("Thoughtseize") with { IsRevealed = true }));
        var view = MatchViewBuilder.Build(State(Me, me, Player(Bot, "Bot")), Me, null);
        view.You.Hand.Select(c => c.IsRevealed).Should().Equal(false, true);
    }

    [Fact]
    public void ARevealEnds_WhenTheEngineMasksTheCardAgain()
    {
        var me = Player(Me, "You");
        var revealed = MatchViewBuilder.Build(State(Me, me, Player(Bot, "Bot", hand: Zone(Card("Thoughtseize")))), Me, null);
        var ended = MatchViewBuilder.Build(State(Me, me, Player(Bot, "Bot", hand: Zone(Hidden()))), Me, null);
        revealed.Opponent.Hand[0].IsRevealed.Should().BeTrue();
        ended.Opponent.Hand[0].IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void Placement_ComesOnlyFromCurrentTypes()
    {
        // #34: creature -> creatures; land (not a creature) -> lands; anything else -> the half row.
        var me = Player(Me, "You", battlefield: Zone(
            Card("Clue", "Artifact"), Creature("Grizzly Bears", 2, 2), Land("Forest"),
            Card("Treasure", "Artifact"), Card("Ensnaring Bridge", "Artifact"), Card("Leyline of the Void", "Enchantment"),
            Card("Karn, the Great Creator", "Legendary", "Planeswalker"), Card("Invasion of Tarkir", "Battle"),
            Card("Ornithopter", "Artifact", "Creature"), Card("Mutavault", "Land", "Creature"),
            Card("Kaito, Bane of Nightmares", "Legendary", "Planeswalker", "Creature")));
        var view = MatchViewBuilder.Build(State(Me, me, Player(Bot, "Bot")), Me, null);
        view.You.Creatures.Select(c => c.Name).Should().Equal("Grizzly Bears", "Ornithopter", "Mutavault", "Kaito, Bane of Nightmares");
        view.You.Lands.Select(c => c.Name).Should().Equal("Forest");
        view.You.Others.Select(c => c.Name).Should().Equal("Clue", "Treasure", "Ensnaring Bridge", "Leyline of the Void");
        view.You.Attackables.Select(c => c.Name).Should().Equal("Karn, the Great Creator", "Invasion of Tarkir");
    }

    [Fact]
    public void ATypeChange_MovesTheCard_WhenTheStateChanges()
    {
        var id = Guid.NewGuid();
        CardSnapshotDto Kaito(params string[] types) => Card("Kaito, Bane of Nightmares", types) with { InstanceId = id };
        var bot = Player(Bot, "Bot");
        var yours = MatchViewBuilder.Build(State(Me, Player(Me, "You", battlefield: Zone(Kaito("Planeswalker", "Creature"))), bot), Me, null);
        var not = MatchViewBuilder.Build(State(Me, Player(Me, "You", battlefield: Zone(Kaito("Planeswalker"))), bot), Me, null);
        yours.You.Creatures.Should().ContainSingle(c => c.InstanceId == id);
        not.You.Attackables.Should().ContainSingle(c => c.InstanceId == id);
        not.You.Creatures.Should().BeEmpty();
    }

    [Fact]
    public void ManaPrompt_LightsYourUntappedManaSources_Only()
    {
        // CR 601.2g: a cost the engine cannot pay automatically (a Treasure, an attack tax) is
        // paid by picking sources; the prompt does not list them, so your untapped permanents
        // with a mana ability are lit (and so in the Tab ring).
        var mountain = Land("Mountain") with { ProducedManaColors = "R" };
        var tapped = Land("Mountain", tapped: true) with { ProducedManaColors = "R" };
        var treasure = Card("Treasure", "Artifact") with { ProducedManaColors = "WUBRG" };
        var bear = Creature("Grizzly Bears", 2, 2);
        var theirs = Land("Forest") with { ProducedManaColors = "G" };
        var state = State(Me, Player(Me, "Me", battlefield: Zone(mountain, tapped, treasure, bear)),
            Player(Bot, "Bot", battlefield: Zone(theirs)));
        var prompt = Classify(Prompt(nameof(ChooseManaCommand), nameof(CancelCastCommand)) with
        {
            ManaPayment = new ManaPaymentViewDto(null, bear.InstanceId, "Grizzly Bears", "{1}", "{1}", AutoPayAvailable: false),
        });

        var view = MatchViewBuilder.Build(state, Me, prompt);

        view.You.Battlefield.Where(c => c.Highlight == CardHighlight.Selectable).Select(c => c.InstanceId)
            .Should().BeEquivalentTo([mountain.InstanceId, treasure.InstanceId]);
        view.Opponent.Battlefield.Should().OnlyContain(c => c.Highlight == CardHighlight.None);
        MatchViewBuilder.Build(state, Me, null).You.Battlefield.Should().OnlyContain(c => c.Highlight == CardHighlight.None);
    }

    /// <summary>#52: the engine's verdict and its plain words reach the view; the client adds none.</summary>
    [Fact]
    public void ACardTheEngineRefuses_IsRefusedInTheView_WithTheEnginesSummary()
    {
        var ragavan = Creature("Ragavan, Nimble Pilferer", 2, 1) with
        {
            IsPlayable = false,
            NotPlayableReason = "Ragavan, Nimble Pilferer is not implemented in full: a way to cast it is never offered (Dash, #4163).",
            NotPlayableSummary = "Dash is not supported yet.",
        };
        var noSummary = Card("Old Card") with { IsPlayable = false, NotPlayableReason = "Old Card is not implemented." };
        var noReason = Card("Odd Card") with { IsPlayable = false };
        var bolt = Card("Lightning Bolt");
        var state = State(Me, Player(Me, "Me", hand: Zone(ragavan, noSummary, noReason, bolt), graveyard: Zone(ragavan with { InstanceId = Guid.NewGuid() })),
            Player(Bot, "Bot"));

        var view = MatchViewBuilder.Build(state, Me, prompt: null);

        var hand = view.You.Hand;
        hand[0].IsRefused.Should().BeTrue();
        hand[0].NotPlayable.Should().Be("Dash is not supported yet.", "the summary is for a player; the full reason names items");
        hand[1].NotPlayable.Should().Be("Old Card is not implemented.", "the reason stands in when there is no summary");
        hand[2].NotPlayable.Should().Be(CardView.RefusedWithoutReason);
        hand[3].IsRefused.Should().BeFalse();
        hand[3].NotPlayable.Should().BeNull();
        view.You.Graveyard.Single().NotPlayable.Should().Be("Dash is not supported yet.", "a card castable from a pile says why it is not");
    }

    [Fact]
    public void ARefusedCard_IsNeverLitPlayable_UnlessThePromptListsIt()
    {
        var refused = Card("Glasswing Grace // Age-Graced Chapel", "Enchantment") with
        {
            IsPlayable = false, NotPlayableSummary = "This Aura is not supported yet.",
        };
        var other = Card("Utopia Sprawl", "Enchantment") with { IsPlayable = false, NotPlayableSummary = "This Aura is not supported yet." };
        var state = State(Me, Player(Me, "Me", hand: Zone(refused, other)), Player(Bot, "Bot"));
        // CR 712.3: the back face (a land) of a card whose front is refused may still be offered.
        var prompt = Classify(Prompt(nameof(PassPriorityCommand)) with { LegalActions = new LegalActionsDto([refused.InstanceId], [], []) });

        var hand = MatchViewBuilder.Build(state, Me, prompt).You.Hand;

        hand[0].Highlight.Should().Be(CardHighlight.Playable, "the highlight is the prompt's, not the verdict's");
        hand[0].IsRefused.Should().BeTrue();
        hand[1].Highlight.Should().Be(CardHighlight.None);
    }


    [Fact]
    public void ATurnUpOption_LightsThePermanentItIsFor_AndNoOtherCard()
    {
        // CR 116.2b: the face-down permanent has no ability in the prompt, only the special action.
        var faceDown = Creature("Face-down permanent", 2, 2) with { IsFaceDown = true };
        var bystander = Creature("Grizzly Bears", 2, 2);
        var prompt = Classify(Prompt(nameof(PassPriorityCommand), nameof(TurnFaceUpCommand)) with
        {
            LegalActions = new LegalActionsDto([], [], [],
                TurnFaceUpOptions: [new TurnFaceUpOptionDto("a/1/f0", faceDown.InstanceId, "Turn face up", "{1}{G}")]),
        });

        var view = MatchViewBuilder.Build(State(Me, Player(Me, "Me", battlefield: Zone(faceDown, bystander)), Player(Bot, "Bot")), Me, prompt);

        view.You.Creatures.Single(c => c.IsFaceDown).Highlight.Should().Be(CardHighlight.Playable);
        view.You.Creatures.Single(c => !c.IsFaceDown).Highlight.Should().Be(CardHighlight.None);
        view.You.Creatures.Single(c => c.IsFaceDown).Activatable.Should().BeEmpty("it is not an ability");
    }
}
