using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>#93: <see cref="PromptReach"/> says when a person could not answer a prompt with the
/// controls on screen, naming the prompt kind, the card, the unreachable choice and its zone.</summary>
public class PromptReachTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Bot = Guid.NewGuid();

    private static CardSnapshotDto Card(string name) => new(Guid.NewGuid(), name, "{R}", ["Instant"], null, null, false, false, []);

    private static ZoneDto Z(params CardSnapshotDto[] cards) => new(cards.ToList());

    private static readonly CardSnapshotDto TheirBolt = Card("Lightning Bolt") with { Zone = "Graveyard", OwnerId = Bot };
    private static readonly CardSnapshotDto MyLibraryCard = Card("Thoughtseize");
    private static readonly CardSnapshotDto MyHandCard = Card("Fatal Push");

    private static GameStateDto State(params StackObjectDto[] stack) => new(Guid.NewGuid(), 4, "PreCombatMain", Me,
        [
            new PlayerDto(Me, "You", 20, false, ManaPoolDto.Empty, Z(MyHandCard), Z(), Z(), Z(MyLibraryCard), Z()),
            new PlayerDto(Bot, "Bot — Burn", 20, false, ManaPoolDto.Empty, Z(), Z(), Z(TheirBolt), Z(), Z()),
        ],
        stack, Me, Seq: 1);

    private static IReadOnlyList<Unreachable> Check(PromptDto dto, GameStateDto? state = null)
    {
        state ??= State();
        var prompt = PromptClassifier.Classify(dto);
        return PromptReach.Check(prompt, MatchViewBuilder.Build(state, Me, prompt), state);
    }

    private static PromptDto Dto(params string[] kinds) => new(Guid.NewGuid(), Me, kinds);

    [Fact]
    public void ACardNameIsReachableEvenWithoutSuggestions()
    {
        var raw = Dto(nameof(ChooseCardNameCommand)) with
        {
            CardNameView = new CardNameViewDto("Choose a card name", [], false, "Pithing Needle"),
        };
        PromptSurfaces.For(PromptClassifier.Classify(raw)).Should().Be(PromptSurface.CardName);
        Check(raw).Should().BeEmpty();
    }

    [Fact]
    public void ATargetInTheOpponentsGraveyard_IsReachable()
    {
        Check(Dto(nameof(ChooseTargetsCommand)) with { Candidates = [TheirBolt] }).Should().BeEmpty();
    }

    [Fact]
    public void ATargetWithNoHome_IsNamedWithItsKindCardAndZone()
    {
        var state = State(new StackObjectDto(Guid.NewGuid(), "ActivatedAbility", Me, "Agatha's Soul Cauldron"));
        var problems = Check(Dto(nameof(ChooseTargetsCommand)) with { Candidates = [MyLibraryCard] }, state);

        var p = problems.Should().HaveCount(2).And.Subject.First();
        p.Should().Be(new Unreachable("Targets", "Agatha's Soul Cauldron", "Thoughtseize", "Library of You"));
        p.ToString().Should().Be("Targets prompt for Agatha's Soul Cauldron: Thoughtseize (Library of You) has no clickable home");
        // Its only candidate is unreachable and it cannot be cancelled: nothing on screen answers it.
        problems[1].Choice.Should().Be(PromptReach.NoAction);
    }

    // Twenty Treasure tokens, any of which may be picked: piled, only the top one and the sliver
    // behind it have a control.
    private static (PromptDto Dto, GameStateDto State) Treasures()
    {
        var tokens = Enumerable.Range(0, 20).Select(_ => Card("Treasure") with { Types = ["Artifact"], IsToken = true }).ToArray();
        var state = State();
        state = state with { Players = [state.Players[0] with { Battlefield = Z(tokens) }, state.Players[1]] };
        return (Dto(nameof(ChooseTargetsCommand)) with { Candidates = tokens }, state);
    }

    [Fact]
    public void EveryMemberOfAPile_IsReachable()
    {
        var (dto, state) = Treasures();
        Check(dto, state).Should().BeEmpty();
    }

    [Fact]
    public void APileWhosePicksStayInIt_IsReported()
    {
        var (dto, state) = Treasures();
        var prompt = PromptClassifier.Classify(dto);

        // The board as it was: what is picked did not leave the pile.
        var problems = PromptReach.Check(prompt, MatchViewBuilder.Build(state, Me, prompt), state,
            (row, _) => LandGroups.Group(row));

        problems.Should().HaveCount(18);
        problems[0].ToString().Should().EndWith("Treasure (under a pile on the Battlefield of You) has no clickable home");
    }

    [Fact]
    public void AnUpToTargetWithNoHomedCandidate_StillHasAnAction_NoTarget()
    {
        // #116: "up to one target" (CR 115.1b) is answered with no target from the panel.
        Check(Dto(nameof(ChooseTargetsCommand)) with { Candidates = [MyLibraryCard], TargetsView = new TargetsViewDto(0, 1, 0, 1) })
            .Should().ContainSingle().Which.Choice.Should().Be("Thoughtseize");
    }

    [Fact]
    public void ACancellableCast_AlwaysHasAnAction()
    {
        Check(Dto(nameof(ChooseTargetsCommand), nameof(CancelCastCommand)) with { Candidates = [MyLibraryCard] })
            .Should().ContainSingle().Which.Choice.Should().Be("Thoughtseize");
    }

    [Fact]
    public void AnUnknownPrompt_HasNoAction()
    {
        Check(Dto("SomeFutureCommand")).Should().ContainSingle().Which.Choice.Should().Be(PromptReach.NoAction);
    }

    [Fact]
    public void Choices_ValueOptionsAreListRows_AndARequiredPickNeedsEnoughHomes()
    {
        var values = Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = [new ChoiceOptionDto(Guid.NewGuid(), "Value", "Red"), new ChoiceOptionDto(Guid.NewGuid(), "Value", "Blue")],
        };
        Check(values).Should().BeEmpty();

        // Discard two from a hand of one: a hand pick that cannot be completed.
        var discard = Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickN", 2, 2),
            ChoiceOptions = [new ChoiceOptionDto(MyHandCard.InstanceId, "Card", "Fatal Push"), new ChoiceOptionDto(MyLibraryCard.InstanceId, "Card", "Thoughtseize")],
            Candidates = [MyHandCard, MyLibraryCard],
        };
        Check(discard).Should().BeEmpty("a card row draws every option it has a snapshot for");
    }

    [Fact]
    public void Priority_PassIsAlwaysThere_ButACastFromTheirGraveyardHasNoHome()
    {
        Check(Dto(nameof(PassPriorityCommand)) with { LegalActions = new LegalActionsDto([], [], []) }).Should().BeEmpty();
        Check(Dto(nameof(PassPriorityCommand)) with { LegalActions = new LegalActionsDto([], [TheirBolt.InstanceId], []) })
            .Should().ContainSingle().Which.Zone.Should().Be("Graveyard of Bot — Burn");
    }

    [Fact]
    public void ModesAndX_NeedSomethingChoosable()
    {
        Check(Dto(nameof(ChooseModeCommand)) with { ModeOptions = [new ModeOptionDto(0, "Deal 2", IsChoosable: false)] })
            .Should().ContainSingle().Which.Choice.Should().Be(PromptReach.NoAction);
        Check(Dto(nameof(ChooseXCommand)) with { MinX = 0, MaxX = 3 }).Should().BeEmpty();
    }
}
