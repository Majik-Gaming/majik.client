using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using static Majik.Client.Presentation.Tests.Fixtures;

namespace Majik.Client.Presentation.Tests;

/// <summary>One test per event type the log formats from its payload (engine e3be9ba0 shapes).
/// The viewer is "You" with second-person verbs; the opponent goes by name ("Bot").</summary>
public class GameLogTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();

    private readonly FakeSession _session = new(Me);
    private readonly MatchViewModel _vm;
    private readonly Majik.Core.Api.Dtos.CardSnapshotDto _guide = Creature("Goblin Guide", 2, 2);
    private readonly Majik.Core.Api.Dtos.CardSnapshotDto _swiftspear = Creature("Monastery Swiftspear", 1, 2);
    private readonly Majik.Core.Api.Dtos.CardSnapshotDto _mountain = Land("Mountain");

    public GameLogTests()
    {
        _session.State = State(Me, Player(Me, "Alice", battlefield: Zone(_swiftspear)), Player(Bot, "Bot — Burn", battlefield: Zone(_guide, _mountain)));
        _vm = new MatchViewModel(_session, CardInfoService.Shared);
    }

    private IReadOnlyList<string> Visible(params (string Type, object Payload)[] events)
    {
        var before = _vm.Log.Count;
        foreach (var (type, payload) in events) _session.Event(type, payload);
        _vm.Pump();
        return _vm.Log.Skip(before).Where(l => !l.IsMinor).Select(l => l.Text).ToList();
    }

    private string Line(string type, object payload) => Visible((type, payload)).Single();

    [Fact]
    public void APublicChosenNameIsLoggedOnceAndLeavesWithItsPermanent()
    {
        var needle = Card("Pithing Needle") with { ChosenCardName = "Lightning Bolt" };
        _session.State = State(Me, Player(Me, "Alice"), Player(Bot, "Bot", battlefield: Zone(needle)));
        Visible(("GameStateChangedEvent", new { })).Should().ContainSingle(text => text == "Pithing Needle — Chosen name: Lightning Bolt");
        _vm.View.Others.Single().Battlefield.Single().ChosenCardName.Should().Be("Lightning Bolt");

        Visible(("StepStartedEvent", new { step = "EndStep" })).Should().NotContain(text => text.Contains("Chosen name:"));
        _session.State = State(Me, Player(Me, "Alice"), Player(Bot, "Bot", graveyard: Zone(needle)));
        Visible(("GameStateChangedEvent", new { })).Should().NotContain(text => text.Contains("Chosen name:"));
        _vm.View.Others.Single().Battlefield.Should().BeEmpty();
        _vm.View.Others.Single().Graveyard.Single().ChosenCardName.Should().BeNull();
    }

    [Theory]
    [InlineData(false, "Graveyard", "your graveyard")]
    [InlineData(true, "Graveyard", "your graveyard")]
    [InlineData(false, "Exile", "exile")]
    [InlineData(true, "Exile", "exile")]
    public void TokenSacrifice_InEitherOrder_ShowsTheMoveAndDisappearanceOnce(bool moveFirst, string to, string destination)
    {
        var cardId = Guid.NewGuid();
        (string, object) moved = ("CardMovedEvent", new
        {
            cardId, cardName = "Treasure", ownerId = Me, from = "Battlefield", to, isToken = true,
        });
        (string, object) sacrificed = ("PermanentSacrificedEvent", new { cardId, cardName = "Treasure", playerId = Me });

        (moveFirst ? Visible(moved, sacrificed) : Visible(sacrificed, moved))
            .Should().Equal($"You sacrifice Treasure (token, goes to {destination} and ceases to exist)");
    }

    [Theory]
    [InlineData("Graveyard", "Bot's graveyard")]
    [InlineData("Exile", "exile")]
    [InlineData("Hand", "Bot's hand")]
    [InlineData("Library", "Bot's library")]
    [InlineData("Command", "the command zone")]
    [InlineData("Stack", "the stack")]
    public void VisibleTokenDeparture_UsesTheReportedDestination(string to, string destination)
    {
        Line("CardMovedEvent", new
        {
            cardId = _guide.InstanceId, cardName = _guide.Name, ownerId = Bot, from = "Battlefield", to, isToken = true,
        }).Should().Be($"Goblin Guide (token) moves from the battlefield to {destination}, then ceases to exist");
    }

    [Fact]
    public void HiddenMove_UsesOnlyTheZonesAndLegacyMove_UsesNormalCardWording()
    {
        Line("CardMovedEvent", new
        {
            cardId = _guide.InstanceId, cardName = _guide.Name, ownerId = Bot,
            from = "Battlefield", to = "Exile", isToken = true, hidden = true,
        }).Should().Be("Bot moves a card from the battlefield to exile");

        Line("CardMovedEvent", new
        {
            cardId = _guide.InstanceId, cardName = _guide.Name, ownerId = Bot, from = "Battlefield", to = "Exile",
        }).Should().Be("Goblin Guide is exiled from the battlefield");
    }

    // CR 704.6c (#187): the engine publishes the snapshot with the last hit after the loss event,
    // so the reason is added when that snapshot arrives.
    [Theory]
    [InlineData("Lost", "Bot loses the game: 21 commander damage from Akroma")]
    [InlineData("Conceded", "Bot loses the game")]
    public void ALossToCommanderDamage_IsExplained_AlsoWhenTheSnapshotComesLater(string reason, string expected)
    {
        var akroma = Guid.NewGuid();
        var before = _session.State! with { LethalCommanderDamage = 21 };
        Majik.Core.Api.Dtos.GameStateDto With(int damage) => before with
        {
            Players = before.Players.Select(p => p.Id == Me
                ? p with { Commanders = [new Majik.Core.Api.Dtos.CommanderDto(akroma, "Akroma", [], 1, "{2}")] }
                : p with { CommanderDamage = [new Majik.Core.Api.Dtos.CommanderDamageDto(akroma, damage)] }).ToList(),
        };
        _session.State = With(18);
        Line("PlayerLostEvent", new { playerId = Bot, reason, turn = 9 }).Should().Be("Bot loses the game");

        _session.State = With(21);
        _session.Event("TurnStartedEvent", new { playerId = Me, turn = 10 });
        _vm.Pump();
        _vm.Log.Should().ContainSingle(l => l.EventType == "PlayerLostEvent").Which.Text.Should().Be(expected);
    }

    [Fact]
    public void ManaAbility_FoldsTheTapBeforeIt_IntoOneLine()
    {
        Visible(
            ("PermanentTappedEvent", new { permanentId = _mountain.InstanceId, permanentName = "Mountain", controllerId = Bot, causedById = Bot }),
            ("ManaAbilityActivatedEvent", new { playerId = Bot, sourceId = _mountain.InstanceId, sourceName = "Mountain", mana = "{R}" }))
            .Should().Equal("Bot taps Mountain for {R}");
        _vm.Log.Should().HaveCount(2, "the tap line is kept, folded (minor)");
    }

    [Fact]
    public void ConsecutiveManaAbilitiesOfOnePayment_ReadAsOneLine()
    {
        var vents = Guid.NewGuid();
        var mountain = Guid.NewGuid();
        Visible(
            ("PermanentTappedEvent", new { permanentId = vents, permanentName = "Steam Vents", controllerId = Me, causedById = Me }),
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = vents, sourceName = "Steam Vents", mana = "{U}" }),
            ("PermanentTappedEvent", new { permanentId = mountain, permanentName = "Mountain", controllerId = Me, causedById = Me }),
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = mountain, sourceName = "Mountain", mana = "{R}" }))
            .Should().Equal("You tap Steam Vents and Mountain for {U}{R}");
    }

    [Fact]
    public void ManaLinesSeparatedByAnotherLine_StaySeparate()
    {
        var stack = Guid.NewGuid();
        Visible(
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = Guid.NewGuid(), sourceName = "Mountain", mana = "{R}" }),
            ("SpellCastEvent", new { stackId = stack, controllerId = Me, kind = "Spell", description = "Lava Dart", cardId = Guid.NewGuid(), cardName = "Lava Dart" }),
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = Guid.NewGuid(), sourceName = "Steam Vents", mana = "{U}" }))
            .Should().Equal("You cast Lava Dart for {R}", "You activate Steam Vents for {U}");
    }

    [Fact]
    public void ATapThatAddsNoMana_SaysSo_AndIsNoPartOfAnyPayment()
    {
        // #344, CR 106.5, 106.12a: a set that is empty now. The engine sends the mana as {0}.
        var tower = Guid.NewGuid();
        var mountain = Guid.NewGuid();
        Visible(
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = mountain, sourceName = "Mountain", mana = "{R}" }),
            ("PermanentTappedEvent", new { permanentId = tower, permanentName = "Command Tower", controllerId = Me, causedById = Me }),
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = tower, sourceName = "Command Tower", mana = "{0}" }),
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = Guid.NewGuid(), sourceName = "Steam Vents", mana = "{U}" }),
            ("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Me, kind = "Spell", description = "Opt", cardName = "Opt" }))
            .Should().Equal("You activate Mountain for {R}", "You tap Command Tower for no mana", "You cast Opt for {U}");
    }

    [Fact]
    public void ACastAndItsPayment_AreOneLine()
    {
        var mountain = Guid.NewGuid();
        Visible(
            ("PermanentTappedEvent", new { permanentId = mountain, permanentName = "Mountain", controllerId = Bot, causedById = Bot }),
            ("ManaAbilityActivatedEvent", new { playerId = Bot, sourceId = mountain, sourceName = "Mountain", mana = "{R}" }),
            ("CardMovedEvent", new { cardId = Guid.NewGuid(), cardName = "Goblin Guide", ownerId = Bot, from = "Hand", to = "Stack" }),
            ("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Goblin Guide", cardName = "Goblin Guide" }))
            .Should().Equal("Bot casts Goblin Guide for {R}");
    }

    [Fact]
    public void ACastWithPaymentAndTargets_ReadsInOrder()
    {
        var stack = Guid.NewGuid();
        Visible(
            ("ManaAbilityActivatedEvent", new { playerId = Bot, sourceId = Guid.NewGuid(), sourceName = "Mountain", mana = "{R}" }),
            ("SpellCastEvent", new { stackId = stack, controllerId = Bot, kind = "Spell", description = "Lightning Bolt", cardName = "Lightning Bolt" }),
            ("TargetsChosenEvent", new { stackId = stack, targets = new[] { new { id = Me, kind = "Player" } } }))
            .Should().Equal("Bot casts Lightning Bolt for {R} targeting you");
    }

    [Fact]
    public void Mana_FromAnEarlierPriorityWindow_IsNotFoldedIntoACast() =>
        Visible(
            ("ManaAbilityActivatedEvent", new { playerId = Bot, sourceId = Guid.NewGuid(), sourceName = "Mountain", mana = "{R}" }),
            ("PriorityPassedEvent", new { playerId = Bot }),
            ("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Shock", cardName = "Shock" }))
            .Should().Equal("Bot activates Mountain for {R}", "Bot casts Shock");

    [Fact]
    public void APermanentSpellResolvingAndEntering_IsOneLine()
    {
        var guide = Guid.NewGuid();
        Visible(
            ("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Goblin Guide" }),
            ("CardMovedEvent", new { cardId = guide, cardName = "Goblin Guide", ownerId = Bot, from = "Stack", to = "Battlefield" }))
            .Should().Equal("Goblin Guide enters the battlefield");
    }

    [Fact]
    public void APermanentSpellEnteringThenResolving_IsOneLine() =>
        Visible(
            ("CardMovedEvent", new { cardId = Guid.NewGuid(), cardName = "Goblin Guide", ownerId = Bot, from = "Stack", to = "Battlefield" }),
            ("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Goblin Guide" }))
            .Should().Equal("Goblin Guide enters the battlefield");

    [Fact]
    public void AnInstantResolving_StillSaysSo() =>
        Visible(("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Lightning Bolt" }))
            .Should().Equal("Lightning Bolt resolves");

    // The engine runs an object's effects, then reports it resolved (StackResolver), all after
    // the last pass (CR 117.4, 608.2).
    [Fact]
    public void ARevealToSomeoneElse_IsNeverNamed()
    {
        // CR 701.20 (Majik-Gaming-LLC/majik#3660): a card only another player looked at arrives masked.
        Visible(("CardRevealedEvent", new { cardId = Guid.Empty, cardName = "(hidden)", playerId = Bot, from = "Hand", reason = "Thoughtseize", hidden = true }))
            .Should().Equal("Bot reveals a card");
    }

    [Fact]
    public void ALookSaysLook_NotReveal()
    {
        // CR 701.20 / 701.25a: looking is not revealing.
        Visible(("CardRevealedEvent", new { cardId = Guid.NewGuid(), cardName = "Smoldering Crater", playerId = Me, from = "Library", reason = "Surveil", viewerIds = new[] { Me } }))
            .Should().Equal("You look at Smoldering Crater");
    }

    [Fact]
    public void AnotherPlayersLook_NamesNoCardAndSaysLook()
    {
        Visible(("CardRevealedEvent", new { cardId = Guid.Empty, cardName = "(hidden)", playerId = Bot, from = "Library", reason = "Surveil", viewerIds = new[] { Bot }, hidden = true }))
            .Should().Equal("Bot looks at a card");
    }

    [Fact]
    public void ALookAtYourHandByAnother_NamesTheLooker()
    {
        Visible(("CardRevealedEvent", new { cardId = Guid.NewGuid(), cardName = "Island", playerId = Me, from = "Hand", reason = "Peek", viewerIds = new[] { Bot } }))
            .Should().Equal("Bot looks at Island");
    }

    [Fact]
    public void AnAbilityResolvingAfterItsEffects_IsNotSaidAgain()
    {
        var mountain = Guid.NewGuid();
        Visible(
            ("PriorityPassedEvent", new { playerId = Me }),
            ("AllPlayersPassedEvent", new { }),
            ("CardRevealedEvent", new { cardId = mountain, cardName = "Mountain", playerId = Me, from = "Library", reason = "Goblin Guide" }),
            ("CardMovedEvent", new { cardId = mountain, cardName = "Mountain", ownerId = Me, from = "Library", to = "Hand" }),
            ("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "TriggeredAbility", description = "Goblin Guide trigger" }))
            .Should().Equal("You reveal Mountain", "Mountain is put into your hand from library");
        _vm.Log.Should().Contain(l => l.IsMinor && l.Text == "Goblin Guide's trigger resolves", "kept, folded");
    }

    [Fact]
    public void AnAbilityResolvingWithNothingToShow_StillSaysSo() =>
        Visible(
            ("AllPlayersPassedEvent", new { }),
            ("ContinuousEffectAddedEvent", new { sourceInstanceId = Guid.NewGuid(), sourceName = "", layer = "PowerToughness", description = "continuous effect" }),
            ("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "TriggeredAbility", description = "Slickshot Show-Off trigger" }))
            .Should().Equal("Slickshot Show-Off's trigger resolves");

    [Fact]
    public void LinesBeforeTheLastPass_AreNotAResolutionsEffects() =>
        Visible(
            ("CardMovedEvent", new { cardId = Guid.NewGuid(), cardName = "Mountain", ownerId = Bot, from = "Hand", to = "Battlefield" }),
            ("PriorityPassedEvent", new { playerId = Bot }),
            ("AllPlayersPassedEvent", new { }),
            ("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "TriggeredAbility", description = "Thundering Falls trigger" }))
            .Should().Equal("Mountain enters the battlefield", "Thundering Falls' trigger resolves");

    [Fact]
    public void ASacrifice_AndItsMoveToTheGraveyard_AreOneLine()
    {
        var bauble = Guid.NewGuid();
        Visible(
            ("CardMovedEvent", new { cardId = bauble, cardName = "Mishra's Bauble", ownerId = Me, from = "Battlefield", to = "Graveyard", types = new[] { "Artifact" } }),
            ("PermanentSacrificedEvent", new { playerId = Me, cardId = bauble, cardName = "Mishra's Bauble", wasToken = false }))
            .Should().Equal("You sacrifice Mishra's Bauble");
        var guide = Guid.NewGuid();
        Visible(
            ("PermanentSacrificedEvent", new { playerId = Bot, cardId = guide, cardName = "Goblin Guide", wasToken = false }),
            ("CardMovedEvent", new { cardId = guide, cardName = "Goblin Guide", ownerId = Bot, from = "Battlefield", to = "Graveyard", types = new[] { "Creature" } }))
            .Should().Equal("Bot sacrifices Goblin Guide");
    }

    [Fact]
    public void AnotherCardGoingToTheGraveyard_IsNotFoldedIntoASacrifice() =>
        Visible(
            ("CardMovedEvent", new { cardId = Guid.NewGuid(), cardName = "Goblin Guide", ownerId = Bot, from = "Battlefield", to = "Graveyard", types = new[] { "Creature" } }),
            ("PermanentSacrificedEvent", new { playerId = Me, cardId = Guid.NewGuid(), cardName = "Mishra's Bauble", wasToken = false }))
            .Should().Equal("Goblin Guide dies", "You sacrifice Mishra's Bauble");

    /// <summary>A fetch land as the engine reports it (seed-2 Prowess mirror): the costs
    /// (CR 602.2b), the activation, the passes, then the search's lines and the resolution.</summary>
    private (string, object)[] Crack(Guid player, Guid? fetched, string fetchedName, int? life = 1, bool tapped = false,
        string[]? fetchedTypes = null, (string, object)[]? response = null)
    {
        var mesa = Guid.NewGuid();
        var stack = Guid.NewGuid();
        const string ability = "Arid Mesa: search library for Mountain or Plains and put onto battlefield";
        var events = new List<(string, object)>
        {
            ("PermanentTappedEvent", new { permanentId = mesa, permanentName = "Arid Mesa", controllerId = player, causedById = player }),
        };
        if (life is int n) events.Add(("LifePaidEvent", new { playerId = player, amount = n, wasCost = true }));
        events.AddRange(new (string, object)[]
        {
            ("CardMovedEvent", new { cardId = mesa, cardName = "Arid Mesa", ownerId = player, from = "Battlefield", to = "Graveyard", types = new[] { "Land" } }),
            ("PermanentSacrificedEvent", new { playerId = player, cardId = mesa, cardName = "Arid Mesa", wasToken = false }),
            ("StackObjectAddedEvent", new { stackId = stack, controllerId = player, kind = "ActivatedAbility", description = ability }),
            ("AbilityActivatedEvent", new { controllerId = player, sourceInstanceId = mesa, sourceName = "Arid Mesa" }),
            ("CostsPaidEvent", new { stackId = stack, controllerId = player, costs = new[] { "Tap Arid Mesa", "Pay 1 life", "Sacrifice Arid Mesa" } }),
            ("PriorityPassedEvent", new { playerId = player }),
        });
        if (response != null) events.AddRange(response);
        events.AddRange(new (string, object)[]
        {
            ("AllPlayersPassedEvent", new { }),
            ("CardMovedEvent", new { cardId = fetched, cardName = fetchedName, ownerId = player, from = "Library", to = "Battlefield", tapped, types = fetchedTypes ?? new[] { "Land" } }),
            ("LibraryShuffledEvent", new { playerId = player, cardCount = 40, reason = "fetch-land" }),
            ("StackObjectResolvedEvent", new { stackId = stack, controllerId = player, kind = "ActivatedAbility", description = ability }),
        });
        return events.ToArray();
    }

    [Fact]
    public void CrackingAFetchLand_IsOneLine()
    {
        Visible(Crack(Bot, Guid.NewGuid(), "Mountain"))
            .Should().Equal("Bot cracks Arid Mesa for Mountain (pays 1 life)", "Bot shuffles their library");
        _vm.Log.Should().Contain(l => l.IsMinor && l.Text == "Bot sacrifices Arid Mesa", "the folded lines are kept, minor");
        _vm.Log.Should().Contain(l => l.IsMinor && l.Text == "Mountain enters the battlefield");
        _vm.Log.Should().Contain(l => l.IsMinor && l.Text.EndsWith(" resolves", StringComparison.Ordinal));
    }

    [Fact]
    public void CrackingAFetchLand_ForAShockLand_KeepsTheShockPayment()
    {
        var events = Crack(Me, Guid.NewGuid(), "Steam Vents").ToList();
        // CR 614.12: the shock land's "pay 2 life" is paid as it enters.
        events.Insert(events.FindIndex(e => e.Item1 == "AllPlayersPassedEvent") + 1,
            ("LifePaidEvent", new { playerId = Me, amount = 2, wasCost = true }));
        Visible(events.ToArray())
            .Should().Equal("You crack Arid Mesa for Steam Vents (pay 1 life)", "You pay 2 life", "You shuffle your library");
    }

    [Fact]
    public void CrackingAFetchLand_WithoutALifePayment_SaysNoLife() =>
        Visible(Crack(Bot, Guid.NewGuid(), "Mountain", life: null))
            .Should().Equal("Bot cracks Arid Mesa for Mountain", "Bot shuffles their library");

    [Fact]
    public void CrackingAFetchLand_ForALandThatEntersTapped_KeepsTheEnterLine() =>
        Visible(Crack(Bot, Guid.NewGuid(), "Mountain", tapped: true))
            .Should().Equal("Bot cracks Arid Mesa (pays 1 life)", "Mountain enters the battlefield tapped", "Bot shuffles their library");

    [Fact]
    public void CrackingAFetchLand_ForAWithheldName_SaysALand_OnlyWhenThePayloadSaysLand()
    {
        Visible(Crack(Bot, null, "", fetchedTypes: ["Land"]))
            .Should().Equal("Bot cracks Arid Mesa for a land (pays 1 life)", "Bot shuffles their library");
        Visible(Crack(Bot, null, "", fetchedTypes: []))
            .Should().Equal("Bot cracks Arid Mesa (pays 1 life)", "a card enters the battlefield", "Bot shuffles their library");
    }

    [Fact]
    public void CrackingAFetchLand_WithAResponseInBetween_DoesNotRewriteTheEarlierLine() =>
        Visible(Crack(Bot, Guid.NewGuid(), "Mountain", response: [
                ("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Me, kind = "Spell", description = "Lightning Bolt", cardName = "Lightning Bolt" })]))
            .Should().Equal("Bot cracks Arid Mesa (pays 1 life)", "You cast Lightning Bolt", "Mountain enters the battlefield", "Bot shuffles their library");

    [Fact]
    public void ACrackThatFindsNothing_StillSaysTheAbilityResolved()
    {
        var events = Crack(Bot, Guid.NewGuid(), "Mountain").Where(e => e.Item1 is not ("LibraryShuffledEvent")).ToList();
        events.RemoveAll(e => e.Item1 == "CardMovedEvent" && e.Item2.ToString()!.Contains("Library", StringComparison.Ordinal));
        Visible(events.ToArray())
            .Should().Equal("Bot cracks Arid Mesa (pays 1 life)", "Arid Mesa: search library for Mountain or Plains and put onto battlefield resolves");
    }

    [Fact]
    public void SacrificingANonLandForItsAbility_IsNotACrack()
    {
        var bauble = Guid.NewGuid();
        Visible(
            ("PermanentTappedEvent", new { permanentId = bauble, permanentName = "Mishra's Bauble", controllerId = Me, causedById = Me }),
            ("CardMovedEvent", new { cardId = bauble, cardName = "Mishra's Bauble", ownerId = Me, from = "Battlefield", to = "Graveyard", types = new[] { "Artifact" } }),
            ("PermanentSacrificedEvent", new { playerId = Me, cardId = bauble, cardName = "Mishra's Bauble", wasToken = false }),
            ("AbilityActivatedEvent", new { controllerId = Me, sourceInstanceId = bauble, sourceName = "Mishra's Bauble" }))
            .Should().Equal("You sacrifice Mishra's Bauble", "You activate Mishra's Bauble");
    }

    [Fact]
    public void Sections_AreChronological_WithTurnHeaders_AndNoMinorLines()
    {
        var log = new List<LogEntry>
        {
            new(1, "LibraryShuffledEvent", "You shuffle your library", false),
            new(2, "TurnStartedEvent", "Turn 1 · Your turn", false),
            new(3, "StepStartedEvent", "Upkeep", true),
            new(4, "CardMovedEvent", "Mountain enters the battlefield", false),
            new(5, "TurnStartedEvent", "Turn 2 · Bot's turn", false),
            new(6, "SpellCastEvent", "Bot casts Goblin Guide ({R})", false),
            new(7, "CardMovedEvent", "Goblin Guide enters the battlefield", false),
        };

        var sections = LogSections.Of(log);

        sections.Select(s => s.Header).Should().Equal(null, "Turn 1 · Your turn", "Turn 2 · Bot's turn");
        sections[2].Lines.Select(l => l.Text).Should().Equal("Bot casts Goblin Guide ({R})", "Goblin Guide enters the battlefield");
        sections[1].Lines.Should().ContainSingle();
        LogSections.Of(log, lastSections: 1).Single().Header.Should().Be("Turn 2 · Bot's turn");
    }

    [Fact]
    public void ALandThatEntersTapped_SaysSo_FromTheMovePayload() =>
        Visible(("CardMovedEvent", new { cardId = Guid.NewGuid(), cardName = "Steam Vents", ownerId = Me, from = "Hand", to = "Battlefield", tapped = true }))
            .Should().Equal("Steam Vents enters the battlefield tapped");

    [Fact]
    public void ATapAfterEntering_IsATap_NotEnteringTapped()
    {
        var mountain = Guid.NewGuid();
        Visible(
            ("CardMovedEvent", new { cardId = mountain, cardName = "Mountain", ownerId = Me, from = "Hand", to = "Battlefield", tapped = false }),
            ("PermanentTappedEvent", new { permanentId = mountain, permanentName = "Mountain", controllerId = Me, causedById = Me }),
            ("ManaAbilityActivatedEvent", new { playerId = Me, sourceId = mountain, sourceName = "Mountain", mana = "{R}" }))
            .Should().Equal("Mountain enters the battlefield", "You tap Mountain for {R}");
    }

    [Fact]
    public void ACancelledCast_PrintsNothing()
    {
        var solitude = Guid.NewGuid();
        var plains = Guid.NewGuid();
        Visible(
            ("CardMovedEvent", new { cardId = solitude, cardName = "Solitude", ownerId = Bot, from = "Hand", to = "Stack" }),
            ("PermanentTappedEvent", new { permanentId = plains, permanentName = "Plains", controllerId = Bot, causedById = Bot }),
            ("ManaAbilityActivatedEvent", new { playerId = Bot, sourceId = plains, sourceName = "Plains", mana = "{W}" }),
            ("CardMovedEvent", new { cardId = solitude, cardName = "Solitude", ownerId = Bot, from = "Stack", to = "Hand" }))
            .Should().BeEmpty();
        _vm.Log.Should().Contain(l => l.IsMinor && l.Text.Contains("cancelled", StringComparison.Ordinal));
    }

    [Fact]
    public void ASpellBouncedFromTheStack_AfterItWasCast_IsStillSaid()
    {
        var bolt = Guid.NewGuid();
        Visible(
            ("CardMovedEvent", new { cardId = bolt, cardName = "Lightning Bolt", ownerId = Bot, from = "Hand", to = "Stack" }),
            ("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "Spell", description = "Lightning Bolt", cardId = bolt, cardName = "Lightning Bolt" }),
            ("CardMovedEvent", new { cardId = bolt, cardName = "Lightning Bolt", ownerId = Bot, from = "Stack", to = "Hand" }))
            .Should().Equal("Bot casts Lightning Bolt", "Lightning Bolt returns to Bot's hand");
    }

    [Fact]
    public void ATriggerOfANameEndingInS_TakesABareApostrophe() =>
        Line("StackObjectResolvedEvent", new { stackId = Guid.NewGuid(), controllerId = Bot, kind = "TriggeredAbility", description = "Thundering Falls trigger" })
            .Should().Be("Thundering Falls' trigger resolves");

    [Fact]
    public void ACreatureGoingToTheGraveyardFromTheBattlefield_Dies() =>
        Line("CardMovedEvent", new { cardId = _guide.InstanceId, cardName = "Goblin Guide", ownerId = Bot, from = "Battlefield", to = "Graveyard", types = new[] { "Creature" } })
            .Should().Be("Goblin Guide dies");

    [Fact]
    public void Damage_NamesItsSource_FromThePayload() =>
        Line("DamageDealtEvent", new { sourceInstanceId = Guid.NewGuid(), sourceName = "Lava Dart", amount = 1, targetInstanceId = _guide.InstanceId, targetIsPlayer = false })
            .Should().Be("Lava Dart deals 1 damage to Goblin Guide");

    [Fact]
    public void APlayerAsDamageSource_AgreesWithYou() =>
        Line("DamageDealtEvent", new { sourceInstanceId = Me, amount = 1, targetInstanceId = Bot, targetIsPlayer = true })
            .Should().StartWith("You deal 1 damage");

    [Fact]
    public void OpponentGoesByTheirShortName() =>
        Line("LifePaidEvent", new { playerId = Bot, amount = 3, wasCost = true }).Should().Be("Bot pays 3 life");

    [Fact]
    public void SpellCountered_ByANamedSource() =>
        Line("SpellCounteredEvent", new { stackId = Guid.NewGuid(), cardId = Guid.NewGuid(), cardName = "Lightning Bolt", controllerId = Bot,
                counteringControllerId = Me, counteringStackId = Guid.NewGuid(), counteringName = "Counterspell", reason = "CounteredByEffect" })
            .Should().Be("Counterspell counters Lightning Bolt");

    [Fact]
    public void SpellCountered_BecauseItsTargetsAreGone() =>
        Line("SpellCounteredEvent", new { stackId = Guid.NewGuid(), cardId = Guid.NewGuid(), cardName = "Lightning Bolt", controllerId = Bot,
                reason = "AllTargetsIllegal" })
            .Should().Be("Lightning Bolt is countered: its targets are gone");

    [Fact]
    public void LoopSafetyNet_IsSaidPlainly() =>
        Line("LoopSafetyNetTrippedEvent", new { message = "No progress", actionsThisStep = 5000, stackDepth = 0 })
            .Should().Be("The game was stopped as a draw: it stopped making progress (an engine fault)");

    [Fact]
    public void PermanentTapped_ByAnEffect_IsItsOwnLine() =>
        Line("PermanentTappedEvent", new { permanentId = _guide.InstanceId, permanentName = "Goblin Guide", controllerId = Bot, causedById = Me })
            .Should().Be("You tap Goblin Guide");

    [Fact]
    public void AttackTap_FoldsIntoTheAttackLine()
    {
        Visible(
            ("PermanentTappedEvent", new { permanentId = _guide.InstanceId, permanentName = "Goblin Guide", controllerId = Bot }),
            ("AttackersDeclaredEvent", new { attackingPlayerId = Bot, attackers = new[] { new { attackerId = _guide.InstanceId, attackerName = "Goblin Guide", defendingPlayerId = Me } } }),
            ("CreatureAttacksEvent", new { attackerId = _guide.InstanceId, attackerName = "Goblin Guide", controllerId = Bot, defendingPlayerId = Me }))
            .Should().Equal("Goblin Guide attacks you");
    }

    [Fact]
    public void CreatureAttacks_NamesTheDefendingPlayer() =>
        Line("CreatureAttacksEvent", new { attackerId = _swiftspear.InstanceId, attackerName = "Monastery Swiftspear", controllerId = Me, defendingPlayerId = Bot })
            .Should().Be("Monastery Swiftspear attacks Bot");

    [Fact]
    public void CreatureBlocks() =>
        Line("CreatureBlocksEvent", new { blockerId = _swiftspear.InstanceId, blockerName = "Monastery Swiftspear", blockerControllerId = Me, attackerId = _guide.InstanceId, attackerName = "Goblin Guide" })
            .Should().Be("Monastery Swiftspear blocks Goblin Guide");

    [Fact]
    public void Discarded() =>
        Line("DiscardedEvent", new { playerId = Bot, cardId = Guid.NewGuid(), cardName = "Lava Dart", wasCost = false })
            .Should().Be("Bot discards Lava Dart");

    [Fact]
    public void PermanentSacrificed() =>
        Line("PermanentSacrificedEvent", new { playerId = Me, cardId = Guid.NewGuid(), cardName = "Mishra's Bauble", wasToken = false })
            .Should().Be("You sacrifice Mishra's Bauble");

    [Fact]
    public void SpellCountered_SaysWhoCounteredIt() =>
        Line("SpellCounteredEvent", new { stackId = Guid.NewGuid(), cardId = Guid.NewGuid(), cardName = "Lightning Bolt", controllerId = Bot, counteringControllerId = Me })
            .Should().Be("You counter Lightning Bolt");

    [Fact]
    public void TriggeredAbilityCountered() =>
        Line("TriggeredAbilityCounteredEvent", new { stackId = Guid.NewGuid(), sourceId = _guide.InstanceId, sourceName = "Goblin Guide", controllerId = Bot, reason = "InterveningIf" })
            .Should().Be("Goblin Guide's triggered ability is removed from the stack");

    [Fact]
    public void TriggeredAbilityTriggered_AndItsMaskedShape()
    {
        var ability = Guid.NewGuid();
        Line("TriggeredAbilityTriggeredEvent", new { abilityId = ability, controllerId = Bot, sourceId = Guid.NewGuid(), sourceName = "Eidolon of the Great Revel", text = "..." })
            .Should().Be("Eidolon of the Great Revel triggers");
        _vm.Log.Last(l => l.EventType == "TriggeredAbilityTriggeredEvent").Link.Should().Be(ability, "the line links to the stack entry with this AbilityId");
        Line("TriggeredAbilityTriggeredEvent", new { abilityId = Guid.NewGuid(), controllerId = Bot, hidden = true })
            .Should().Be("An ability of a hidden card triggers");
    }

    [Fact]
    public void LifePaid() =>
        Line("LifePaidEvent", new { playerId = Me, amount = 2, wasCost = true }).Should().Be("You pay 2 life");

    [Fact]
    public void LibraryShuffled_UsesTheirOrYour()
    {
        Line("LibraryShuffledEvent", new { playerId = Bot, cardCount = 50, reason = "Search" }).Should().Be("Bot shuffles their library");
        Line("LibraryShuffledEvent", new { playerId = Me, cardCount = 50, reason = "Search" }).Should().Be("You shuffle your library");
    }

    [Fact]
    public void Surveil_NamesTheGraveyardCards_AndCountsTheRest() =>
        Line("SurveilEvent", new { playerId = Me, n = 2, toGraveyard = new[] { new { cardId = Guid.NewGuid(), cardName = "Lava Dart" } }, toTopCount = 1 })
            .Should().Be("You surveil 2: Lava Dart to the graveyard, 1 on top");

    [Fact]
    public void Surveil_ByTheOpponent_WithAWithheldName_SaysACard() =>
        Line("SurveilEvent", new { playerId = Bot, n = 1, toGraveyard = new[] { new { cardId = Guid.Empty, cardName = "" } }, toTopCount = 0 })
            .Should().Be("Bot surveils 1: a card to the graveyard");

    [Fact]
    public void CardCycled() =>
        Line("CardCycledEvent", new { playerId = Bot, cardId = Guid.NewGuid(), cardName = "Street Wraith" }).Should().Be("Bot cycles Street Wraith");

    [Fact]
    public void ExtraTurnAdded() =>
        Line("ExtraTurnAddedEvent", new { playerId = Bot }).Should().Be("Bot takes an extra turn");

    [Fact]
    public void TargetsChosen_FoldsIntoTheCastLine()
    {
        var stack = Guid.NewGuid();
        Visible(
            ("SpellCastEvent", new { stackId = stack, controllerId = Bot, kind = "Spell", description = "Lightning Bolt", cardId = Guid.NewGuid(), cardName = "Lightning Bolt" }),
            ("TargetsChosenEvent", new { stackId = stack, controllerId = Bot, targets = new[] { new { id = _swiftspear.InstanceId, kind = "Card" }, new { id = Me, kind = "Player" } } }))
            .Should().Equal("Bot casts Lightning Bolt targeting Monastery Swiftspear and you");
    }

    [Fact]
    public void TargetsChosen_WithAHiddenTarget_SaysACard()
    {
        var stack = Guid.NewGuid();
        Visible(
            ("SpellCastEvent", new { stackId = stack, controllerId = Me, kind = "Spell", description = "Thoughtseize", cardId = Guid.NewGuid(), cardName = "Thoughtseize" }),
            ("TargetsChosenEvent", new { stackId = stack, controllerId = Me, targets = new[] { new { id = Guid.Empty, kind = "Card" } } }))
            .Should().Equal("You cast Thoughtseize targeting a card");
    }

    [Fact]
    public void Bookkeeping_StaysMinor()
    {
        Visible(
            ("PriorityReceivedEvent", new { playerId = Me }),
            ("PriorityPassedEvent", new { playerId = Bot }),
            ("CostsPaidEvent", new { stackId = Guid.NewGuid(), controllerId = Me, costs = new[] { "{R}" } }),
            ("CombatStartedEvent", new { activePlayerId = Me }),
            ("CombatEndedEvent", new { activePlayerId = Me }),
            ("BlockersDeclaredEvent", new { defendingPlayerId = Me, blockers = Array.Empty<object>() }))
            .Should().BeEmpty();
        _vm.Log.Select(l => l.Text).Should().Contain(["You receive priority", "Bot passes priority", "Costs paid: {R}"]);
    }

    [Fact]
    public void MaskedOrUnknownNames_NeverPrintAnIdOrNothing()
    {
        var unknown = Guid.NewGuid();
        var lines = Visible(
            ("PermanentTappedEvent", new { permanentId = unknown, permanentName = "", controllerId = Bot }),
            ("DiscardedEvent", new { playerId = Guid.NewGuid(), cardId = unknown, cardName = "", wasCost = false }),
            ("CreatureBlocksEvent", new { blockerId = unknown, blockerName = "", attackerId = unknown, attackerName = "" }));

        lines.Should().Equal("Bot taps a permanent", "Another player discards a card", "A creature blocks a creature");
        _vm.Log.Should().NotContain(l => l.Text.Contains(unknown.ToString()) || l.Text.Contains("  ") || l.Text.Contains('?'));
    }


    [Fact]
    public void ABotsCancelledFaceDownCast_ComesBackWithNoCardId_AndPrintsNothing()
    {
        // Majik-Gaming/majik#6020: to a seat that cannot look at the card the move is {from, to, ownerId, hidden}.
        var alias = Guid.NewGuid();
        var plains = Guid.NewGuid();
        Visible(
            ("CardMovedEvent", new { cardId = alias, cardName = "Face-down permanent", ownerId = Bot, from = "Hand", to = "Stack", isFaceDown = true }),
            ("PermanentTappedEvent", new { permanentId = plains, permanentName = "Plains", controllerId = Bot, causedById = Bot }),
            ("ManaAbilityActivatedEvent", new { playerId = Bot, sourceId = plains, sourceName = "Plains", mana = "{W}" }),
            ("CardMovedEvent", new { ownerId = Bot, from = "Stack", to = "Hand", hidden = true }))
            .Should().BeEmpty("the attempt's lines are folded away, mana included");
        _vm.Log.Should().Contain(l => l.IsMinor && l.Text.Contains("cancelled", StringComparison.Ordinal));
        _vm.Log.Where(l => l.Text.Contains("Plains", StringComparison.Ordinal)).Should().OnlyContain(l => l.IsMinor);
    }

    [Fact]
    public void ACancelledFaceDownCast_EndsOnlyTheCastOfItsOwnOwner_AndALaterCastIsStillSaid()
    {
        var mine = Guid.NewGuid();
        var theirs = Guid.NewGuid();
        var bolt = Guid.NewGuid();
        Visible(
            ("CardMovedEvent", new { cardId = mine, cardName = "Face-down permanent", ownerId = Me, from = "Hand", to = "Stack", isFaceDown = true }),
            ("CardMovedEvent", new { cardId = theirs, cardName = "Face-down permanent", ownerId = Bot, from = "Hand", to = "Stack", isFaceDown = true }),
            ("CardMovedEvent", new { ownerId = Bot, from = "Stack", to = "Hand", hidden = true }));
        _vm.Log.Count(l => l.IsMinor && l.Text.Contains("cancelled", StringComparison.Ordinal)).Should().Be(1);
        // Mine is still open: it is not folded by the bot's reversal, and its own cancel (with my id) still is.
        Visible(("CardMovedEvent", new { cardId = mine, cardName = "Face-down permanent", ownerId = Me, from = "Stack", to = "Hand" }))
            .Should().BeEmpty();
        _vm.Log.Count(l => l.IsMinor && l.Text.Contains("cancelled", StringComparison.Ordinal)).Should().Be(2);
        // And a hidden move with no cast open says nothing it should not: a plain masked line, no card named.
        Visible(("SpellCastEvent", new { cardId = bolt, cardName = "Lightning Bolt", controllerId = Bot, description = "Lightning Bolt" }))
            .Should().Equal("Bot casts Lightning Bolt");
    }

    [Fact]
    public void ATurnedUpPermanent_IsOneLine_NamedByTheCardItIsNow_NeverAnAbilityOrAPrice()
    {
        var alias = Guid.NewGuid();
        var real = Guid.NewGuid();
        _session.State = State(Me, Player(Me, "Alice"), Player(Bot, "Bot — Burn", battlefield: Zone(Creature("Grizzly Bears", 2, 2) with { InstanceId = real })));

        Visible(("PermanentTurnedFaceUp", new { faceDownId = alias, cardId = real }))
            .Should().Equal("Grizzly Bears is turned face up");
    }

    [Fact]
    public void ALateSnapshotNamesTheTurnUpWithoutRenamingEarlierLines()
    {
        var alias = Guid.NewGuid();
        var card = Creature("Grizzly Bears", 2, 2);
        Visible(("CardMovedEvent", new { cardId = alias, from = "Library", to = "Battlefield", cardName = "Face-down permanent" }),
            ("PermanentTurnedFaceUp", new { faceDownId = alias, cardId = card.InstanceId }));
        _vm.Log.Last().Text.Should().Be("A permanent is turned face up");
        _session.State = State(Me, Player(Me, "Alice"), Player(Bot, "Bot", battlefield: Zone(card)));
        _session.Event("PriorityReceivedEvent", new { playerId = Bot });
        _vm.Pump();
        _vm.Log.Where(l => !l.IsMinor).Select(l => l.Text).Should().Equal(
            "Face-down permanent enters the battlefield", "Grizzly Bears is turned face up");
    }

    // CR 708.8: an engine that keeps one object per card tells its controller the same id before and after.
    [Fact]
    public void AControllersTurnUp_UnderTheIdItAlreadyKnew_IsNamedByTheCard()
    {
        var card = Creature("Grizzly Bears", 2, 2);
        _session.State = State(Me, Player(Me, "Alice", battlefield: Zone(card)), Player(Bot, "Bot"));

        Visible(("CardMovedEvent", new { cardId = card.InstanceId, from = "Library", to = "Battlefield", cardName = "Face-down permanent" }),
                ("PermanentTurnedFaceUp", new { faceDownId = Guid.NewGuid(), cardId = card.InstanceId }))
            .Should().Equal("Face-down permanent enters the battlefield", "Grizzly Bears is turned face up");
    }

    [Fact]
    public void AControllersTurnUp_UnderTheSameId_ALaterSnapshotNames()
    {
        var card = Creature("Grizzly Bears", 2, 2);
        var faceDown = Creature("Face-down permanent", 2, 2) with { InstanceId = card.InstanceId, IsFaceDown = true };
        _session.State = State(Me, Player(Me, "Alice", battlefield: Zone(faceDown)), Player(Bot, "Bot"));
        Visible(("CardMovedEvent", new { cardId = card.InstanceId, from = "Library", to = "Battlefield", cardName = "Face-down permanent" }),
            ("PermanentTurnedFaceUp", new { faceDownId = Guid.NewGuid(), cardId = card.InstanceId }));
        _vm.Log.Last().Text.Should().Be("A permanent is turned face up", "the snapshot still shows it face down");

        _session.State = State(Me, Player(Me, "Alice", graveyard: Zone(card)), Player(Bot, "Bot"));
        _session.Event("PriorityReceivedEvent", new { playerId = Bot });
        _vm.Pump();

        _vm.Log.Where(l => !l.IsMinor).Select(l => l.Text).Should().Equal(
            "Face-down permanent enters the battlefield", "Grizzly Bears is turned face up");
    }

    [Fact]
    public void ATurnedUpPermanentTheViewerHasNoNameFor_IsSaidWithoutOne()
    {
        Visible(("PermanentTurnedFaceUp", new { faceDownId = Guid.NewGuid(), cardId = Guid.NewGuid() }))
            .Should().Equal("A permanent is turned face up");
    }
}
