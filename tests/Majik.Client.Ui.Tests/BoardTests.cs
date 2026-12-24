using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

public class BoardTests
{
    [Fact]
    public void Lands_Identical_StackTogether_TappedAndUntappedInSeparatePiles()
    {
        // Round 8 (#34): tapped identical lands pile too, apart from the untapped ones.
        var groups = LandGroups.Group([
            Make.Card("Mountain"), Make.Card("Mountain"), Make.Card("Mountain", tapped: true),
            Make.Card("Steam Vents"), Make.Card("Mountain"), Make.Card("Mountain", tapped: true)]);

        groups.Select(g => (g.Top.Name, g.Top.Tapped, g.Count)).Should().Equal(
            ("Mountain", false, 3), ("Mountain", true, 2), ("Steam Vents", false, 1));
    }

    [Fact]
    public void HalfRow_IdenticalTokens_PileWithACount_EachKeepsItsId()
    {
        // #34: three untapped Clues are one tile "x3"; the tapped ones another pile; a Treasure alone.
        var clues = Enumerable.Range(0, 3).Select(_ => Make.Card("Clue") with { IsToken = true }).ToList();
        var tapped = Make.Card("Clue", tapped: true) with { IsToken = true };
        var groups = LandGroups.Group([.. clues, tapped, Make.Card("Treasure") with { IsToken = true },
            tapped with { InstanceId = Guid.NewGuid() }]);
        groups.Select(g => (g.Top.Name, g.Count)).Should().Equal(("Clue", 3), ("Clue", 2), ("Treasure", 1));
        groups[0].Members.Select(m => m.InstanceId).Should().Equal(clues.Select(c => c.InstanceId), "a prompt can still pick any one");
    }

    [Fact]
    public void ATokenCopyHasItsOwnPileAndTextOnlyFace()
    {
        var land = Make.Card("Forest");
        var copy = land with { InstanceId = Guid.NewGuid(), IsToken = true };
        var cards = new Make.Cards(new CardInfo("Forest", "", "Basic Land — Forest", "", null, null));

        LandGroups.Group([land, copy]).Select(g => g.Top.InstanceId).Should().Equal(land.InstanceId, copy.InstanceId);
        CardFace.From(land, cards).ImageName.Should().Be("Forest");
        var tokenFace = CardFace.From(copy, cards);
        tokenFace.IsToken.Should().BeTrue();
        tokenFace.StateNote.Should().Be("Token");
        tokenFace.ImageName.Should().BeNull();

        var faceDown = CardFace.From(copy with { Name = "(face down)", IsFaceDown = true }, cards);
        faceDown.IsHidden.Should().BeTrue();
        faceDown.Peek.Should().BeNull();
        faceDown.IsToken.Should().BeTrue();
    }

    [Fact]
    public void ATokenWhoseNameSaysSo_HasNoTokenLabel()
    {
        // CR 111.4: "Treasure Token". In a small window its name takes two lines and leaves the label no room.
        var cards = new Make.Cards();
        var treasure = CardFace.From(Make.Card("Treasure Token") with { IsToken = true }, cards);
        treasure.IsToken.Should().BeTrue();
        treasure.HasTokenLabel.Should().BeFalse();
        treasure.StateNote.Should().BeNull();
        CardFace.From(Make.Card("Ragavan") with { IsToken = true }, cards).HasTokenLabel.Should().BeTrue("a stated name does not say it");
        CardFace.From(Make.Card("Forest"), cards).HasTokenLabel.Should().BeFalse();
        CardFace.From(Make.Card("(face down)") with { IsToken = true, IsFaceDown = true }, cards).HasTokenLabel.Should().BeTrue();
    }

    [Fact]
    public void APlaneswalkersLoyalty_IsItsPlaque_NotACounterBadge()
    {
        // CR 306.5b: the state projects loyalty as a "Loyalty" counter; it is the walker's number.
        var walker = Make.Card("Karn, the Great Creator", land: false, counters: new() { ["Loyalty"] = 4, ["Oil"] = 1 });
        var face = CardFace.From(walker, new Make.Cards());
        face.CurrentLoyalty.Should().Be(4);
        face.Counters.Should().Be("Oil ×1");
    }

    [Fact]
    public void ACreaturePlaneswalker_ShowsItsPowerToughness_AndItsLoyalty_BothFirstClass()
    {
        // #35: P/T on the plaque and loyalty on its own shield beside it, never a generic counter.
        var kaito = Make.Card("Kaito, Bane of Nightmares", land: false, power: 3, toughness: 4, counters: new() { ["Loyalty"] = 4, ["Stun"] = 1 });
        var face = CardFace.From(kaito, new Make.Cards());
        face.PowerToughness.Should().Be("3/4");
        face.CurrentLoyalty.Should().Be(4);
        face.LoyaltyBesidePlaque.Should().BeTrue();
        face.Counters.Should().Be("Stun ×1");
    }

    [Fact]
    public void APlaneswalkerOnly_HasLoyaltyOnItsPlaque_NotBesideIt()
    {
        var kaito = Make.Card("Kaito, Bane of Nightmares", land: false, counters: new() { ["Loyalty"] = 5 });
        var face = CardFace.From(kaito, new Make.Cards());
        face.PowerToughness.Should().BeNull();
        face.CurrentLoyalty.Should().Be(5);
        face.LoyaltyBesidePlaque.Should().BeFalse();
        face.Counters.Should().BeNull();
    }

    [Fact]
    public void Picked_LeaveTheirPile_ForOneOfTheirOwn_RightOfTheRest()
    {
        var treasures = Enumerable.Range(0, 7).Select(_ => Make.Card("Treasure") with { IsToken = true }).ToList();
        var picked = new HashSet<Guid> { treasures[0].InstanceId, treasures[3].InstanceId, treasures[6].InstanceId };

        var groups = LandGroups.Group([.. treasures, Make.Card("Forest")], picked.Contains);

        groups.Select(g => (g.Top.Name, g.Chosen, g.Label)).Should().Equal(
            ("Treasure", false, "×4"), ("Treasure", true, "3 of 7"), ("Forest", false, ""));
        // The top of the rest is the next one not picked: a click takes it.
        groups[0].Top.InstanceId.Should().Be(treasures[1].InstanceId);
    }

    [Fact]
    public void APileBeingPickedFrom_HoldsBothPlaces_WhateverIsPicked()
    {
        var treasures = Enumerable.Range(0, 3).Select(_ => Make.Card("Treasure") with { IsToken = true }).ToList();
        var forest = Make.Card("Forest");

        List<(string, bool, int)> Places(int picked)
        {
            var chosen = treasures.Take(picked).Select(c => c.InstanceId).ToHashSet();
            var groups = LandGroups.Group([.. treasures, forest], chosen.Contains);
            return LandGroups.Places(groups, g => g.Top.Name == "Treasure")
                .Select(p => (p.Pile.Top.Name, p.Empty, p.Layers)).ToList();
        }

        Places(0).Should().Equal(("Treasure", false, 2), ("Treasure", true, 2), ("Forest", false, 1));
        Places(1).Should().Equal(("Treasure", false, 2), ("Treasure", false, 2), ("Forest", false, 1));
        Places(3).Should().Equal(("Treasure", true, 2), ("Treasure", false, 2), ("Forest", false, 1));
    }

    [Fact]
    public void PermanentsThatDiffer_DoNotShareAPile()
    {
        var clue = Make.Card("Clue") with { IsToken = true };
        CardView Another() => clue with { InstanceId = Guid.NewGuid() };
        var targeted = Another();

        LandGroups.Group(
        [
            clue, Another() with { Tapped = true }, Another() with { Counters = new Dictionary<string, int> { ["Charge"] = 1 } },
            Another() with { Attached = [Make.Card("Splicer's Skill")] }, Another() with { Keywords = ["Hexproof"] },
            Another() with { Facts = "someone else's" }, targeted, Another(),
        ], mark: id => id == targeted.InstanceId ? "a spell" : null).Select(g => g.Count).Should().Equal(2, 1, 1, 1, 1, 1, 1);
        LandGroups.Group([Make.Card("Ox", land: false) with { SummoningSick = true }, Make.Card("Ox", land: false)])
            .Should().HaveCount(2, "a creature that came in this turn differs (CR 302.6)");
    }

    [Fact]
    public void Lands_DifferentHighlight_OrCounters_DoNotStack()
    {
        var groups = LandGroups.Group([
            Make.Card("Forest"), Make.Card("Forest", highlight: CardHighlight.Selectable),
            Make.Card("Forest", counters: new() { ["Time"] = 1 })]);
        groups.Should().HaveCount(3);
    }

    [Theory]
    [InlineData("Upkeep", 0)]
    [InlineData("PreCombatMain", 2)]
    [InlineData("DeclareBlockers", 3)]
    [InlineData("CombatDamage", 3)]
    [InlineData("PostCombatMain", 4)]
    [InlineData("Cleanup", 5)]
    [InlineData("Untap", -1)]
    [InlineData(null, -1)]
    public void PhaseTrack_MapsEngineSteps(string? phase, int segment) =>
        PhaseTrack.SegmentOf(phase).Should().Be(segment);

    [Fact]
    public void CardFace_UsesPrintedText_AndSnapshotStats()
    {
        var cards = new Make.Cards(new CardInfo("Goblin Guide", "{R}", "Creature — Goblin Scout", "Haste", "2", "2"));
        var face = CardFace.From(Make.Card("Goblin Guide", land: false, power: 3, toughness: 2,
            counters: new() { ["+1/+1"] = 1 }), cards);

        face.TypeLine.Should().Be("Creature — Goblin Scout");
        face.RulesText.Should().Be("Haste");
        face.PowerToughness.Should().Be("3/2", "current P/T comes from the snapshot");
        face.Counters.Should().Be("+1/+1 ×1");
        face.ImageName.Should().Be("Goblin Guide");
    }

    [Fact]
    public void CardFace_CarriesItsPaintedFrameTint_AndPrintedStats()
    {
        var cards = new Make.Cards(
            new CardInfo("Goblin Guide", "{R}", "Creature — Goblin Scout", "Haste", "2", "2") { Colors = "R", ColorIdentity = "R" },
            new CardInfo("Steam Vents", "", "Land — Island Mountain", "", null, null) { ColorIdentity = "UR" },
            new CardInfo("Karn, the Great Creator", "{4}", "Legendary Planeswalker — Karn", "", null, null) { Loyalty = 5 });

        var guide = CardFace.From(Make.Card("Goblin Guide", land: false, power: 3, toughness: 2), cards);
        guide.Tint.Should().Be(new FrameTint(FrameKind.Mono, "R"));
        guide.PrintedPowerToughness.Should().Be("2/2");
        guide.PowerToughness.Should().Be("3/2");

        CardFace.FromName("Steam Vents", cards).Tint.Should().Be(new FrameTint(FrameKind.Land, "UR"));
        CardFace.FromName("Karn, the Great Creator", cards).Loyalty.Should().Be(5);
        CardFace.FromName("Karn, the Great Creator", cards).Tint.Kind.Should().Be(FrameKind.Colourless);
    }

    [Fact]
    public void CardFace_FaceDown_IsABackWithItsStats_AndNoName()
    {
        // The opponent's DTO: only what CR 708.2 allows. The pool has a card named nothing like it.
        var cards = new Make.Cards(new CardInfo("Gurmag Angler", "{6}{B}", "Creature — Zombie Fish", "Delve", "5", "5"));
        var masked = Make.Card("Face-down permanent", land: false, power: 2, toughness: 2) with { IsFaceDown = true, ManaCost = "" };

        var face = CardFace.From(masked, cards);

        face.IsHidden.Should().BeTrue("it renders as a card back");
        face.IsFaceDown.Should().BeTrue();
        face.Name.Should().BeEmpty();
        face.ImageName.Should().BeNull();
        face.PowerToughness.Should().Be("2/2");
        face.Peek.Should().BeNull();
    }

    [Fact]
    public void CardFace_FaceDown_ForItsController_PeeksAtTheRealCard()
    {
        var cards = new Make.Cards(new CardInfo("Gurmag Angler", "{6}{B}", "Creature — Zombie Fish", "Delve", "5", "5"));
        var real = Make.Card("Gurmag Angler", land: false, power: 5, toughness: 5);
        var mine = Make.Card("Face-down permanent", land: false, power: 2, toughness: 2) with { IsFaceDown = true, FaceDownCard = real };

        var face = CardFace.From(mine, cards);

        face.IsHidden.Should().BeTrue();
        face.PowerToughness.Should().Be("2/2", "the board shows what it is now, a 2/2");
        face.Peek!.Name.Should().Be("Gurmag Angler");
        face.Peek.ImageName.Should().Be("Gurmag Angler");
    }

    // CR 708.5: what the controller reads of their face-down card comes from the card's printed data, so it
    // stays whether or not the engine lists the card's abilities and keywords on faceDownCard.
    [Fact]
    public void CardFace_FaceDown_ForItsController_ReadsTheCardsTextWithNoAbilitiesListed()
    {
        var cards = new Make.Cards(new CardInfo("Gurmag Angler", "{6}{B}", "Creature — Zombie Fish", "Delve", "5", "5"));
        var real = Make.Card("Gurmag Angler", land: false, power: 5, toughness: 5) with { Abilities = [], Keywords = null };
        var mine = Make.Card("Face-down permanent", land: false, power: 2, toughness: 2) with { IsFaceDown = true, FaceDownCard = real };

        var peek = CardFace.From(mine, cards).Peek!;

        peek.RulesText.Should().Be("Delve");
        peek.TypeLine.Should().Be("Creature — Zombie Fish");
        peek.PowerToughness.Should().Be("5/5");
    }

    [Fact]
    public void CardFace_Hidden_HasNoImage()
    {
        var hidden = Make.Card("(hidden)", id: Guid.Empty);
        CardFace.From(hidden, new Make.Cards()).Should().Be(CardFace.Hidden);
    }

    [Fact]
    public void CardFace_Ability_OnTheStack_IsAPlainFrame()
    {
        var item = new StackItemView(Guid.NewGuid(), "TriggeredAbility", Make.Me, "Soul-Scar Mage trigger", false);
        var face = CardFace.ForStackItem(item, new Make.Cards());
        face.Name.Should().Be("Soul-Scar Mage trigger", "the description survives when a small frame drops its rules text");
        face.TypeLine.Should().Be("Triggered ability");
        face.ImageName.Should().BeNull();
    }

    [Fact]
    public void CardFace_Ability_WithItsSourceCard_ShowsTheSourceUnderTheAbility()
    {
        var falls = Make.Card("Thundering Falls");
        var item = new StackItemView(Guid.NewGuid(), "TriggeredAbility", Make.Bot, "Thundering Falls trigger", false, [], SourceCardId: falls.InstanceId,
            RulesText: "When this land enters, surveil 1.");
        var cards = new Make.Cards(new CardInfo("Thundering Falls", "", "Land — Island Mountain", "When this land enters, surveil 1.", null, null));

        var face = CardFace.ForStackItem(item, cards, falls);

        face.Name.Should().Be("Thundering Falls trigger");
        face.TypeLine.Should().Be("Triggered ability");
        face.RulesText.Should().Be("When this land enters, surveil 1.", "the ability's own text, from the stack entry");
        face.ImageName.Should().BeNull("the node is the ability, not the card");
        face.Source.Should().NotBeNull();
        face.Source!.ImageName.Should().Be("Thundering Falls");
        face.Source.RulesText.Should().Be("When this land enters, surveil 1.", "the enlarged preview shows the source's printed text");
    }

    [Fact]
    public void CardFace_Ability_WithAHiddenSource_HasNoSource()
    {
        var hidden = Make.Card("Thundering Falls", id: Guid.Empty);
        var item = new StackItemView(Guid.NewGuid(), "TriggeredAbility", Make.Bot, "Triggered ability", false, [], SourceCardId: hidden.InstanceId);
        CardFace.ForStackItem(item, new Make.Cards(), hidden).Source.Should().BeNull();
    }

    // Fixed colour meaning: gold = actionable, ember = attacking, green = assigned blocker; cyan
    // only for targets (what an armed blocker may block).
    [Fact]
    public void CombatGlow_EligibleIsGold_DeclaredIsEmber_AssignedIsGreen()
    {
        CombatGlow.Attacker(declared: false).Should().Be(CardGlow.Playable);
        CombatGlow.Attacker(declared: true).Should().Be(CardGlow.Attacking);
        CombatGlow.Blocker(assigned: false).Should().Be(CardGlow.Playable);
        CombatGlow.Blocker(assigned: true).Should().Be(CardGlow.Blocking);
        CombatGlow.AttackerToBlock.Should().Be(CardGlow.Selectable);
        var bear = Make.Card("Bear", land: false, highlight: CardHighlight.Playable);
        CardVisuals.Default(bear, BoardZone.Battlefield, InteractionTests.Prompt("attackers")).Glow.Should().Be(CardGlow.Playable);
    }

    [Fact]
    public void DeckSummary_CountsAndColours_ComeFromTheList()
    {
        var cards = new Make.Cards(
            new CardInfo("Mountain", "", "Basic Land — Mountain", "", null, null),
            new CardInfo("Goblin Guide", "{R}", "Creature — Goblin Scout", "", "2", "2"),
            new CardInfo("Lightning Helix", "{R}{W}", "Instant", "", null, null),
            new CardInfo("Boros Charm", "{R/W}{R/W}", "Instant", "", null, null));
        var list = new[] { "Mountain", "Mountain", "Goblin Guide", "Lightning Helix", "Boros Charm", "Mystery" };

        var s = DeckSummary.From("Burn", list, cards);

        (s.CardCount, s.Lands, s.Creatures, s.Others).Should().Be((6, 2, 1, 3));
        s.Colours.Should().Be("WR");
        s.Entries.First().Name.Should().Be("Goblin Guide", "creatures list first");
        s.Entries.Last().Name.Should().Be("Mountain", "lands list last");
    }
}

public class CardVisualsTests
{
    [Fact]
    public void Playable_IsGold_ButManaOnlyLandsDoNotGlow()
    {
        var spell = Make.Card("Lava Dart", land: false, highlight: Majik.Client.Presentation.Match.CardHighlight.Playable);
        var land = Make.Card("Mountain", highlight: Majik.Client.Presentation.Match.CardHighlight.Playable,
            activatable: [Make.Ability("Mana")]);
        var prompt = Make.Priority();

        Majik.Client.Ui.Board.CardVisuals.Default(spell, Majik.Client.Ui.Board.BoardZone.Hand, prompt).Glow
            .Should().Be(Majik.Client.Ui.Board.CardGlow.Playable);
        Majik.Client.Ui.Board.CardVisuals.Default(land, Majik.Client.Ui.Board.BoardZone.Battlefield, prompt).Glow
            .Should().Be(Majik.Client.Ui.Board.CardGlow.None);
    }

    [Fact]
    public void Dimmed_TappedPermanents_AndUnplayableHandCardsDuringAPrompt()
    {
        var tapped = Make.Card("Mountain", tapped: true);
        var hand = Make.Card("Expressive Iteration", land: false);
        Majik.Client.Ui.Board.CardVisuals.Default(tapped, Majik.Client.Ui.Board.BoardZone.Battlefield, null).Dim.Should().BeTrue();
        Majik.Client.Ui.Board.CardVisuals.Default(hand, Majik.Client.Ui.Board.BoardZone.Hand, Make.Priority()).Dim.Should().BeTrue();
        Majik.Client.Ui.Board.CardVisuals.Default(hand, Majik.Client.Ui.Board.BoardZone.Hand, null).Dim.Should().BeFalse();
    }

    [Fact]
    public void ATappedPermanent_IsDimmedOnlySlightly_AndAPickDimsFully()
    {
        // Tapped means rotated; it must stay recognisable (mockup .dim is for the card under a stack).
        var tapped = Make.Card("Mountain", tapped: true);
        Majik.Client.Ui.Board.CardVisuals.Default(tapped, Majik.Client.Ui.Board.BoardZone.Battlefield, null).Slight.Should().BeTrue();
        var target = new Majik.Client.Presentation.Prompts.AttackersPrompt(Make.Dto("DeclareAttackersCommand"), [Guid.NewGuid()]);
        Majik.Client.Ui.Board.CardVisuals.Default(tapped, Majik.Client.Ui.Board.BoardZone.Battlefield, target).Slight.Should().BeFalse();
    }
}
