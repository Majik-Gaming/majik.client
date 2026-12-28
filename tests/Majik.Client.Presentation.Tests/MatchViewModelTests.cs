using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using static Majik.Client.Presentation.Tests.Fixtures;

namespace Majik.Client.Presentation.Tests;

public class MatchViewModelTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();

    private readonly FakeSession _session = new(Me);
    private readonly MatchViewModel _vm;
    private int _changed;

    public MatchViewModelTests()
    {
        _session.State = State(Me, Player(Me, "Me"), Player(Bot, "Bot"));
        _vm = new MatchViewModel(_session, CardInfoService.Shared);
        _vm.Changed += () => _changed++;
    }

    /// <summary>Wait for a submit on the test's own thread (the view model's owner thread).</summary>
    private static void Finish(Task task)
    {
        if (!task.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("submit did not complete");
    }

    private static PromptDto Priority(params Guid[] lands) =>
        new(Guid.NewGuid(), Me, [nameof(PassPriorityCommand), nameof(PlayLandCommand)])
        {
            LegalActions = new LegalActionsDto(lands, [], []),
        };

    [Fact]
    public void AResumeConsumesHistoryAndOnlyPresentsTheLiveBeatOncePerView()
    {
        EventMessage Shuffle(long seq) => new(new EventDto(Guid.NewGuid(), "LibraryShuffledEvent", DateTime.UnixEpoch,
            System.Text.Json.JsonSerializer.SerializeToElement(new { playerId = Me }), seq));
        var missed = Shuffle(5);
        var live = Shuffle(6);
        _session.Enqueue(missed with { IsReplay = true });
        _session.Enqueue(live);
        _vm.Pump();
        _vm.CueBaseline.Should().Be(1);
        _vm.LastEvents.Should().Equal(live.Event);
        _vm.TakeCardCues().Should().ContainSingle().Which.Identity.Number.Should().Be(6);
        _vm.Pump();
        _vm.TakeCardCues().Should().BeEmpty();

        _session.Enqueue(missed);
        _session.Enqueue(live);
        _vm.Pump();
        _vm.CueBaseline.Should().Be(1);
        _vm.LastEvents.Should().BeEmpty("damage and other board feedback share the live cue boundary");
        _vm.TakeCardCues().Should().BeEmpty();

        var otherSeat = new FakeSession(Bot);
        var otherView = new MatchViewModel(otherSeat, CardInfoService.Shared);
        otherSeat.Enqueue(live);
        otherView.Pump();
        otherView.TakeCardCues().Should().ContainSingle().Which.Identity.Number.Should().Be(6);
    }

    [Fact]
    public void PhasingLog_NamesBothHalvesOfAnUntap_AndKeepsFaceDownCardsPrivate()
    {
        var outCard = Creature("Sapphire Drake", 4, 4);
        var concealed = Creature("Hill Giant", 3, 3) with { Name = PhasedPermanentView.FaceDownName, IsFaceDown = true };
        var inCard = Creature("Spirit", 1, 1, tapped: true) with { IsToken = true };
        var me = Player(Me, "Me");
        var bot = Player(Bot, "Bot", battlefield: Zone(outCard, concealed));
        _session.State = State(Me, me with
        {
            PhasedOut = [new(inCard.InstanceId, "Spirit", false, Me, false) { IsToken = true }],
        }, bot);
        _vm.Pump();

        _session.State = State(Me, me with { Battlefield = Zone(inCard) }, bot with
        {
            Battlefield = Zone(),
            PhasedOut =
            [
                new(outCard.InstanceId, "Sapphire Drake", false, Bot, false),
                new(concealed.InstanceId, PhasedPermanentView.FaceDownName, true, Bot, false),
            ],
        });
        _session.Event(PhasingEvents.Out, new { permanentIds = new[] { outCard.InstanceId } });
        _session.Event(PhasingEvents.Out, new { permanentIds = new[] { concealed.InstanceId } });
        _session.Event(PhasingEvents.In, new { permanentIds = new[] { inCard.InstanceId } });
        _vm.Pump();

        _vm.Log.Select(line => line.Text).Should().Equal(
            "Bot's Sapphire Drake phases out", "A face-down permanent phases out", "Your Spirit token phases in");
        _vm.View.FindCard(inCard.InstanceId)!.Tapped.Should().BeTrue();
        _vm.View.FindCard(concealed.InstanceId).Should().BeNull();
    }

    [Fact]
    public void PhasingLog_ClaimsNoOwner_WhenTheOnesBeyondTheNamedAreAnothersSeat()
    {
        var mine = new[] { Creature("Ox", 1, 1), Creature("Elk", 1, 1), Creature("Ram", 1, 1) };
        var theirs = Creature("Boar", 1, 1);
        _session.State = State(Me, Player(Me, "Me", battlefield: Zone(mine)), Player(Bot, "Bot", battlefield: Zone(theirs)));
        _vm.Pump();

        _session.State = State(Me, Player(Me, "Me") with
        {
            PhasedOut = [.. mine.Select(c => new PhasedPermanentDto(c.InstanceId, c.Name, false, Me, false))],
        }, Player(Bot, "Bot") with { PhasedOut = [new(theirs.InstanceId, "Boar", false, Bot, false)] });
        _session.Event(PhasingEvents.Out, new { permanentIds = mine.Append(theirs).Select(c => c.InstanceId).ToArray() });
        _vm.Pump();

        _vm.Log.Select(line => line.Text).Should().Equal("Your Ox, your Elk, your Ram and 1 more phase out");
    }

    /// <summary>#219: a line of the client's own (a joined game's format) is one the reader sees.</summary>
    [Fact]
    public void ANote_IsALineOfTheLog()
    {
        _vm.Note("This game is in the host's format: Legacy.");

        LogSections.Of(_vm.Log).SelectMany(s => s.Lines).Select(l => l.Text)
            .Should().Equal("This game is in the host's format: Legacy.");
    }

    /// <summary>#53: a choice asked of this seat during the opponent's turn, while the opponent
    /// holds priority (Sundering Eruption's search, Browbeat), is shown and answerable, named after
    /// its card.</summary>
    [Fact]
    public async Task AChoiceDuringTheOpponentsResolution_IsShownWithItsCard_AndAnswerable()
    {
        _session.State = State(Me, Player(Me, "Me"), Player(Bot, "Bot"), active: Bot) with { PriorityPlayerId = Bot };
        _session.Prompt(new PromptDto(Guid.NewGuid(), Me, ["ChooseYesNoCommand"])
        {
            YesNoView = new YesNoViewDto("Take 5 damage?", "Take 5", "Let them draw", "Browbeat"),
        });
        _vm.Pump();
        var prompt = _vm.CurrentPrompt.Should().BeOfType<YesNoPrompt>().Subject;
        prompt.Text.Should().Be("Browbeat: Take 5 damage?");
        await _vm.Submit(new ChooseYesNoCommand(true));
        _session.Submitted.Should().ContainSingle().Which.Should().BeOfType<ChooseYesNoCommand>();
    }

    [Fact]
    public void Pump_DrainsEverything_ReSnapshots_AndRaisesChangedOnce()
    {
        _vm.Pump();
        _changed = 0;
        var reads = _session.StateReads;
        _session.Event("TurnStartedEvent", new { playerId = Me, turn = 3 });
        _session.Event("LifeChangedEvent", new { playerId = Bot, previous = 20, current = 17 });
        _session.Prompt(Priority());
        _session.State = State(Me, Player(Me, "Me"), Player(Bot, "Bot", life: 17), turn: 3);

        _vm.Pump();

        _changed.Should().Be(1);
        _session.StateReads.Should().Be(reads + 1, "one snapshot per pump");
        _vm.View.Opponent.Life.Should().Be(17);
        _vm.CurrentPrompt.Should().BeOfType<PriorityPrompt>();
        _vm.LastEvents.Should().HaveCount(2);
    }

    [Fact]
    public void Pump_WithAPromptAndNoEvents_ClearsTheLastBatch()
    {
        _vm.Pump();
        _session.Event("LifeChangedEvent", new { playerId = Bot, previous = 20, current = 17 });
        _vm.Pump();
        _vm.LastEvents.Should().HaveCount(1);

        _session.Prompt(Priority());
        _vm.Pump();

        _vm.LastEvents.Should().BeEmpty("a prompt alone must not cue the last batch again");
    }

    [Fact]
    public void Pump_WithNothingQueued_RaisesNothing()
    {
        _vm.Pump(); // first pump takes the opening snapshot
        _changed = 0;
        var reads = _session.StateReads;

        _vm.Pump();
        _vm.Pump();

        _changed.Should().Be(0);
        _session.StateReads.Should().Be(reads);
    }

    [Fact]
    public void ViewIsReplacedWholesale_AndHighlightsFollowThePrompt()
    {
        var land = Land("Mountain");
        _session.State = State(Me, Player(Me, "Me", hand: Zone(land)), Player(Bot, "Bot"));
        _session.Prompt(Priority(land.InstanceId));
        _vm.Pump();
        var before = _vm.View;
        before.You.Hand.Single().Highlight.Should().Be(CardHighlight.Playable);

        Finish(_vm.Submit(Intents.PlayLand(land.InstanceId)));

        _vm.CurrentPrompt.Should().BeNull("the answered prompt is cleared");
        _vm.View.Should().NotBeSameAs(before);
        _vm.View.You.Hand.Single().IsHighlighted.Should().BeFalse();
        _session.Submitted.Should().ContainSingle().Which.Should().Be(new PlayLandCommand(land.InstanceId));
    }

    [Fact]
    public void Rejection_SetsLastRejection_AndKeepsThePrompt()
    {
        _session.Prompt(Priority());
        _vm.Pump();
        var prompt = _vm.CurrentPrompt;
        _session.Responder = _ => Task.FromResult(SubmitResult.Rejected("Engine expected PassPriorityCommand, got MulliganCommand."));
        _changed = 0;

        Finish(_vm.Submit(Intents.Keep()));

        _vm.LastRejection.Should().Contain("Engine expected");
        _vm.CurrentPrompt.Should().BeSameAs(prompt);
        _changed.Should().Be(1);

        // A corrected answer clears it.
        _session.Responder = _ => Task.FromResult(SubmitResult.Ok);
        Finish(_vm.Submit(Intents.Pass()));
        _vm.LastRejection.Should().BeNull();
        _vm.CurrentPrompt.Should().BeNull();
    }

    [Fact]
    public async Task ASessionException_IsReportedAsARejection_NotThrown()
    {
        _session.Prompt(Priority());
        _vm.Pump();
        _session.Responder = _ => throw new InvalidOperationException("transport down");

        await FluentActions.Awaiting(() => _vm.Submit(Intents.Pass())).Should().NotThrowAsync();

        _vm.LastRejection.Should().Contain("transport down");
        _vm.CurrentPrompt.Should().NotBeNull();
    }

    [Fact]
    public void ASubmitResultFromAnotherThread_IsAppliedAtTheNextPump()
    {
        _session.Prompt(Priority());
        _vm.Pump();
        var gate = new TaskCompletionSource<SubmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.Responder = _ => gate.Task;
        var changedThreads = new List<int>();
        _vm.Changed += () => changedThreads.Add(Environment.CurrentManagedThreadId);

        var submit = _vm.Submit(Intents.Pass());
        _vm.IsSubmitting.Should().BeTrue();
        gate.SetResult(SubmitResult.Rejected("nope"));
        Finish(submit); // its continuation ran on a pool thread: deferred
        _vm.LastRejection.Should().BeNull("nothing is applied off the owner thread");

        _vm.Pump();

        _vm.LastRejection.Should().Be("nope");
        _vm.IsSubmitting.Should().BeFalse();
        changedThreads.Should().OnlyContain(t => t == Environment.CurrentManagedThreadId);
    }

    [Fact]
    public void NewPrompt_ClearsTheLastRejection()
    {
        _session.Prompt(Priority());
        _vm.Pump();
        _session.Responder = _ => Task.FromResult(SubmitResult.Rejected("bad"));
        Finish(_vm.Submit(Intents.Keep()));
        _vm.LastRejection.Should().Be("bad");

        _session.Prompt(Priority());
        _vm.Pump();

        _vm.LastRejection.Should().BeNull();
    }

    [Fact]
    public void ReopenedDamagePrompt_IgnoresTheOldControlsAndTheirLateResult()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var raw = Priority() with
        {
            ExpectedKinds = [nameof(ChooseDamageDivisionCommand)],
            DamageDivisionView = new DamageDivisionViewDto("Attacker", 2,
                [new DamageDivisionTargetDto(first, "Blocker"), new DamageDivisionTargetDto(second, "Defender")],
                Combat: true, MinimumPerTarget: 0),
        };
        _session.Prompt(raw);
        _vm.Pump();
        var oldPrompt = _vm.CurrentPrompt!;
        var oldAnswer = Intents.DivideDamage([new(first, 0), new(second, 2)]);
        var result = new TaskCompletionSource<SubmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.Responder = _ => result.Task;
        var pending = _vm.Submit(oldAnswer, oldPrompt);

        _session.Prompt(raw with { Label = "Revise damage", DamageDivisionView = raw.DamageDivisionView with
        {
            Targets = [new DamageDivisionTargetDto(second, "Defender"), new DamageDivisionTargetDto(Guid.NewGuid(), "Blocker")],
        } });
        _vm.Pump();
        var reopened = _vm.CurrentPrompt!;
        result.SetResult(SubmitResult.Rejected("Old refusal"));
        Finish(pending);
        _vm.Pump();

        _vm.CurrentPrompt.Should().BeSameAs(reopened);
        _vm.LastRejection.Should().BeNull();
        Finish(_vm.Submit(oldAnswer, oldPrompt));
        _session.Submitted.Should().ContainSingle().Which.Should().BeSameAs(oldAnswer);
    }

    [Fact]
    public void Ended_SetsEnded_AndClearsThePrompt()
    {
        _session.Prompt(Priority());
        _vm.Pump();

        _session.End(GameOutcome.Faulted, null, "boom");
        _vm.Pump();

        _vm.Ended.Should().NotBeNull();
        _vm.Ended!.Outcome.Should().Be(GameOutcome.Faulted);
        _vm.Ended.FaultText.Should().Be("boom");
        _vm.CurrentPrompt.Should().BeNull();
    }

    [Fact]
    public void ASafetyNetDraw_IsADraw_NotALossOrAFault_AndSaysWhy()
    {
        _session.Event("LoopSafetyNetTrippedEvent", new { message = "Runaway loop", actionsThisStep = 5000, stackDepth = 3 });
        _session.End(GameOutcome.Draw, null);
        _vm.Pump();

        _vm.Ended!.Outcome.Should().Be(GameOutcome.Draw);
        _vm.Ended.WinnerId.Should().BeNull();
        _vm.SafetyNetMessage.Should().Be("Runaway loop");
    }

    [Fact]
    public void AnOrdinaryDraw_HasNoSafetyNetMessage()
    {
        _session.End(GameOutcome.Draw, null);
        _vm.Pump();

        _vm.SafetyNetMessage.Should().BeNull();
    }

    [Fact]
    public async Task Concede_GoesToTheSession()
    {
        await _vm.Concede();
        _session.Concedes.Should().Be(1);
    }

    [Fact]
    public void Events_BecomeReadableLogLines()
    {
        var bolt = Card("Lightning Bolt");
        var bear = Creature("Grizzly Bears", 2, 2);
        _session.State = State(Me, Player(Me, "Me", battlefield: Zone(bear)), Player(Bot, "Bot"));
        _session.Event("TurnStartedEvent", new { playerId = Me, turn = 4 });
        _session.Event("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Lightning Bolt", cardId = bolt.InstanceId, cardName = "Lightning Bolt" });
        _session.Event("DamageDealtEvent", new { sourceInstanceId = bolt.InstanceId, targetInstanceId = bear.InstanceId, targetIsPlayer = false, amount = 3, damageType = "Spell" });
        _session.Event("LifeChangedEvent", new { playerId = Me, previous = 20, current = 17 });
        _session.Event("CardDrawnEvent", new { playerId = Bot, hidden = true });
        _session.Event("CardMovedEvent", new { from = "Battlefield", to = "Graveyard", ownerId = Me, cardId = bear.InstanceId, cardName = "Grizzly Bears" });
        _session.Event("StepStartedEvent", new { step = "BeginningOfCombat", playerId = Me });
        _session.Event("PlayerLostEvent", new { playerId = Bot });
        _session.Event("SomethingNewEvent", new { });

        _vm.Pump();

        _vm.Log.Select(l => l.Text).Should().Equal(
            "Turn 4 · Your turn",
            "Bot casts Lightning Bolt",
            "Lightning Bolt deals 3 damage to Grizzly Bears",
            "Your life: 20 → 17",
            "Bot draws a card",
            "Grizzly Bears is put into your graveyard from the battlefield",
            "Beginning of combat",
            "Bot loses the game",
            "Something new");
        _vm.Log.Single(l => l.EventType == "StepStartedEvent").IsMinor.Should().BeTrue();
        _vm.Log.Select(l => l.Seq).Should().BeInAscendingOrder();
    }

    [Fact]
    public void Log_NamesCombatDamage_AndHidesEmptyOrUnnameableLines()
    {
        var guide = Creature("Goblin Guide", 2, 2);
        var swiftspear = Creature("Monastery Swiftspear", 1, 2);
        _session.State = State(Me, Player(Me, "Me", battlefield: Zone(swiftspear)), Player(Bot, "Bot", battlefield: Zone(guide)));
        _session.Event("CombatDamageDealtEvent", new { sourceInstanceId = guide.InstanceId, targetInstanceId = Me, targetIsPlayer = true, amount = 2, damageType = "Combat" });
        _session.Event("PermanentTappedEvent", new { });
        _session.Event("CreatureAttacksEvent", new { });
        _session.Event("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "TriggeredAbility", description = "Goblin Guide trigger" });
        _session.Event("CardMovedEvent", new { from = "Hand", to = "Stack", ownerId = Me, cardId = Guid.NewGuid(), cardName = "Lava Dart" });
        _session.Event("DamageDealtEvent", new { sourceInstanceId = Guid.NewGuid(), targetInstanceId = swiftspear.InstanceId, targetIsPlayer = false, amount = 1, damageType = "Spell" });

        _vm.Pump();

        _vm.Log.Where(l => !l.IsMinor).Select(l => l.Text).Should().Equal(
            "Goblin Guide deals 2 damage to you",
            "Goblin Guide's trigger resolves",
            "A source deals 1 damage to Monastery Swiftspear");
        _vm.Log.Should().HaveCount(6, "hidden lines are kept, only marked minor");
    }

    [Fact]
    public void PriorityBookkeeping_IsMinor()
    {
        _session.Event("PriorityReceivedEvent", new { });
        _session.Event("PriorityPassedEvent", new { });
        _session.Event("AllPlayersPassedEvent", new { });
        _session.Event("OpeningHandCheckEvent", new { });

        _vm.Pump();

        _vm.Log.Should().HaveCount(4).And.OnlyContain(l => l.IsMinor);
    }

    [Fact]
    public void AnUnknownOrEmptyRequiredPrompt_IsShown_AndLoggedAsADefect()
    {
        _session.Prompt(new PromptDto(Guid.NewGuid(), Me, ["SomeFutureCommand"]));
        _vm.Pump();

        _vm.CurrentPrompt.Should().BeOfType<UnknownPrompt>();
        _vm.Log.Should().ContainSingle(l => l.EventType == "PromptDefect").Which.Text.Should().Contain("SomeFutureCommand");

        _session.Prompt(new PromptDto(Guid.NewGuid(), Me, [nameof(ChoiceCommand)])
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1), ChoiceOptions = [],
        });
        _vm.Pump();
        _vm.CurrentPrompt!.IsEmptyRequired.Should().BeTrue();
        _vm.Log.Count(l => l.EventType == "PromptDefect").Should().Be(2);
    }

    [Fact]
    public void Submit_RaisesSubmittedWithTheCommand_BeforeTheSessionAnswers()
    {
        var seen = new List<Majik.Core.Api.Commands.GameCommand>();
        _vm.Submitted += seen.Add;
        var command = Intents.Pass();
        _session.Responder = _ => Task.FromResult(SubmitResult.Ok);

        Finish(_vm.Submit(command));

        seen.Should().ContainSingle().Which.Should().BeSameAs(command);
    }


    [Fact]
    public void ATurnedUpPermanent_IsFollowedFromItsAliasToTheIdItHasNow()
    {
        // CR 708.8: an opponent knew the face-down object by an alias; once turned up both ids are public.
        var alias = Guid.NewGuid();
        var real = Guid.NewGuid();
        var me = _session.ViewerId;
        _session.State = Fixtures.State(me, Fixtures.Player(me, "Alice"), Fixtures.Player(Guid.NewGuid(), "Bot",
            battlefield: Fixtures.Zone(Fixtures.Creature("Grizzly Bears", 2, 2) with { InstanceId = real })));
        _session.Event("PermanentTurnedFaceUp", new { faceDownId = alias, cardId = real });
        _vm.Pump();

        _vm.View.TurnedUp.Should().Contain(alias, real);
        _vm.View.Current(alias).Should().Be(real);
        _vm.View.Current(real).Should().Be(real);
        var other = Guid.NewGuid();
        _vm.View.Current(other).Should().Be(other, "an id never turned up is itself");
    }
}
