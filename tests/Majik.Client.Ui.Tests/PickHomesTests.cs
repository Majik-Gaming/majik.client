using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>#92 (class): every legal candidate of a target or card-choice prompt has a clickable home
/// on screen: on the board (battlefield, hand, stack, a player) or in a lit pile (either player's
/// graveyard or exile) whose fan holds it. Built through the real classifier and view builder.</summary>
public class PickHomesTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();

    private static CardSnapshotDto Card(string name, params string[] types) =>
        new(Guid.NewGuid(), name, "{R}", types.Length == 0 ? ["Instant"] : types, null, null, false, false, []);

    private static CardSnapshotDto In(string zone, Guid owner, CardSnapshotDto card) => card with { Zone = zone, OwnerId = owner };

    private static ZoneDto Z(params CardSnapshotDto[] cards) => new(cards.ToList());

    /// <summary>A board with one named card in each zone of each player, and the given stack.</summary>
    private sealed class Board
    {
        public CardSnapshotDto MyField = In("Battlefield", Me, Card("Agatha's Soul Cauldron", "Artifact")),
            MyHand = In("Hand", Me, Card("Fatal Push")), MyGrave = In("Graveyard", Me, Card("Consider")),
            MyExile = In("Exile", Me, Card("Ephemerate")), MyLibrary = In("Library", Me, Card("Thoughtseize")),
            TheirField = In("Battlefield", Bot, Card("Goblin Guide", "Creature")), TheirGrave = In("Graveyard", Bot, Card("Lightning Bolt")),
            TheirExile = In("Exile", Bot, Card("Rift Bolt", "Sorcery")), TheirHandRevealed = In("Hand", Bot, Card("Lava Spike", "Sorcery"));
        public StackObjectDto Spell = new(Guid.NewGuid(), "Spell", Bot, "Boros Charm");

        public GameStateDto State(bool revealTheirHand = false) => new(Guid.NewGuid(), 4, "PreCombatMain", Me,
            [
                new PlayerDto(Me, "You", 20, false, ManaPoolDto.Empty, Z(MyHand), Z(MyField), Z(MyGrave), Z(MyLibrary), Z(MyExile)),
                new PlayerDto(Bot, "Bot — Burn", 20, false, ManaPoolDto.Empty,
                    revealTheirHand ? Z(TheirHandRevealed) : Z(new CardSnapshotDto(Guid.Empty, "(hidden)", "", [], null, null, false, false, [])),
                    Z(TheirField), Z(TheirGrave), Z(), Z(TheirExile)),
            ],
            [Spell], Me, Seq: 1);
    }

    private static PromptDto Dto(params string[] kinds) => new(Guid.NewGuid(), Me, kinds);

    private static (PromptModel Prompt, MatchView View) Build(GameStateDto state, PromptDto dto)
    {
        var prompt = PromptClassifier.Classify(dto);
        return (prompt, MatchViewBuilder.Build(state, Me, prompt));
    }

    private static PromptDto Targets(params CardSnapshotDto[] cards) =>
        Dto(nameof(ChooseTargetsCommand)) with { Label = "target card from a graveyard", Candidates = cards.ToList() };

    [Fact]
    public void Cauldron_TargetInTheOpponentsGraveyard_LivesInTheirLitGravePile()
    {
        // The owner's stuck game: Agatha's Soul Cauldron, "exile target card from a graveyard",
        // whose only legal target is a Lightning Bolt in the bot's graveyard.
        var b = new Board();
        var (prompt, view) = Build(b.State(), Targets(b.TheirGrave));

        PickHomes.Unhomed(prompt, view).Should().BeEmpty();
        PickHomes.HomeOf(b.TheirGrave.InstanceId, prompt, view).Should().Be(
            new PickHome(b.TheirGrave.InstanceId, PickHomeKind.Pile, Bot, PickHomes.Graveyard));
        PickHomes.InPile(prompt, view, Bot, PickHomes.Graveyard).Should().Equal(b.TheirGrave.InstanceId);
        PickHomes.InPile(prompt, view, Me, PickHomes.Graveyard).Should().BeEmpty();
        PickHomes.InPile(prompt, view, Bot, PickHomes.Exile).Should().BeEmpty();
        PickHomes.LitPiles(prompt, view).Should().Equal((Bot, PickHomes.Graveyard, 1));
        PickHomes.TargetHint((TargetsPrompt)prompt, view).Should().Be("The legal targets are in the lit Bot's Grave pile: open it to choose.");
        // The view lights the card too (the viewer's tile reads the same highlight).
        view.Opponent.Graveyard.Single().Highlight.Should().Be(CardHighlight.Selectable);
    }

    [Fact]
    public void OnBoardCandidates_AreTheBoardHomedOnes_PilesLeftToTheirViewer()
    {
        // #102: the click-driven autoplay checks exactly these against the real BoardView's nodes.
        var b = new Board();
        var dto = Targets(b.MyField, b.MyHand, b.MyGrave, b.TheirField, b.TheirExile) with
        {
            PlayerCandidates = [new PlayerCandidateDto(Bot, "Bot", 20)],
            StackCandidates = [new StackCandidateDto(b.Spell.Id, "Boros Charm", Bot, "Spell")],
        };
        var (prompt, view) = Build(b.State(), dto);

        PickHomes.OnBoardCandidates(prompt, view).Should().BeEquivalentTo(
            [b.MyField.InstanceId, b.MyHand.InstanceId, b.TheirField.InstanceId, Bot, b.Spell.Id]);
    }

    [Fact]
    public void EveryZoneATargetCanBeIn_HasAHome_OnTheBoardOrInALitPile()
    {
        var b = new Board();
        var all = new[] { b.MyField, b.MyHand, b.MyGrave, b.MyExile, b.TheirField, b.TheirGrave, b.TheirExile };
        var dto = Targets(all) with
        {
            PlayerCandidates = [new PlayerCandidateDto(Me, "You", 20), new PlayerCandidateDto(Bot, "Bot", 20)],
            StackCandidates = [new StackCandidateDto(b.Spell.Id, "Boros Charm", Bot, "Spell")],
        };
        var (prompt, view) = Build(b.State(), dto);

        PickHomes.Unhomed(prompt, view).Should().BeEmpty();
        PickHomes.Candidates(prompt).Should().HaveCount(all.Length + 3);
        Home(b.MyField).Should().Be(PickHomeKind.Board);
        Home(b.MyHand).Should().Be(PickHomeKind.Board);
        Home(b.TheirField).Should().Be(PickHomeKind.Board);
        PickHomes.HomeOf(Me, prompt, view).Kind.Should().Be(PickHomeKind.Board);
        PickHomes.HomeOf(b.Spell.Id, prompt, view).Kind.Should().Be(PickHomeKind.Board);
        PickHomes.InPile(prompt, view, Me, PickHomes.Graveyard).Should().Equal(b.MyGrave.InstanceId);
        PickHomes.InPile(prompt, view, Me, PickHomes.Exile).Should().Equal(b.MyExile.InstanceId);
        PickHomes.InPile(prompt, view, Bot, PickHomes.Graveyard).Should().Equal(b.TheirGrave.InstanceId);
        PickHomes.InPile(prompt, view, Bot, PickHomes.Exile).Should().Equal(b.TheirExile.InstanceId);
        PickHomes.TargetHint((TargetsPrompt)prompt, view).Should().StartWith("Everything outlined in blue is a legal target; open the lit ");

        PickHomeKind Home(CardSnapshotDto c) => PickHomes.HomeOf(c.InstanceId, prompt, view).Kind;
    }

    [Fact]
    public void ARevealedCardInTheOpponentsHand_IsOnTheBoard_AHiddenOrLibraryCardHasNoHome()
    {
        var b = new Board();
        var (revealed, view) = Build(b.State(revealTheirHand: true), Targets(b.TheirHandRevealed));
        PickHomes.Unhomed(revealed, view).Should().BeEmpty();

        // A candidate nowhere on screen (a library card) is what the guard catches.
        var (library, view2) = Build(b.State(), Targets(b.MyLibrary));
        PickHomes.Unhomed(library, view2).Should().ContainSingle().Which.Id.Should().Be(b.MyLibrary.InstanceId);
    }

    [Fact]
    public void Priority_CastsFromYourPilesAreLitGold_FromTheirPilesHaveNoHome()
    {
        var b = new Board();
        var dto = Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [b.MyHand.InstanceId, b.MyGrave.InstanceId], [],
                [new CastOptionDto("flashback:x", b.MyGrave.InstanceId, "Graveyard", "Flashback", "{1}{U}", "Flashback")]),
        };
        var (prompt, view) = Build(b.State(), dto);
        PickHomes.Unhomed(prompt, view).Should().BeEmpty();
        PickHomes.InPile(prompt, view, Me, PickHomes.Graveyard).Should().Equal(b.MyGrave.InstanceId);
        PickHomes.InPile(prompt, view, Bot, PickHomes.Graveyard).Should().BeEmpty();

        var (theirs, view2) = Build(b.State(), Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [b.TheirGrave.InstanceId], []),
        });
        PickHomes.Unhomed(theirs, view2).Should().ContainSingle().Which.Id.Should().Be(b.TheirGrave.InstanceId);
    }

    [Fact]
    public void Priority_TheHintNamesALitPile()
    {
        var b = new Board();
        var (fromPile, view) = Build(b.State(), Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [b.MyGrave.InstanceId], []),
        });
        PriorityCopy.Hint((PriorityPrompt)fromPile, view with { Stack = [] }).Should().Be("Open your lit Grave pile to play from it, or pass.");
        PriorityCopy.Hint((PriorityPrompt)fromPile, view).Should().Be("Open your lit Grave pile to respond from it, or pass.");

        var (both, view2) = Build(b.State(), Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [b.MyHand.InstanceId, b.MyExile.InstanceId], []),
        });
        PriorityCopy.Hint((PriorityPrompt)both, view2 with { Stack = [] }).Should()
            .Be("Click a glowing card to play it, or pass. Your lit Exile pile has more.");
    }

    [Fact]
    public void TheTargetHint_PointsAtTheFanWhileItIsOpen()
    {
        var b = new Board();
        var (prompt, view) = Build(b.State(), Targets(b.TheirGrave, b.TheirField));

        PickHomes.TargetHint((TargetsPrompt)prompt, view, fanOpen: true).Should()
            .Be("Everything outlined in blue is a legal target, on the table and in the cards below. The lit pile puts the cards away.");
    }

    [Fact]
    public void CardChoices_AreInTheirModal_OrInYourHand()
    {
        var b = new Board();
        // A card choice of cards in a graveyard: the zone fan of that pile (#153).
        var row = Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = [new ChoiceOptionDto(b.TheirGrave.InstanceId, "Card", "Lightning Bolt")],
            Candidates = [b.TheirGrave],
        };
        var (choice, view) = Build(b.State(), row);
        PickHomes.Unhomed(choice, view).Should().BeEmpty();
        PickHomes.HomeOf(b.TheirGrave.InstanceId, choice, view).Should().Be(
            new PickHome(b.TheirGrave.InstanceId, PickHomeKind.Pile, Bot, PickHomes.Graveyard));

        // A choice of permanents: the modal row draws each from its snapshot.
        var (permanents, view1) = Build(b.State(), Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = [new ChoiceOptionDto(b.TheirField.InstanceId, "Card", "Goblin Guide")],
            Candidates = [b.TheirField],
        });
        PickHomes.HomeOf(b.TheirField.InstanceId, permanents, view1).Kind.Should().Be(PickHomeKind.Modal);

        // A discard from your hand is picked in the hand (HandPick).
        var discard = Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = [new ChoiceOptionDto(b.MyHand.InstanceId, "Card", "Fatal Push")],
            Candidates = [b.MyHand],
        };
        var (hand, view2) = Build(b.State(), discard);
        PickHomes.HomeOf(b.MyHand.InstanceId, hand, view2).Kind.Should().Be(PickHomeKind.Board);

        // A revealed-cards choice whose eligible card is not among the shown cards has no home.
        var reveal = Dto(nameof(ChooseFromRevealedCommand)) with
        {
            RevealView = new RevealView([b.MyHand], new HashSet<Guid> { b.MyLibrary.InstanceId }, false, "Choose a card"),
        };
        var (r, view3) = Build(b.State(), reveal);
        PickHomes.Unhomed(r, view3).Should().ContainSingle();
    }

    [Fact]
    public void PicksInHand_IsAnyPromptPickingAHandCardOnTheBoard_NotPriority()
    {
        var b = new Board();
        PromptDto Choice(CardSnapshotDto card) => Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = [new ChoiceOptionDto(card.InstanceId, "Card", card.Name)],
            Candidates = [card],
        };
        var (discard, view) = Build(b.State(), Choice(b.MyHand));
        PickHomes.PicksInHand(discard, view).Should().BeTrue();

        var (target, view1) = Build(b.State(), Targets(b.MyHand));
        PickHomes.PicksInHand(target, view1).Should().BeTrue();

        var (other, view2) = Build(b.State(), Targets(b.TheirGrave));
        PickHomes.PicksInHand(other, view2).Should().BeFalse();

        var (priority, view3) = Build(b.State(), Dto(nameof(PassPriorityCommand)) with { LegalActions = new LegalActionsDto([], [b.MyHand.InstanceId], []) });
        PickHomes.PicksInHand(priority, view3).Should().BeFalse();
        PickHomes.PicksInHand(null, view3).Should().BeFalse();
    }
}
