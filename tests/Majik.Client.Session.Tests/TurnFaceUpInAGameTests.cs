using System.Collections.Concurrent;
using System.Text.Json;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit.Abstractions;

namespace Majik.Client.Session.Tests;

/// <summary>
/// majik.client#328 with the real engine (engine #6129, #6020): a table of three people. Alice controls a manifested
/// or cloaked card. When Bob casts Llanowar Elves and that spell is on the stack, Alice, who has priority, turns her
/// card face up (CR 116.2b, 708.7): first she cancels the payment, which reveals nothing, then she pays. Everything the three seats
/// read goes the way it does in a real game, through <see cref="MatchViewModel"/>: the viewer's masked snapshot, prompt
/// and events, the prompt classifier, the ability menu and the auto-pass rule. Alice answers only with commands the
/// menu and <see cref="Intents"/> build from what the prompt offered; Bob and Cara pass. What the opponents never get is
/// checked on the raw stream each seat received, and that stream is replayed into a fresh view model.
/// <para>The fixture calls <see cref="ManifestEffect.Resolve"/> or <see cref="CloakEffect.Cloak"/> at turn start: no
/// card that manifests or cloaks is castable on engine main yet (every one is refused, "Not yet proved in a game"), so
/// there is no cast to drive. Switch the fixture to a real cast when one is proved.</para>
/// <para>The Godot scene has separate coverage in EngineAdoptionScenarios.</para>
/// </summary>
[Collection(EngineSessionCollection.Name)]
public sealed class TurnFaceUpInAGameTests(ITestOutputHelper output)
{
    private const string Elves = "Llanowar Elves";
    private const string Hidden = "Grizzly Bears";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(120);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TurnUpWithASpellPending_TheOtherTwoSeatsNeverLearnTheCardBeforehand(bool cloak)
    {
        var turnUpQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opponentsPumped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hooks = new SessionTestHooks(
            ConfigureFacade: f =>
            {
                var (alice, bobSeat) = (f.SeatsAsSetUp[0], f.SeatsAsSetUp[1]);
                for (var i = 0; i < 4; i++)
                    f.Place(alice, alice.Zones.Library.GetCards().First(c => c.Name == "Forest"), ZoneType.Battlefield);
                f.Place(bobSeat, bobSeat.Zones.Library.GetCards().First(c => c.Name == "Forest"), ZoneType.Battlefield);
                f.Place(bobSeat, bobSeat.Zones.Library.GetCards().First(c => c.Name == Elves), ZoneType.Hand);
                var manifested = false;
                f.EventBus.Subscribe<TurnStartedEvent>(_ =>
                {
                    if (manifested) return;
                    manifested = true;
                    // The one Grizzly Bears of the game goes on top of the library (from the hand, if she drew it), so no
                    // public line of the game can carry its name before it is turned up.
                    var bears = alice.Zones.Library.GetCards().Concat(alice.Zones.Hand.GetCards()).First(c => c.Name == Hidden);
                    if (!alice.Zones.Library.RemoveCard(bears)) alice.Zones.Hand.RemoveCard(bears);
                    ((Zone)alice.Zones.Library).InsertCardAt(0, bears);
                    // The event runs inside the game scope, where effects can look up the live zone service.
                    var zones = ZoneServiceRegistry.Get(alice) ?? throw new InvalidOperationException("No game zone service");
                    (cloak ? CloakEffect.Cloak(alice, zones) : ManifestEffect.Resolve(alice, zones)).Should().NotBeNull();
                });
                // The facade's event observer already queued the reveal for every seat. Hold
                // the engine here so the observers can pump before the next prompt publishes state.
                f.EventBus.Subscribe<PermanentTurnedFaceUp>(_ =>
                {
                    turnUpQueued.SetResult();
                    opponentsPumped.Task.WaitAsync(SessionProbe.DefaultTimeout).GetAwaiter().GetResult();
                });
            },
            DeckCards: new Dictionary<int, IReadOnlyList<string>>
            {
                // One Grizzly Bears, which is what her manifest takes, and no other card of that name in the game.
                [0] = Enumerable.Repeat("Forest", 4).Append(Hidden).Concat(Enumerable.Repeat("Plains", 55)).ToList(),
                [1] = new[] { Elves, "Forest" }.Concat(Enumerable.Repeat("Plains", 58)).ToList(),
                [2] = Enumerable.Repeat("Mountain", 60).ToList(),
            });
        await using var host = GameHost.Start(new GameHostOptions(
            [new SeatOptions("Alice", "Burn"), new SeatOptions("Bob", "Burn"), new SeatOptions("Cara", "Burn")],
            Seed: 7, MaxTurns: 6, FirstSeat: 0), hooks);

        var taps = Enumerable.Range(0, 3).Select(i => new Tap(host.SessionFor(i))).ToArray();
        var models = taps.Select(t => new MatchViewModel(t, CardInfoService.Shared)).ToArray();
        var passive = new SimplePromptAnswerer(AnswerPolicy.Passive);
        var (alice, bob, cara) = (models[0], models[1], models[2]);

        // What Alice's script saw, for the assertions below.
        Guid aliceKnows = Guid.Empty, bobKnows = Guid.Empty, caraKnows = Guid.Empty;
        IReadOnlyList<AbilityMenuRow>? menu = null;
        PriorityPrompt? withSpellPending = null;
        MatchView? aliceWithSpellPending = null;
        PriorityPrompt? afterTurnUp = null;
        MatchView? aliceAfter = null;
        PayManaPrompt? cancellable = null;
        var optionIds = new List<string>();
        int[]? opponentsBeforePayment = null;
        int[]? opponentsBeforeAttempt = null;
        Tap[] opponents = [taps[1], taps[2]];
        int[] MessageCounts() => opponents.Select(t => t.Seen.Count).ToArray();
        int[] PromptCounts() => opponents.Select(t => t.Seen.OfType<PromptMessage>().Count()).ToArray();
        var aliceSteps = new List<string>();
        var step = 0;
        var stop = DateTime.UtcNow + Deadline;

        while (DateTime.UtcNow < stop && afterTurnUp == null)
        {
            foreach (var model in models) model.Pump();
            foreach (var model in models)
                if (model.Ended is { } ended)
                    throw new InvalidOperationException($"the game ended first: {ended.Outcome} {ended.FaultText} after {string.Join(" > ", aliceSteps)}");
            await Task.Delay(5);

            foreach (var seat in new[] { 1, 2 })
            {
                if (models[seat].CurrentPrompt is not { } prompt) continue;
                var seen = models[seat].View;
                // Bob casts his Elves in his own first main phase: that spell is the one Alice answers with the turn-up.
                var answer = seat == 1 && prompt is PriorityPrompt bp && seen.IsYourTurn && seen.Stack.Count == 0
                    && (seen.Phase ?? "").Contains("Main", StringComparison.Ordinal)
                    && seen.You.Hand.FirstOrDefault(c => c.Name == Elves) is { } bobElves && bp.CastableCardIds.Contains(bobElves.InstanceId)
                        ? Intents.Cast(bobElves.InstanceId, bp.OptionsFor(bobElves.InstanceId).FirstOrDefault()?.Id)
                        : passive.Answer(prompt.Raw, taps[seat].GetState()!);
                await Accepts(models[seat], answer, prompt);
            }

            if (alice.CurrentPrompt is not { } current) continue;
            var view = alice.View;
            GameCommand? command = null;
            switch (current)
            {
                // Her first prompt with the card face down: look at what each seat has.
                case PriorityPrompt p when step == 0 && view.You.Battlefield.Any(c => c.IsFaceDown):
                {
                    var faceDown = view.You.Battlefield.Single(c => c.IsFaceDown);
                    aliceKnows = faceDown.InstanceId;
                    faceDown.FaceDownCard!.Name.Should().Be(Hidden, "its controller may look at it (CR 708.5)");
                    p.TurnUpOf(faceDown.InstanceId).Should().ContainSingle("the manifested card is a creature card: it may be turned up for its mana cost");
                    bobKnows = OtherSeatsFaceDown(bob, alice).InstanceId;
                    caraKnows = OtherSeatsFaceDown(cara, alice).InstanceId;
                    command = Intents.Pass();
                    aliceSteps.Add("look");
                    step = 1;
                    break;
                }

                // Bob's Elves are on the stack and Alice has priority: the turn-up is offered with a spell pending.
                case PriorityPrompt p when step is 1 or 3 && view.Stack.Count > 0 && view.Stack[0].Description == Elves
                                           && view.Stack[0].ControllerId == bob.ViewerId && p.TurnUpOptions is { Count: > 0 }:
                {
                    foreach (var other in new[] { bob, cara }) other.Pump();
                    if (step == 1) opponentsBeforeAttempt = MessageCounts();
                    else MessageCounts().Should().Equal(opponentsBeforeAttempt!, "no seat is told that an attempt was made and taken back");
                    withSpellPending = p;
                    aliceWithSpellPending = view;
                    var faceDown = view.You.Battlefield.Single(c => c.IsFaceDown);
                    menu = AbilityMenu.For(p, faceDown, null);
                    optionIds.Add(p.TurnUpOptions![0].Id);
                    command = menu.Single(r => r.IsTurnUp).Command;
                    aliceSteps.Add("turn up");
                    step++;
                    break;
                }

                // The first payment is taken back: nothing is revealed and she still has priority with the card face down.
                case PayManaPrompt pay when step == 2:
                    cancellable = pay;
                    command = Intents.CancelCast();
                    aliceSteps.Add("cancel the payment");
                    step = 3;
                    break;

                case PayManaPrompt:
                    command = Intents.AutoPayMana();
                    aliceSteps.Add("pay");
                    if (step == 4)
                    {
                        // Replay only the prefix including the cancelled attempt, while the card is still hidden.
                        foreach (var tap in opponents)
                        {
                            var replay = new MatchViewModel(new Replay(tap), CardInfoService.Shared);
                            replay.Pump();
                            replay.View.TurnedUp.Should().BeEmpty();
                            replay.View.Player(alice.ViewerId)!.Battlefield.Single(c => c.IsFaceDown).FaceDownCard.Should().BeNull();
                            replay.Log.Should().NotContain(l => l.Text.Contains(Hidden, StringComparison.Ordinal));
                        }
                        opponentsBeforePayment = PromptCounts();
                        step = 5;
                    }
                    break;

                case PriorityPrompt p when step == 5 && !view.You.Battlefield.Any(c => c.IsFaceDown):
                    afterTurnUp = p;
                    aliceAfter = view;
                    break;

                case PriorityPrompt pp:
                    command = Intents.Pass();
                    aliceSteps.Add($"pass[{view.Phase}]");
                    break;

                default:
                    command = passive.Answer(current.Raw, taps[0].GetState()!);
                    aliceSteps.Add(current.GetType().Name);
                    break;
            }
            if (step == 5 && command is ChooseManaCommand)
            {
                try
                {
                    await Accepts(alice, command, current);
                    await turnUpQueued.Task.WaitAsync(SessionProbe.DefaultTimeout);
                    foreach (var (model, tap) in new[] { (bob, taps[1]), (cara, taps[2]) })
                    {
                        model.Pump();
                        tap.Seen.OfType<EventMessage>().Should().ContainSingle(m => m.Event.Type == "PermanentTurnedFaceUp");
                    }
                }
                finally
                {
                    opponentsPumped.TrySetResult();
                }
            }
            else if (command != null) await Accepts(alice, command, current);
        }

        output.WriteLine("Alice: " + string.Join(" > ", aliceSteps));
        afterTurnUp.Should().NotBeNull($"Alice turns the card up within the deadline: {string.Join(" > ", aliceSteps)}");

        // ── The turn-up as the controller's client sees it ────────────────────────────────────────────────────────
        var row = menu!.Single(r => r.IsTurnUp);
        row.Cost.Should().Be("{1}{G}", "Grizzly Bears' mana cost, as the engine states it");
        row.Command.Should().BeOfType<TurnFaceUpCommand>().Which.OptionId.Should().Be(optionIds[^1], "only the id the prompt offered");
        optionIds.Should().HaveCount(2).And.OnlyHaveUniqueItems("an option is valid on its own prompt only, so the second attempt used a new one");
        AbilityMenu.ActsAtOnce(menu!).Should().BeFalse();
        AutoPass.ShouldPass(withSpellPending!, aliceWithSpellPending!, fullControl: false, new HashSet<string>())
            .Should().BeFalse("the window offers a turn-up: the client never passes it for her");
        withSpellPending!.Abilities.Should().NotContain(a => a.Kind != "Mana", "turning up is no ability (CR 116.2b)");
        cancellable!.CanCancel.Should().BeTrue("the payment of a special action can be taken back");
        aliceWithSpellPending!.Stack.Select(s => (s.Description, s.ControllerId)).Should().Equal([(Elves, (Guid?)bob.ViewerId)], "Bob's spell is pending");
        aliceAfter!.Stack.Select(s => s.Description).Should().Equal([Elves], "a special action uses no stack and cannot be responded to: Bob's spell is still the only object");
        afterTurnUp!.TurnUpOptions.Should().BeNullOrEmpty("it is face up now");
        alice.Log.Where(l => !l.IsMinor).Select(l => l.Text).Should().Contain($"{Hidden} is turned face up");

        // ── The other two seats ─────────────────────────────────────────────────────────────────────────────────
        // A manifested permanent is known to every seat that may not look at it by one public id (its face-down
        // object's); the card's own id is given to none of them until it is turned up (CR 708.8).
        var revealed = alice.View.TurnedUp.Should().ContainKey(bobKnows, "its controller gets both ids when it is turned up").WhoseValue;
        revealed.Should().NotBe(bobKnows);
        new[] { bobKnows, revealed }.Should().Contain(aliceKnows,
            "its controller knows it by the public id, or, since one card is one object (CR 708.8), by the card's own throughout");
        aliceAfter.You.Battlefield.Should().Contain(c => c.InstanceId == revealed && c.Name == Hidden && !c.IsFaceDown);
        caraKnows.Should().Be(bobKnows);
        foreach (var (name, model, tap, alias) in new[] { ("Bob", bob, taps[1], bobKnows), ("Cara", cara, taps[2], caraKnows) })
        {
            // Alice's next prompt is the boundary where the engine has published all three views.
            tap.Last!.Players.Single(p => p.Id == alice.ViewerId).Battlefield.Cards.Should()
                .Contain(c => c.InstanceId == revealed && c.Name == Hidden && !c.IsFaceDown, $"the engine has published {name}'s face-up snapshot");
            model.Pump();
            model.View.TurnedUp.Should().ContainKey(alias, $"{name} learns both ids when it is turned up (CR 708.8)").WhoseValue.Should().Be(revealed);
            model.View.Current(alias).Should().Be(revealed);
            model.View.Player(alice.ViewerId)!.Creatures.Should().Contain(c => c.InstanceId == revealed && c.Name == Hidden && !c.IsFaceDown);
            model.Log.Where(l => !l.IsMinor).Select(l => l.Text).Should().Contain($"{Hidden} is turned face up");

            // Nothing this seat ever received before the turn-up carried the card's name or id, the cancelled
            // attempt included.
            var before = tap.BeforeTurnUp();
            before.Should().NotBeEmpty();
            before.Where(json => json.Contains(Hidden, StringComparison.Ordinal))
                .Should().BeEmpty($"{name} was never told the name before the turn-up");
            before.Where(json => json.Contains(revealed.ToString(), StringComparison.OrdinalIgnoreCase))
                .Should().BeEmpty($"{name} was never given the card's id before the turn-up");
            before.Any(json => json.Contains(alias.ToString(), StringComparison.OrdinalIgnoreCase)).Should().BeTrue("it knew the alias");
            output.WriteLine($"{name}: {before.Count} items before the turn-up, none with the name or id");

            // The same stream, replayed into a fresh view model (a seat that missed events and resumed, or a log
            // opened again), shows nothing more and ends in the same place.
            var replayed = new MatchViewModel(new Replay(tap), CardInfoService.Shared);
            replayed.Pump();
            replayed.View.TurnedUp.Should().Equal(model.View.TurnedUp);
            replayed.View.Players.Should().BeEquivalentTo(model.View.Players);
            replayed.Log.Where(l => !l.IsMinor).Select(l => l.Text).Should().Equal(model.Log.Where(l => !l.IsMinor).Select(l => l.Text));
        }

        // Only the controller was ever offered a turn-up.
        PromptCounts().Should().Equal(opponentsBeforePayment!, "no opponent may respond to the turn-up");
        foreach (var other in opponents)
            other.Seen.OfType<PromptMessage>().Select(m => m.Prompt.LegalActions?.TurnFaceUpOptions)
                .Should().OnlyContain(o => o == null || o.Count == 0, "only the controller is offered a turn-up");
    }

    [Fact]
    public async Task CancelledHiddenProposal_LeavesNeitherOpponentANameIdOrArtKey()
    {
        // As in the engine's FaceDownDepartureInAGameTests: place a face-down proposal at priority.
        // This tests the real reversal projection, not an offer to cast a card with morph.
        Permanent secret = null!;
        var hooks = new SessionTestHooks(ConfigureFacade: f =>
        {
            PlacedGame.Place(f, 0, [(Hidden, ZoneType.Hand), ("Forest", ZoneType.Battlefield), ("Forest", ZoneType.Battlefield)]);
            secret = (Permanent)f.SeatsAsSetUp[0].Zones.Hand.GetCards().Single();
        }, DeckCards: new Dictionary<int, IReadOnlyList<string>>
        {
            [0] = [Hidden, "Forest", "Forest", .. Enumerable.Repeat("Plains", 57)],
            [1] = Enumerable.Repeat("Mountain", 60).ToList(),
            [2] = Enumerable.Repeat("Island", 60).ToList(),
        });
        await using var host = GameHost.Start(new GameHostOptions(
            [new SeatOptions("Alice", "Burn"), new SeatOptions("Bob", "Burn"), new SeatOptions("Cara", "Burn")],
            Seed: 7, MaxTurns: 2, FirstSeat: 0), hooks);
        var taps = Enumerable.Range(0, 3).Select(i => new Tap(host.SessionFor(i))).ToArray();
        var models = taps.Select(t => new MatchViewModel(t, CardInfoService.Shared)).ToArray();
        var passive = new SimplePromptAnswerer(AnswerPolicy.Passive);
        var proposed = false;
        var cancelled = false;
        var stop = DateTime.UtcNow + Deadline;
        while (DateTime.UtcNow < stop)
        {
            foreach (var model in models) model.Pump();
            if (cancelled && models[0].CurrentPrompt is PriorityPrompt) break;
            for (var seat = 0; seat < models.Length; seat++)
            {
                var model = models[seat];
                model.Ended.Should().BeNull();
                if (model.CurrentPrompt is not { } prompt) continue;
                GameCommand command;
                if (seat == 0 && !proposed && prompt is PriorityPrompt p && p.CastableCardIds.Contains(secret.InstanceId))
                {
                    secret.MarkFaceDown();
                    proposed = true;
                    command = Intents.Cast(secret.InstanceId, p.OptionsFor(secret.InstanceId).FirstOrDefault()?.Id);
                }
                else if (seat == 0 && proposed && prompt is PayManaPrompt { CanCancel: true })
                {
                    foreach (var other in models.Skip(1))
                    {
                        var item = other.View.Stack.Should().ContainSingle().Which;
                        CardFace.ForStackItem(item, CardInfoService.Shared).ImageName.Should().BeNull();
                    }
                    cancelled = true;
                    command = Intents.CancelCast();
                }
                else command = passive.Answer(prompt.Raw, taps[seat].GetState()!);
                await Accepts(model, command, prompt);
            }
            await Task.Delay(5);
        }
        cancelled.Should().BeTrue();
        secret.Zone.Should().Be(ZoneType.Hand);
        foreach (var tap in taps.Skip(1))
        {
            var replay = new MatchViewModel(new Replay(tap), CardInfoService.Shared);
            replay.Pump();
            replay.View.Stack.Should().BeEmpty();
            replay.View.TurnedUp.Should().BeEmpty();
            replay.Log.Should().ContainSingle(l => l.IsMinor && l.Text.Contains("cancelled cast", StringComparison.Ordinal));
            replay.Log.Should().NotContain(l => l.Text.Contains(Hidden, StringComparison.Ordinal));
            tap.Recorded.Should().NotContain(s => s.Contains(Hidden, StringComparison.Ordinal)
                || s.Contains(secret.InstanceId.ToString(), StringComparison.OrdinalIgnoreCase));
        }
    }

    private static CardView OtherSeatsFaceDown(MatchViewModel viewer, MatchViewModel owner)
    {
        // Alice is at priority. The same prompt boundary published the viewer's masked snapshot.
        viewer.Pump();
        var card = viewer.View.Player(owner.ViewerId)!.Battlefield.Should().ContainSingle(c => c.IsFaceDown).Which;
        card.Name.Should().Be("Face-down permanent");
        card.FaceDownCard.Should().BeNull("an opponent is never given what it is (CR 708.2)");
        var back = CardFace.From(card, CardInfoService.Shared);
        back.ImageName.Should().BeNull();
        back.Peek.Should().BeNull();
        card.Power.Should().Be(2);
        card.Toughness.Should().Be(2);
        return card;
    }

    private static async Task Accepts(MatchViewModel model, GameCommand command, PromptModel prompt)
    {
        await model.Submit(command, prompt);
        for (var i = 0; i < 200 && model.IsSubmitting; i++)
        {
            model.Pump();
            await Task.Delay(5);
        }
        model.LastRejection.Should().BeNull($"{command.GetType().Name} was answered with what the prompt offered");
    }

    /// <summary>A session that keeps, as JSON, everything its seat was given: every message and every snapshot.</summary>
    private sealed class Tap(IGameSession inner) : IGameSession
    {
        private enum Kind { Event, Prompt, State }

        private readonly object _lock = new();
        private readonly List<(Kind Kind, long Seq, int Order, string Json)> _items = [];

        public List<SessionMessage> Seen { get; } = [];
        public IEnumerable<string> Recorded => _items.Select(i => i.Json);

        public Guid ViewerId => inner.ViewerId;

        public GameStateDto? GetState()
        {
            var state = inner.GetState();
            if (state != null)
                lock (_lock)
                    _items.Add((Kind.State, state.Seq, Seen.Count, JsonSerializer.Serialize(state)));
            return state;
        }

        public bool TryDequeue(out SessionMessage message)
        {
            if (!inner.TryDequeue(out message!)) return false;
            lock (_lock)
            {
                var kind = message is EventMessage ? Kind.Event : Kind.Prompt;
                var seq = message is EventMessage e ? e.Event.Seq : 0;
                _items.Add((kind, seq, Seen.Count, JsonSerializer.Serialize(message, message.GetType())));
                Seen.Add(message);
            }
            return true;
        }

        /// <summary>Everything this seat was given before the turn-up: events and snapshots up to its sequence
        /// number (a snapshot carries the last event folded into it), prompts and anything else up to the moment
        /// its event reached the seat.</summary>
        public IReadOnlyList<string> BeforeTurnUp()
        {
            lock (_lock)
            {
                var at = Seen.FindIndex(m => m is EventMessage { Event.Type: "PermanentTurnedFaceUp" });
                var turnUp = ((EventMessage)Seen[at]).Event.Seq;
                return _items.Where(i => i.Kind == Kind.Prompt ? i.Order < at : i.Seq < turnUp).Select(i => i.Json).ToList();
            }
        }

        public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default) => inner.SubmitAsync(command, ct);

        public Task ConcedeAsync() => inner.ConcedeAsync();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>The messages in order, each event flagged as a replay.</summary>
        public IReadOnlyList<SessionMessage> Messages()
        {
            lock (_lock) return Seen.Select(m => m is EventMessage e ? e with { IsReplay = true } : m).ToList();
        }

        public GameStateDto? Last => inner.GetState();
    }

    /// <summary>What a seat that was shown the whole game again from its recorded messages would read.</summary>
    private sealed class Replay(Tap tap) : IGameSession
    {
        private readonly ConcurrentQueue<SessionMessage> _queue = new(tap.Messages().Where(m => m is not PromptMessage));

        public Guid ViewerId => tap.ViewerId;

        public GameStateDto? GetState() => tap.Last;

        public bool TryDequeue(out SessionMessage message) => _queue.TryDequeue(out message!);

        public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default) =>
            Task.FromResult(SubmitResult.Rejected("a replay takes no command"));

        public Task ConcedeAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
