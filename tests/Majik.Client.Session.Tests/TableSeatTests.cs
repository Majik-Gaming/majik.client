using Majik.Bot;
using Majik.Client.Session.Online;
using Majik.Client.Session.Scripting;
using Majik.Client.Session.Tests.Online;
using Xunit.Abstractions;

namespace Majik.Client.Session.Tests;

/// <summary>#188: the session layer seats a list of 2 to 5, and a Commander game against bots
/// starts through it. Real engine games.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class TableSeatTests(ITestOutputHelper output)
{
    private static MatchFormat Commander => MatchFormat.Commander;

    private static string[] BotDecks(int bots) =>
        Enumerable.Range(0, bots).Select(i => BuiltInDecks.CommanderNames[i % BuiltInDecks.CommanderNames.Count]).ToArray();

    private static LocalGameOptions Table(int seats, int seed = 1, int? first = null, int maxTurns = 200) =>
        new("Tester", BuiltInDecks.CommanderNames[0], BotDecks(seats - 1), seed, MaxTurns: maxTurns, FirstSeat: first)
        {
            Format = Commander,
        };

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ACommanderGame_SeatsEveryPlayer_WithTheirCommander(int seats)
    {
        var options = Table(seats);
        await using var session = LocalGameSession.Start(options);
        new SessionProbe(session).NextPrompt();
        var state = session.GetState()!;

        state.Format.Should().Be("Commander");
        state.LethalCommanderDamage.Should().Be(21); // CR 903.10a
        state.Players.Should().HaveCount(seats);
        var decks = options.OtherDecks.Prepend(options.PlayerDeck).ToList();
        for (var seat = 0; seat < seats; seat++)
        {
            var player = state.Players.Single(p => p.Id == session.Host.PlayerId(seat));
            player.Life.Should().Be(40); // CR 903.7
            var commanders = BuiltInDecks.GetCommanderNames(decks[seat]);
            player.Commanders!.Select(c => c.Name).Should().Equal(commanders);
            player.Command!.Cards.Select(c => c.Name).Should().Equal(commanders); // CR 903.6
            session.Host.BotOn(seat).Should().Match(b => (b == null) == (seat == 0));
        }
        state.Players.Select(p => p.Name).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(5, 4)]
    public async Task ATable_PlaysARound_StartingWithTheChosenSeat(int seats, int first)
    {
        await using var session = LocalGameSession.Start(Table(seats, first: first, maxTurns: seats + 3));
        var probe = new SessionProbe(session);
        var answerer = new SimplePromptAnswerer();
        var checkedTurns = new HashSet<int>();
        while (probe.WaitFor<SessionMessage>(m => m is PromptMessage or EndedMessage) is var message)
        {
            if (message is EndedMessage ended)
            {
                ended.Outcome.Should().NotBe(GameOutcome.Faulted, ended.FaultText);
                break;
            }
            var prompt = ((PromptMessage)message).Prompt;
            var state = session.GetState()!;
            if (state.TurnNumber >= 1 && !prompt.ExpectedKinds.Any(k => k.Contains("Mulligan", StringComparison.Ordinal)))
            {
                // Turns go round the table from the first player (CR 103.1, 101.4).
                state.ActivePlayerId.Should().Be(session.Host.PlayerId((first + state.TurnNumber - 1) % seats),
                    $"turn {state.TurnNumber}");
                checkedTurns.Add(state.TurnNumber);
            }
            await session.SubmitAsync(answerer.Answer(prompt, state));
        }
        output.WriteLine($"{seats} seats: turns seen {string.Join(", ", checkedTurns.Order())}");
        checkedTurns.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Conceding_LosesTheGame_AtAnyTable(int seats)
    {
        await using var session = LocalGameSession.Start(Table(seats));
        var probe = new SessionProbe(session);
        probe.NextPrompt();

        await session.ConcedeAsync();

        var ended = probe.WaitFor<EndedMessage>();
        ended.Outcome.Should().Be(GameOutcome.Lost, ended.FaultText); // CR 104.3a
        if (seats > 2) ended.WinnerId.Should().BeNull("the others were still in");
        else ended.WinnerId.Should().Be(session.Host.PlayerId(1));
    }

    [Fact]
    public void WithNobodyChosen_TheSeedDraws_AsTheEngineDoesForTwo()
    {
        for (var seed = 1; seed <= 100; seed++)
            GameHost.StartingSlot(null, seed).Should().Be(BotSeat.FirstPlayerSlot(seed), $"seed {seed}");
        Enumerable.Range(1, 100).Select(seed => GameHost.StartingSlot(null, seed, 4)).Distinct()
            .Should().BeEquivalentTo([0, 1, 2, 3], "every seat of a table can be drawn");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void ATableOutsideTheEnginesLimits_StartsNoGame(int seats)
    {
        var list = Enumerable.Range(0, seats)
            .Select(i => new SeatOptions($"P{i}", BuiltInDecks.CommanderNames[0], SeatController.Bot)).ToList();
        FluentActions.Invoking(() => GameHost.Start(new GameHostOptions(list, 1) { Format = Commander }))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AFirstSeatTheTableDoesNotHave_IsRefused() =>
        FluentActions.Invoking(() => LocalGameSession.Start(Table(3, first: 3))).Should().Throw<ArgumentException>();

    [Fact]
    public void TheCommanderLists_AreTheOnesOffered_AndLegalInCommander()
    {
        BuiltInDecks.CommanderNames.Should().NotBeEmpty();
        BuiltInDecks.Availabilities(Commander).Select(d => d.Deck).Should().Equal(BuiltInDecks.AllCommanderNames);
        BuiltInDecks.Availabilities(MatchFormat.Modern).Select(d => d.Deck).Should().Equal(BuiltInDecks.AllNames);
        foreach (var deck in BuiltInDecks.CommanderNames)
        {
            DeckLegality.OfBuiltIn(deck, Commander).Should().BeEmpty(deck);
            BuiltInDecks.GetCardNames(deck).Should().HaveCount(100, deck); // CR 903.5a
            BuiltInDecks.GetCardNames(deck).Should().Contain(BuiltInDecks.GetCommanderNames(deck));
        }
    }

    [Fact]
    public void ASixtyCardDeck_StartsNoCommanderGame()
    {
        var options = new LocalGameOptions("Tester", "Burn", BuiltInDecks.CommanderNames[0], 1) { Format = Commander };
        FluentActions.Invoking(() => LocalGameSession.Start(options)).Should().Throw<IllegalDeckException>();
    }

    [Fact]
    public void Commander_CannotBeHostedOnline_Yet()
    {
        MatchFormat.Online.Should().NotContain(Commander);
        FluentActions.Invoking(() => TestHost.Listen(new HostSettings("Host", "Burn", Seed: 1) { Format = Commander }))
            .Should().Throw<NotSupportedException>().WithMessage("Commander games can't be played online yet.");
    }

    /// <summary>An imported list (#186) takes its commander into the game (#188).</summary>
    [Fact]
    public async Task AnImportedCommanderDeck_IsDealt_WithItsCommanderInTheCommandZone()
    {
        const string isamaru = "Isamaru, Hound of Konda";
        var deck = DeckImport.Check($"Commander\n1 {isamaru}\n\nDeck\n99 Plains", seats: 3).Deck!;
        var options = LocalGameOptions.With(deck, "Tester", BotDecks(2), seed: 1) with { Format = Commander };

        await using var session = LocalGameSession.Start(options);
        new SessionProbe(session).NextPrompt();

        var you = session.GetState()!.Players.Single(p => p.Id == session.Host.PlayerId(0));
        you.Command!.Cards.Select(c => c.Name).Should().Equal(isamaru); // CR 903.6
        you.Commanders!.Select(c => c.Name).Should().Equal(isamaru);

        // The same list is no Modern deck: the engine refuses a marked commander there.
        FluentActions.Invoking(() => LocalGameSession.Start(options with { Format = MatchFormat.Modern }))
            .Should().Throw<IllegalDeckException>();
    }
}
