using System.Diagnostics;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Client.Session.Tests.Online;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>
/// CR 601.2g-h in real games through the session: the engine asks which floating mana pays when
/// the choice changes how much of it came from a Treasure, the picker's own model answers, and the
/// spell records what was spent. The position is <see cref="FloatingManaPosition"/>.
/// </summary>
[Collection(EngineSessionCollection.Name)]
public sealed class FloatingManaInAGameTests
{
    private const string Bears = FloatingManaPosition.Spell;
    private const string Forest = FloatingManaPosition.Land;
    private const string Treasure = "Treasure";

    /// <summary>One seat at the table: its prompts, and what the match screen would be given.</summary>
    private sealed class Player(IGameSession session)
    {
        private readonly SimplePromptAnswerer _passive = new(AnswerPolicy.Passive);

        public IGameSession Session => session;
        public PromptModel Prompt { get; private set; } = null!;
        private bool _answered;
        public GameStateDto State => session.GetState()!;
        public MatchView View => MatchViewBuilder.Build(State, Prompt.Raw.PlayerId, Prompt);
        public PlayerDto Me => State.Players.Single(p => p.Id == Prompt.Raw.PlayerId);
        public ManaPoolDto Pool => Me.Mana;

        public async Task<PromptModel> NextAsync()
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < SessionProbe.DefaultTimeout)
            {
                if (!session.TryDequeue(out var message))
                {
                    await Task.Delay(2);
                    continue;
                }
                if (message is EndedMessage ended)
                    throw new InvalidOperationException($"The game ended: {ended.FaultText ?? ended.Outcome.ToString()}");
                if (message is PromptMessage pending)
                {
                    _answered = false;
                    return Prompt = PromptClassifier.Classify(pending.Prompt);
                }
            }
            throw new TimeoutException("No prompt arrived.");
        }

        public async Task SubmitAsync(GameCommand command)
        {
            var result = await session.SubmitAsync(command);
            result.Accepted.Should().BeTrue($"{command.GetType().Name}: {result.RejectionReason}");
            _answered = true;
        }

        public GameCommand Passive() => _passive.Answer(Prompt.Raw, State);

        /// <summary>Answer what the test is not about until your main phase has priority.</summary>
        public async Task<PriorityPrompt> MainPhaseAsync()
        {
            while (true)
            {
                if (await NextAsync() is PriorityPrompt p && State.Phase!.Contains("Main", StringComparison.Ordinal)) return p;
                await SubmitAsync(Passive());
            }
        }

        // A predefined token is "Treasure Token" (CR 111.4); an older engine says "Treasure".
        public Guid OnField(string name) => View.You.Battlefield.First(c => (c.Name == name || c.Name == name + " Token") && !c.Tapped).InstanceId;

        /// <summary>Tap <paramref name="source"/> for <paramref name="colour"/>; the next priority prompt.</summary>
        public async Task FloatAsync(string source, string colour)
        {
            var priority = Prompt.Should().BeOfType<PriorityPrompt>().Subject;
            var id = OnField(source);
            var ability = priority.Abilities.First(a => a.Kind == "Mana" && a.PermanentInstanceId == id);
            await SubmitAsync(Intents.Activate(ability, colour));
            (await NextAsync()).Should().BeOfType<PriorityPrompt>();
        }

        public Task CastAsync(string name)
        {
            var id = View.You.Hand.Single(c => c.Name == name).InstanceId;
            var priority = (PriorityPrompt)Prompt;
            return SubmitAsync(Intents.Cast(id, priority.OptionsFor(id).FirstOrDefault()?.Id));
        }

        /// <summary>The next prompt, which must be the payment with a choice of floating mana.</summary>
        public async Task<FloatingManaPick> PickerAsync()
        {
            var prompt = (await NextAsync()).Should().BeOfType<PayManaPrompt>().Subject;
            prompt.FloatingChoice.Should().NotBeNull();
            PromptSurfaces.For(prompt).Should().Be(PromptSurface.ManaUnits);
            return new FloatingManaPick(prompt);
        }

        /// <summary>Pass priority until the stack is empty.</summary>
        public async Task ResolveAsync()
        {
            if (!_answered) await SubmitAsync(Passive());
            while (true)
            {
                var prompt = await NextAsync();
                if (prompt is PriorityPrompt && State.Stack.Count == 0) return;
                await SubmitAsync(Passive());
            }
        }
    }

    private static (LocalGameSession Session, Player You, Func<GameFacade> Facade) Start(Action<GameFacade>? configure = null,
        string[]? also = null)
    {
        GameFacade? facade = null;
        var options = new LocalGameOptions("You", "Burn", "Burn", 1, AutoPass: false, MaxTurns: 4, FirstSeat: Seat.Alice);
        var session = LocalGameSession.Start(options, FloatingManaPosition.Hooks(Seat.Alice, f =>
        {
            facade = f;
            configure?.Invoke(f);
        }, also));
        return (session, new Player(session.HumanSeat), () => facade!);
    }

    private static Creature OnTable(GameFacade facade, string name, int seat = Seat.Alice) =>
        facade.SeatsAsSetUp[seat].Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.Name == name);

    private static async Task<FloatingManaPick> FloatAndCast(Player you, string treasureColour)
    {
        await you.MainPhaseAsync();
        await you.FloatAsync(Treasure, treasureColour);
        await you.FloatAsync(Forest, "G");
        await you.FloatAsync(Forest, "G");
        await you.CastAsync(Bears);
        return await you.PickerAsync();
    }

    private static int Row(FloatingManaPick pick, string name) =>
        pick.Rows.Select((r, i) => (r, i)).Single(x => x.r.Name == name).i;

    // C7, CR 601.2h: red Treasure mana and two green. Which one is left over is the player's.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RedTreasureMana_SpendingItOrNot_LeavesTheOtherColour(bool spendTreasure)
    {
        var (session, you, facade) = Start();
        await using var _ = session;
        var pick = await FloatAndCast(you, "R");
        var red = Row(pick, "Red mana from a Treasure");
        if (spendTreasure && pick.Spent(red) == 0) pick.Plus(red).Should().BeTrue();
        if (!spendTreasure && pick.Spent(red) > 0) pick.Minus(red).Should().BeTrue();

        await you.SubmitAsync(pick.Command());
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();

        (you.Pool.Red, you.Pool.Green).Should().Be(spendTreasure ? (0, 1) : (1, 0));
        await you.ResolveAsync();
        OnTable(facade(), Bears).ManaSpent.Treasure.Should().Be(spendTreasure ? 1 : 0);
    }

    // C8, CR 106.3: the pool that is left looks the same, the spell does not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GreenTreasureMana_TheSameColourIsLeft_ButTheSpellRemembers(bool spendTreasure)
    {
        var (session, you, facade) = Start();
        await using var _ = session;
        var pick = await FloatAndCast(you, "G");
        var row = Row(pick, "Green mana from a Treasure");
        if (spendTreasure && pick.Spent(row) == 0) pick.Plus(row).Should().BeTrue();
        if (!spendTreasure && pick.Spent(row) > 0) pick.Minus(row).Should().BeTrue();

        await you.SubmitAsync(pick.Command());
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();

        you.Pool.Green.Should().Be(1);
        await you.ResolveAsync();
        OnTable(facade(), Bears).ManaSpent.Treasure.Should().Be(spendTreasure ? 1 : 0);
    }

    // The empty command pays what auto-pay pays: the engine's proposal.
    [Fact]
    public async Task ThePickAsItOpens_IsTheEnginesProposal()
    {
        var (session, you, _) = Start();
        await using var __ = session;
        var pick = await FloatAndCast(you, "R");
        var payment = you.Prompt.Raw.ManaPayment!;

        pick.Assignments.Should().BeEquivalentTo(payment.Proposal!.Assignments);
        pick.Command().Should().BeEquivalentTo(new ChooseManaCommand([]));
        you.View.You.Battlefield.Should().OnlyContain(c => c.Highlight == CardHighlight.None, "no permanent can be picked");
        await you.SubmitAsync(pick.Command());
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();
    }

    // C9, CR 107.3: the chosen units pay X too.
    [Fact]
    public async Task AnXSpell_IsPaidWithTheChosenUnits()
    {
        var (session, you, facade) = Start(f =>
        {
            var player = f.SeatsAsSetUp[Seat.Alice];
            foreach (var (name, zone) in new[] { (Forest, ZoneType.Battlefield), ("Hurricane", ZoneType.Hand) })
                f.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), zone);
        }, also: ["Hurricane", Forest]);
        await using var _ = session;
        await you.MainPhaseAsync();
        await you.FloatAsync(Treasure, "G");
        await you.FloatAsync(Forest, "G");
        await you.FloatAsync(Forest, "G");
        await you.FloatAsync(Forest, "G");
        await you.CastAsync("Hurricane");
        (await you.NextAsync()).Should().BeOfType<ChooseXPrompt>();
        await you.SubmitAsync(Intents.ChooseX(2));
        var pick = await you.PickerAsync();
        var treasure = Row(pick, "Green mana from a Treasure");
        pick.CostLine.Should().Be("Cost {2}{G}");
        if (pick.Spent(treasure) == 0) pick.Plus(treasure).Should().BeTrue();

        await you.SubmitAsync(pick.Command());
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();

        you.Pool.Green.Should().Be(1);
        you.State.Stack.Should().ContainSingle();
        facade().SeatsAsSetUp[Seat.Alice].ManaPool.Units.Should().ContainSingle().Which.Treasure.Should().BeFalse();
    }

    // C9, CR 903.8: the commander tax is part of the cost the chosen units pay.
    [Fact]
    public async Task CommanderTax_IsPaidWithTheChosenUnits()
    {
        const string commander = "Isamaru, Hound of Konda";
        const string removal = "Swords to Plowshares";
        var read = DeckImport.Check($"Commander\n1 {commander}\n\nDeck\n1 {removal}\n98 Plains\n", MatchFormat.Commander);
        var options = LocalGameOptions.With(read.Deck!, "You", BuiltInDecks.AllCommanderNames[0], 1)
            with { Format = MatchFormat.Commander, FirstSeat = 0, AutoPass = false };
        GameFacade? facade = null;
        var hooks = new SessionTestHooks(
            ConfigureFacade: f =>
            {
                facade = f;
                var player = f.SeatsAsSetUp[0];
                void Put(string name, ZoneType zone) =>
                    f.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), zone);
                for (var i = 0; i < 5; i++) Put("Plains", ZoneType.Battlefield);
                Put(removal, ZoneType.Hand);
                var token = TokenFactory.CreateTreasure(player);
                if (token.Zone != ZoneType.Battlefield) f.Place(player, token, ZoneType.Battlefield);
            },
            DeckCards: new Dictionary<int, IReadOnlyList<string>> { [1] = [CommanderPosition.BotCommander, .. Enumerable.Repeat("Plains", 99)] },
            DeckCommanders: new Dictionary<int, string> { [1] = CommanderPosition.BotCommander });
        await using var session = LocalGameSession.Start(options, hooks);
        var you = new Player(session.HumanSeat);

        await CastCommander();
        await you.SubmitAsync(Intents.AutoPayMana());
        await you.ResolveAsync();
        var hound = you.OnField(commander);
        await you.CastAsync(removal);
        (await you.NextAsync()).Should().BeOfType<TargetsPrompt>();
        await you.SubmitAsync(Intents.Targets([hound]));
        while (await you.NextAsync() is not YesNoPrompt)
            await you.SubmitAsync(you.Prompt is PayManaPrompt ? Intents.AutoPayMana() : you.Passive());
        await you.SubmitAsync(Intents.YesNo(true)); // back to the command zone (CR 903.9a)
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();

        await you.FloatAsync(Treasure, "W");
        for (var i = 0; i < 3; i++) await you.FloatAsync("Plains", "W");
        await CommanderFromTheZone();
        var pick = await you.PickerAsync();
        pick.CostLine.Should().Be("Cost {2}{W}");
        var treasure = Row(pick, "White mana from a Treasure");
        if (pick.Spent(treasure) == 0) pick.Plus(treasure).Should().BeTrue();
        await you.SubmitAsync(pick.Command());
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();
        await you.ResolveAsync();

        OnTable(facade!, commander, 0).ManaSpent.Treasure.Should().Be(1);

        async Task CastCommander()
        {
            await you.MainPhaseAsync();
            await CommanderFromTheZone();
            (await you.NextAsync()).Should().BeOfType<PayManaPrompt>().Which.FloatingChoice.Should().BeNull();
        }

        Task CommanderFromTheZone()
        {
            var priority = (PriorityPrompt)you.Prompt;
            var id = priority.CastableFrom("Command").Single();
            return you.SubmitAsync(Intents.Cast(id, priority.OptionsFor(id).FirstOrDefault()?.Id));
        }
    }

    // C10, CR 732.1: cancelling leaves the card in hand and every unit floating.
    [Fact]
    public async Task Cancel_KeepsTheCardAndAllTheMana()
    {
        var (session, you, _) = Start();
        await using var __ = session;
        await FloatAndCast(you, "R");

        await you.SubmitAsync(Intents.CancelCast());
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();

        you.View.You.Hand.Select(c => c.Name).Should().Contain(Bears);
        (you.Pool.Red, you.Pool.Green).Should().Be((1, 2));
    }

    // C11, CR 601.2h: a unit twice or a key the prompt never named is refused; the prompt stays.
    [Fact]
    public async Task AUnitNamedTwiceOrUnknown_IsRefused_AndALegalAnswerStillWorks()
    {
        var (session, you, _) = Start();
        await using var __ = session;
        var pick = await FloatAndCast(you, "R");
        var key = pick.Rows[Row(pick, "Red mana from a Treasure")].Keys[0];

        foreach (var plan in new[]
                 {
                     new[] { new UnitAssignmentDto(key, "{G}"), new UnitAssignmentDto(key, "{1}") },
                     [new UnitAssignmentDto(key, "{1}"), new UnitAssignmentDto("u99", "{G}")],
                 })
        {
            var refused = await session.HumanSeat.SubmitAsync(Intents.PayFloating(plan));
            refused.Accepted.Should().BeFalse();
            refused.RejectionReason.Should().NotBeNullOrWhiteSpace();
        }

        await you.SubmitAsync(pick.Command());
        (await you.NextAsync()).Should().BeOfType<PriorityPrompt>();
        you.State.Stack.Should().ContainSingle();
    }

    // C12, CR 800.4a: another player leaves while the picker is open.
    [Fact]
    public async Task ThreeSeats_AnotherPlayerConcedesWhileThePickerIsOpen_TheChoiceStillWorks()
    {
        GameFacade? facade = null;
        var table = new GameHostOptions(
            [new SeatOptions("Ann", "Burn"), new SeatOptions("Ben", "Burn"), new SeatOptions("Bot", "Burn", SeatController.Bot)],
            Seed: 1, FirstSeat: Seat.Alice, AutoPass: false, MaxTurns: 3);
        await using var host = GameHost.Start(table, FloatingManaPosition.Hooks(Seat.Alice, f => facade = f));
        var bob = host.SessionFor(Seat.Bob);
        var passing = TwoSeatGame.PlaySeatAsync(bob, new SimplePromptAnswerer(AnswerPolicy.Passive));
        var you = new Player(host.SessionFor(Seat.Alice));
        await FloatAndCast(you, "R");

        await bob.ConcedeAsync();
        // The departure is applied at a state check, which asks the open payment again: a new prompt,
        // so a new window on the engine's proposal.
        var again = await you.PickerAsync();
        var left = Row(again, "Red mana from a Treasure");
        if (again.Spent(left) == 0) again.Plus(left).Should().BeTrue();
        await you.SubmitAsync(again.Command());
        await you.ResolveAsync();

        OnTable(facade!, Bears).ManaSpent.Treasure.Should().Be(1);
        await passing;
    }

    // C13: online, the guest gets the field and its plan is accepted by the host.
    [Fact]
    public async Task Online_TheGuestGetsTheChoice_AndItsPlanIsAccepted()
    {
        GameFacade? facade = null;
        var table = new GameHostOptions([new SeatOptions("Alice", "Burn"), new SeatOptions("Bob", "Burn")],
            Seed: 1, FirstSeat: Seat.Bob, AutoPass: false, MaxTurns: 3) { Online = true };
        await using var host = GameHost.Start(table, FloatingManaPosition.Hooks(Seat.Bob, f => facade = f));
        var (forwarder, guest, _) = TwoSeatGame.Remote(host, TimeProvider.System);
        await using var relay = forwarder;
        await using var session = guest;
        var alice = TwoSeatGame.PlaySeatAsync(host.SessionFor(Seat.Alice), new SimplePromptAnswerer(AnswerPolicy.Passive));
        var you = new Player(guest);
        var pick = await FloatAndCast(you, "R");
        var red = Row(pick, "Red mana from a Treasure");
        var proposed = pick.Spent(red);
        (proposed == 0 ? pick.Plus(red) : pick.Minus(red)).Should().BeTrue();
        pick.Command().Should().BeOfType<ChooseManaCommand>().Which.Plan.Should().NotBeNull("it differs from the proposal");

        await you.SubmitAsync(pick.Command());
        await you.ResolveAsync();

        OnTable(facade!, Bears, Seat.Bob).ManaSpent.Treasure.Should().Be(1 - proposed);
        await guest.ConcedeAsync();
        await alice;
    }
}
