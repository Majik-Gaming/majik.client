using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Session;
using static Majik.Client.Presentation.Tests.Fixtures;

namespace Majik.Client.Presentation.Tests;

/// <summary>The game-over recap comes only from event payloads and the final board: the final
/// blow names the damage event's source, never a guessed card; non-damage endings say what
/// happened instead.</summary>
public class GameRecapTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();
    private static readonly Majik.Core.Api.Dtos.ZoneDto Library = Zone(Hidden(), Hidden(), Hidden());

    private readonly FakeSession _session = new(Me);
    private readonly MatchViewModel _vm;

    public GameRecapTests()
    {
        _session.State = State(Me, Player(Me, "You", library: Library), Player(Bot, "Bot — Burn", library: Library));
        _vm = new MatchViewModel(_session, CardInfoService.Shared);
    }

    private void Board(int myLife, int botLife, bool myLibrary = true, bool botLibrary = true, int turn = 7) =>
        _session.State = State(Me, Player(Me, "You", myLife, library: myLibrary ? Library : Zone()),
            Player(Bot, "Bot — Burn", botLife, library: botLibrary ? Library : Zone()), turn: turn);

    private void Damage(Guid target, int amount, string source, string type = "Combat")
    {
        _session.Event("CombatDamageDealtEvent", new { sourceInstanceId = Guid.NewGuid(), targetInstanceId = target, targetIsPlayer = true, amount, damageType = type, sourceName = source });
    }

    private void Life(Guid player, int previous, int current) =>
        _session.Event("LifeChangedEvent", new { playerId = player, previous, current });

    private GameRecap End(GameOutcome outcome, int maxTurns = 200)
    {
        _session.End(outcome, outcome == GameOutcome.Won ? Me : outcome == GameOutcome.Lost ? Bot : null);
        _vm.Pump();
        return _vm.Recap(maxTurns)!;
    }

    [Fact]
    public void Victory_ByCombatDamage_NamesTheLastAttacker()
    {
        Damage(Bot, 3, "Goblin Guide");
        Life(Bot, 7, 4);
        Damage(Bot, 4, "Monastery Swiftspear");
        Life(Bot, 4, 0);
        Board(12, 0);

        var r = End(GameOutcome.Won);

        r.Ending.Should().Be(EndingKind.Damage);
        r.FinalBlow!.SourceName.Should().Be("Monastery Swiftspear");
        r.Line.Should().Be("Monastery Swiftspear attacked for 4.");
        r.BiggestHit!.Amount.Should().Be(4);
        r.DamageDealt.Should().Be(7);
    }

    [Fact]
    public void Defeat_ByASpell_SaysDealt_AndCountsDamageTaken()
    {
        Damage(Me, 3, "Lightning Bolt", "Spell");
        Life(Me, 3, 0);
        Board(0, 15);

        var r = End(GameOutcome.Lost);

        r.Line.Should().Be("Lightning Bolt dealt 3 damage.");
        r.FinalBlow!.IsCombat.Should().BeFalse();
        r.DamageTaken.Should().Be(3);
        r.DamageDealt.Should().Be(0);
        r.BiggestHit.Should().BeNull("nothing hit the bot");
    }

    [Fact]
    public void LifeLossAfterTheLastDamage_IsNotAFinalBlow()
    {
        Damage(Me, 2, "Goblin Guide");
        Life(Me, 4, 2);
        _session.Event("LifePaidEvent", new { playerId = Me, amount = 2 });
        Life(Me, 2, 0);
        Board(0, 20);

        var r = End(GameOutcome.Lost);

        r.Ending.Should().Be(EndingKind.LifeLoss);
        r.FinalBlow.Should().BeNull("a card is shown only for damage");
    }

    [Fact]
    public void DamageWithoutASourceName_ShowsNoCard()
    {
        _session.Event("AbilityDamageDealtEvent", new { sourceInstanceId = Guid.NewGuid(), targetInstanceId = Bot, targetIsPlayer = true, amount = 2, damageType = "Ability" });
        Life(Bot, 2, 0);
        Board(20, 0);

        var r = End(GameOutcome.Won);

        r.Ending.Should().Be(EndingKind.Damage);
        r.FinalBlow.Should().BeNull();
        r.Line.Should().Contain("unknown source");
    }

    [Fact]
    public void Conceding_SaysSo_EvenWithDamageInTheLog()
    {
        Damage(Me, 5, "Goblin Guide");
        Board(15, 20);
        _ = _vm.Concede();

        var r = End(GameOutcome.Lost);

        r.Ending.Should().Be(EndingKind.Conceded);
        r.Line.Should().Be("You conceded.");
        r.FinalBlow.Should().BeNull();
    }

    [Fact]
    public void EmptyLibrary_IsDecking()
    {
        Board(20, 6, botLibrary: false);
        End(GameOutcome.Won).Should().Match<GameRecap>(r => r.Ending == EndingKind.Decked && r.Line == "Bot had to draw from an empty library.");
    }

    [Fact]
    public void TenPoisonCounters_IsPoison()
    {
        _session.Event("CounterAddedEvent", new { targetInstanceId = Me, counterType = "Poison", amount = 6 });
        _session.Event("CounterAddedEvent", new { targetInstanceId = Me, counterType = "Poison", amount = 4 });
        Board(9, 20);
        End(GameOutcome.Lost).Ending.Should().Be(EndingKind.Poison);
    }

    [Fact]
    public void NothingExplainsTheLoss_IsAnEffect_NeverAGuess()
    {
        Damage(Bot, 3, "Goblin Guide");
        Board(20, 17);
        var r = End(GameOutcome.Won);
        r.Ending.Should().Be(EndingKind.Other);
        r.FinalBlow.Should().BeNull();
    }

    [Fact]
    public void Draws_SayWhy()
    {
        Board(5, 5, turn: 200);
        End(GameOutcome.Draw, maxTurns: 200).Line.Should().Be("The game reached the 200-turn limit.");
    }

    [Fact]
    public void Counts_SpellsAndDrawsAreTheViewers_DrawsAfterTheOpeningHand()
    {
        _session.Event("CardDrawnEvent", new { playerId = Me, cardId = Guid.NewGuid(), cardName = "Mountain" }); // opening hand
        _session.Event("TurnStartedEvent", new { playerId = Me, turn = 1 });
        _session.Event("CardDrawnEvent", new { playerId = Me, cardId = Guid.NewGuid(), cardName = "Mountain" });
        _session.Event("CardDrawnEvent", new { playerId = Bot, hidden = true });
        _session.Event("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Me, kind = "Spell", description = "Lightning Bolt", cardName = "Lightning Bolt" });
        _session.Event("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Lava Spike", cardName = "Lava Spike" });
        _session.Event("TurnStartedEvent", new { playerId = Bot, turn = 9 });
        Board(20, 6, turn: 9);

        var r = End(GameOutcome.Won);

        (r.SpellsCast, r.CardsDrawn, r.Turns).Should().Be((1, 1, 9));
    }

    // The engine may announce all the damage of a step, then one life change for each player: the
    // tests below name the losses in that order.
    private void Priority() => _session.Event("PriorityReceivedEvent", new { playerId = Me });

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DamageToBothPlayers_ThenBothLosses_NamesTheLosersAttacker(bool botLoses, bool botsLossFirst)
    {
        Damage(Me, 2, "Goblin Guide");
        Damage(Bot, 4, "Monastery Swiftspear");
        var (mine, bots) = botLoses ? (5, 0) : (0, 5);
        if (botsLossFirst) Life(Bot, bots + 4, bots);
        Life(Me, mine + 2, mine);
        if (!botsLossFirst) Life(Bot, bots + 4, bots);
        Board(mine, bots);

        var r = End(botLoses ? GameOutcome.Won : GameOutcome.Lost);

        r.Ending.Should().Be(EndingKind.Damage);
        r.FinalBlow!.SourceName.Should().Be(botLoses ? "Monastery Swiftspear" : "Goblin Guide");
    }

    [Fact]
    public void TwoHits_ThenOneLossOfTheTotal_NamesTheLastHit_AndLogsOneLifeLine()
    {
        Damage(Bot, 3, "Goblin Guide");
        Damage(Bot, 4, "Monastery Swiftspear");
        Life(Bot, 7, 0);
        Board(20, 0);

        var r = End(GameOutcome.Won);

        r.Ending.Should().Be(EndingKind.Damage);
        r.Line.Should().Be("Monastery Swiftspear attacked for 4.");
        r.DamageDealt.Should().Be(7);
        r.BiggestHit!.Amount.Should().Be(4);
        _vm.Log.Select(l => l.Text).Where(t => t.Contains("damage") || t.Contains("life")).Should().Equal(
            "Goblin Guide deals 3 damage to Bot",
            "Monastery Swiftspear deals 4 damage to Bot",
            "Bot's life: 7 → 0");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALifeGain_BetweenTheDamageAndTheLoss_DoesNotHideTheDamage(bool gainIsTheLosers)
    {
        Damage(Bot, 7, "Monastery Swiftspear");
        if (gainIsTheLosers) Life(Bot, 4, 6);
        else Life(Me, 10, 17);
        Life(Bot, gainIsTheLosers ? 6 : 4, 0);
        Board(17, 0);

        End(GameOutcome.Won).Ending.Should().Be(EndingKind.Damage);
    }

    // Several sources at once: the engine announces every hit, then one life change for each hit.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoHitsOnOnePlayer_ThenALossForEach_NamesTheLastHit(bool othersLossBetween)
    {
        Damage(Bot, 3, "Goblin Guide");
        Damage(Me, 1, "Llanowar Elves");
        Damage(Bot, 4, "Monastery Swiftspear");
        Life(Bot, 7, 4);
        if (othersLossBetween) Life(Me, 20, 19);
        Life(Bot, 4, 0);
        Board(19, 0);

        var r = End(GameOutcome.Won);

        r.Ending.Should().Be(EndingKind.Damage);
        r.FinalBlow!.SourceName.Should().Be("Monastery Swiftspear");
    }

    // Once the damage has taken its life, a further loss before anyone has priority is not damage.
    [Fact]
    public void ALoss_AfterTheDamageHasTakenItsLife_IsNotDamage()
    {
        Damage(Bot, 3, "Goblin Guide");
        Damage(Bot, 4, "Monastery Swiftspear");
        Life(Bot, 10, 3);
        Life(Bot, 3, 0);
        Board(20, 0);

        End(GameOutcome.Won).Ending.Should().Be(EndingKind.LifeLoss);
    }

    // Infect (CR 702.90b): damage to a player that takes no life. The player's later loss is what it is.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DamageThatTookNoLife_DoesNotMakeALaterLossDamage(bool paid)
    {
        Damage(Bot, 2, "Blighted Agent");
        Priority();
        if (paid) _session.Event("LifePaidEvent", new { playerId = Bot, amount = 2 });
        Life(Bot, 2, 0);
        Board(20, 0);

        var r = End(GameOutcome.Won);

        r.Ending.Should().Be(EndingKind.LifeLoss);
        r.FinalBlow.Should().BeNull();
    }

    [Theory]
    [InlineData("PriorityReceivedEvent")]
    [InlineData("StepStartedEvent")]
    [InlineData("TurnStartedEvent")]
    public void DamageWaitsForItsLifeChange_OnlyUntilPlayGoesOn(string next)
    {
        Damage(Bot, 2, "Blighted Agent");
        _session.Event(next, new { playerId = Me, step = "EndCombat", turn = 7 });
        Life(Bot, 2, 0);
        Board(20, 0);

        End(GameOutcome.Won).Ending.Should().Be(EndingKind.LifeLoss);
    }

    private static readonly Guid Second = Guid.NewGuid();
    private static readonly Guid Third = Guid.NewGuid();

    private void Table(int mine, int bot, int second, int third, params Majik.Core.Api.Dtos.CommanderDamageDto[] onBot) =>
        _session.State = State(Me, Player(Me, "You", mine, library: Library),
            Player(Bot, "Bot — Burn", bot, library: Library) with { CommanderDamage = onBot }, turn: 7) with
        {
            Players =
            [
                Player(Me, "You", mine, library: Library) with
                {
                    Commanders = [new(Akroma, "Akroma, Angel of Wrath", [], 0, "{0}")],
                },
                Player(Bot, "Bot — Burn", bot, library: Library) with { CommanderDamage = onBot },
                Player(Second, "Sam — Elves", second, library: Library),
                Player(Third, "Kim — Goblins", third, library: Library),
            ],
            LethalCommanderDamage = 21,
        };

    private static readonly Guid Akroma = Guid.NewGuid();

    private void Lost(Guid player) => _session.Event("PlayerLostEvent", new { playerId = player });

    // Four seats, everyone attacked in one step and all three others lose at once; the recap tells of
    // whoever the engine named last.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FourSeats_SimultaneousLosses_NameTheLastLosersAttacker(bool reversed)
    {
        Damage(Bot, 3, "Goblin Guide");
        Damage(Second, 4, "Monastery Swiftspear");
        Damage(Third, 5, "Serra Angel");
        Damage(Me, 1, "Llanowar Elves");
        Guid[] order = reversed ? [Third, Second, Bot] : [Bot, Second, Third];
        foreach (var p in order) Life(p, p == Bot ? 3 : p == Second ? 4 : 5, 0);
        Life(Me, 20, 19);
        foreach (var p in order) Lost(p);
        Table(19, 0, 0, 0);

        var r = End(GameOutcome.Won);

        r.Ending.Should().Be(EndingKind.Damage);
        r.FinalBlow!.SourceName.Should().Be(reversed ? "Goblin Guide" : "Serra Angel");
    }

    [Fact]
    public void FourSeats_CommanderDamage_AfterOneLifeChangeForSeveralHits_NamesTheCommander()
    {
        Damage(Bot, 3, "Akroma, Angel of Wrath");
        Damage(Bot, 2, "Goblin Guide");
        Damage(Second, 2, "Goblin Guide");
        Life(Second, 2, 0);
        Life(Bot, 30, 25);
        Lost(Second);
        Lost(Bot);
        Table(20, 25, 0, 20, new Majik.Core.Api.Dtos.CommanderDamageDto(Akroma, 21));

        var r = End(GameOutcome.Won);

        r.Ending.Should().Be(EndingKind.CommanderDamage);
        r.FinalBlow!.SourceName.Should().Be("Akroma, Angel of Wrath");
    }

    [Fact]
    public void FourSeats_ADraw_DoesNotSayBoth()
    {
        Table(0, 0, 0, 0);
        End(GameOutcome.Draw).Line.Should().Be("The last players lost at the same time.");
    }

    [Fact]
    public void NoRecap_BeforeTheGameEnds() => _vm.Recap(200).Should().BeNull();
}
