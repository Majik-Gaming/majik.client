using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>#153: which prompts open a graveyard or exile in the fan, how the cards are grouped and
/// whether the board stays live. Zones and owners come only from the candidates' snapshots.</summary>
public class ZoneFanTests
{
    private static readonly Guid Me = Make.Me;
    private static readonly Guid Bot = Make.Bot;

    private static CardSnapshotDto In(string name, string zone, Guid owner) =>
        Make.Snapshot(name) with { Zone = zone, OwnerId = owner };

    private static CardSnapshotDto Hidden(string zone, Guid owner) =>
        new(Guid.Empty, "(hidden)", "", [], null, null, false, false, [], Zone: zone, OwnerId: owner);

    private static ZoneDto Z(params CardSnapshotDto[] cards) => new(cards.ToList());

    private sealed class Table
    {
        public CardSnapshotDto Consider = In("Consider", "Graveyard", Me), Push = In("Fatal Push", "Graveyard", Me),
            Bolt = In("Lightning Bolt", "Graveyard", Bot), Spike = In("Lava Spike", "Graveyard", Bot),
            Ephemerate = In("Ephemerate", "Exile", Me), Rift = In("Rift Bolt", "Exile", Bot),
            Guide = In("Goblin Guide", "Battlefield", Bot), InHand = In("Opt", "Hand", Me),
            InLibrary = In("Mountain", "Library", Me);

        public CardSnapshotDto[] TheirExileExtra = [];

        public MatchView View(PromptModel? prompt = null) => MatchViewBuilder.Build(new GameStateDto(Guid.NewGuid(), 4, "PreCombatMain", Me,
            [
                new PlayerDto(Me, "You", 20, false, ManaPoolDto.Empty, Z(InHand), Z(), Z(Consider, Push), Z(InLibrary), Z(Ephemerate)),
                new PlayerDto(Bot, "Bot — Burn", 20, false, ManaPoolDto.Empty, Z(), Z(Guide), Z(Bolt, Spike), Z(), Z([Rift, .. TheirExileExtra])),
            ],
            [], Me, Seq: 1), Me, prompt);
    }

    private static TargetsPrompt Targets(CardSnapshotDto[] cards, params PlayerCandidateDto[] players) =>
        (TargetsPrompt)PromptClassifier.Classify(Make.Dto(nameof(ChooseTargetsCommand)) with
        {
            Label = "target card from a graveyard", Candidates = cards.ToList(), PlayerCandidates = players.ToList(),
        });

    private static ChoicePrompt Choice(string kind, int min, int max, params CardSnapshotDto[] cards) =>
        (ChoicePrompt)PromptClassifier.Classify(Make.Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto(kind, min, max),
            ChoiceOptions = cards.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToList(),
            Candidates = cards.ToList(),
        });

    private static string[] Names(ZoneFanGroup g) => g.Cards.Select(c => c.View?.Name ?? c.Snapshot!.Name).ToArray();

    [Fact]
    public void PhasedOutBrowse_GroupsAcrossSeats_AndNeverOffersACard()
    {
        var root = new PhasedPermanentView(Guid.NewGuid(), "Hill Giant", false, Me, false, null, false);
        var attachment = new PhasedPermanentView(Guid.NewGuid(), "Rancor", false, Bot, true, root.Id, false);
        var view = new Table().View()
            .WithPlayer(Me, p => p with { PhasedOut = [root] })
            .WithPlayer(Bot, p => p with { PhasedOut = [attachment] });
        var fan = ZoneFan.Browse(view, new(Bot, ZoneFan.PhasedOutZone), Targets([new Table().Guide]))!;

        var group = fan.Groups.Should().ContainSingle().Which;
        group.Label.Should().Be("Returns when you untap");
        group.Cards.Select(c => c.Key).Should().Equal(root.Id, attachment.Id);
        fan.Choosable.Should().BeEmpty();
    }

    [Fact]
    public void PhasedOutBrowse_IsOneRunForEachReturnLine_EachHostBeforeItsAttachments()
    {
        PhasedPermanentView Direct(Guid seat) => new(Guid.NewGuid(), "Hill Giant", false, seat, false, null, false);
        var first = Direct(Me);
        var second = Direct(Me);
        var theirs = Direct(Bot);
        var aura = new PhasedPermanentView(Guid.NewGuid(), "Rancor", false, Me, true, second.Id, false);
        var view = new Table().View().WithPlayer(Me, p => p with { PhasedOut = [aura, first, theirs, second] });

        var fan = ZoneFan.Browse(view, new(Me, ZoneFan.PhasedOutZone), null)!;

        fan.Groups.Select(g => g.Label).Should().Equal("Returns when you untap", "Returns when Bot untaps");
        fan.Groups[0].Cards.Select(c => c.Key).Should().Equal(second.Id, aura.Id, first.Id);
        fan.Groups[1].Cards.Select(c => c.Key).Should().Equal(theirs.Id);
    }

    [Fact]
    public void PhasedOutTooltip_OfADepartedViewer_SaysYourTurn()
    {
        var card = new PhasedPermanentView(Guid.NewGuid(), "Hill Giant", false, Me, false, null, false);
        var view = new Table().View().WithPlayer(Me, p => p with { HasLost = true, PhasedOut = [card] });

        ZoneFan.PhasingTooltip(view, view.You).Should()
            .EndWith("Returns in the next untap step after your turn would have begun");
    }

    [Fact]
    public void PhasedOutTooltip_UsesMaskedNames_DepartedTiming_AndCountLimit()
    {
        var away = new PhasedPermanentView(Guid.NewGuid(), PhasedPermanentView.FaceDownName, true, Bot, true, null, false);
        var due = new PhasedPermanentView(Guid.NewGuid(), "Hill Giant", false, Bot, false, null, false);
        var view = new Table().View()
            .WithPlayer(Me, p => p with { PhasedOut = [away, due, .. Enumerable.Repeat(due, 7)] })
            .WithPlayer(Bot, p => p with { HasLost = true });

        var tooltip = ZoneFan.PhasingTooltip(view, view.You);
        tooltip.Should().Contain("A face-down permanent · Returns with the permanent it is attached to");
        tooltip.Should().Contain("Returns in the next untap step after Bot's turn would have begun");
        tooltip.Should().EndWith("and 3 more");
        ZoneFan.Browse(view, new(Bot, ZoneFan.PhasedOutZone), null).Should().BeNull();
    }

    // ── Which prompts open it ───────────────────────────────────────────

    [Fact]
    public void ATargetInAGraveyardOrExile_OpensTheFan()
    {
        var t = new Table();

        ZoneFan.Opens(Targets([t.Bolt])).Should().BeTrue();
        ZoneFan.Opens(Targets([t.Rift])).Should().BeTrue();
        ZoneFan.Opens(Targets([t.Guide])).Should().BeFalse("a permanent is clicked on the board");
        ZoneFan.Opens(Targets([], new PlayerCandidateDto(Bot, "Bot", 20))).Should().BeFalse();
    }

    [Theory]
    [InlineData("PickOne", true)]
    [InlineData("PickN", true)]
    [InlineData("OrderedPickN", false)]
    [InlineData("Order", false)]
    [InlineData("SplitIntoPiles", false)]
    public void ACardChoiceFromAGraveyard_OpensTheFan_ForPlainPicksOnly(string kind, bool opens)
    {
        var t = new Table();
        var prompt = Choice(kind, 1, 1, t.Consider, t.Push);

        ZoneFan.Opens(prompt).Should().Be(opens);
        (PromptSurfaces.For(prompt) == PromptSurface.Fan).Should().Be(opens);
    }

    [Fact]
    public void AChoiceReachingAZoneTheFanDoesNotShowYet_KeepsItsRow()
    {
        // Library and sideboard candidates are not part of this step (#168).
        var t = new Table();
        var prompt = Choice("PickOne", 1, 1, t.Consider, t.InLibrary);

        ZoneFan.Opens(prompt).Should().BeFalse();
        PromptSurfaces.For(prompt).Should().Be(PromptSurface.ModalRow);
    }

    [Fact]
    public void AChoiceWithValueOptions_KeepsItsList()
    {
        var t = new Table();
        var prompt = (ChoicePrompt)PromptClassifier.Classify(Make.Dto(nameof(ChoiceCommand)) with
        {
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = [new ChoiceOptionDto(t.Bolt.InstanceId, "Card", "Lightning Bolt"), new ChoiceOptionDto(Guid.NewGuid(), "Value", "Nothing")],
            Candidates = [t.Bolt],
        });

        ZoneFan.Opens(prompt).Should().BeFalse();
    }

    // ── Groups ──────────────────────────────────────────────────────────

    [Fact]
    public void OneZone_IsOneGroup_WithTheWholePileInItsOrder_NewestLast()
    {
        var t = new Table();
        var prompt = Targets([t.Bolt]);

        var fan = ZoneFan.For(prompt, t.View(prompt))!;

        var group = fan.Groups.Should().ContainSingle().Subject;
        group.Pile.Should().Be(new PileRef(Bot, "Graveyard"));
        group.Label.Should().Be("Bot's graveyard");
        Names(group).Should().Equal("Lightning Bolt", "Lava Spike");
        fan.Choosable.Should().BeEquivalentTo([t.Bolt.InstanceId]);
    }

    [Fact]
    public void SeveralZones_AreLabelledGroups_GraveyardsFirst_YoursBeforeTheirs()
    {
        var t = new Table();
        var prompt = Targets([t.Rift, t.Bolt, t.Ephemerate, t.Consider]);

        var fan = ZoneFan.For(prompt, t.View(prompt))!;

        fan.Groups.Select(g => g.Label).Should().Equal("Your graveyard", "Bot's graveyard", "Your exile", "Bot's exile");
        fan.Cards.Should().HaveCount(6);
        fan.Choosable.Should().HaveCount(4);
    }

    [Fact]
    public void AHiddenExileCard_IsShownAsABack_UnderItsOwnKey()
    {
        var t = new Table { TheirExileExtra = [Hidden("Exile", Bot), Hidden("Exile", Bot)] };
        var prompt = Targets([t.Rift]);

        var fan = ZoneFan.For(prompt, t.View(prompt))!;

        fan.Cards.Should().HaveCount(3);
        fan.Cards.Select(c => c.Key).Should().OnlyHaveUniqueItems().And.NotContain(Guid.Empty);
    }

    // ── Board plus zone ─────────────────────────────────────────────────

    [Fact]
    public void ACandidateOnTheBattlefield_OrAPlayer_KeepsTheBoardLive()
    {
        var t = new Table();

        PromptReach.BoardStaysLive(Targets([t.Bolt])).Should().BeFalse();
        PromptReach.BoardStaysLive(Targets([t.Bolt, t.Guide])).Should().BeTrue();
        PromptReach.BoardStaysLive(Targets([t.Bolt], new PlayerCandidateDto(Bot, "Bot", 20))).Should().BeTrue();
        PromptReach.BoardStaysLive(Targets([t.Bolt, t.InHand])).Should().BeTrue();
        PromptReach.BoardStaysLive(Choice("PickOne", 1, 1, t.Consider, t.Guide)).Should().BeTrue();
    }

    [Fact]
    public void EveryCandidateOfABoardPlusZonePrompt_HasAHome()
    {
        var t = new Table();
        var prompt = Choice("PickOne", 1, 1, t.Consider, t.Guide);
        var view = t.View(prompt);

        PickHomes.Unhomed(prompt, view).Should().BeEmpty();
        PickHomes.HomeOf(t.Consider.InstanceId, prompt, view).Should().Be(
            new PickHome(t.Consider.InstanceId, PickHomeKind.Pile, Me, "Graveyard"));
        PickHomes.HomeOf(t.Guide.InstanceId, prompt, view).Kind.Should().Be(PickHomeKind.Board);
        PromptReach.Check(prompt, view).Should().BeEmpty();
        PickHomes.LitPiles(prompt, view).Should().Equal((Me, "Graveyard", 1));
    }

    // ── Browsing ────────────────────────────────────────────────────────

    [Fact]
    public void Browsing_ShowsThePile_WithNothingToChoose()
    {
        var t = new Table();

        var fan = ZoneFan.Browse(t.View(), new PileRef(Bot, "Graveyard"), null)!;

        Names(fan.Groups.Single()).Should().Equal("Lightning Bolt", "Lava Spike");
        fan.Choosable.Should().BeEmpty();
    }

    [Fact]
    public void BrowsingAtPriority_LightsTheCardsYouCanCastThere()
    {
        var t = new Table();
        var prompt = (PriorityPrompt)PromptClassifier.Classify(Make.Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [t.Ephemerate.InstanceId], []),
        });
        var view = t.View(prompt);

        ZoneFan.Browse(view, new PileRef(Me, "Exile"), prompt)!.Choosable.Should().BeEquivalentTo([t.Ephemerate.InstanceId]);
        ZoneFan.Browse(view, new PileRef(Me, "Graveyard"), prompt)!.Choosable.Should().BeEmpty();
    }

    [Fact]
    public void AnEmptyPile_HasNothingToBrowse()
    {
        var t = new Table();
        var view = t.View() is var v ? v.WithPlayer(v.ViewerId, p => p with { Exile = [] }) : null!;

        ZoneFan.Browse(view, new PileRef(Me, "Exile"), null).Should().BeNull();
    }

    // ── Words ───────────────────────────────────────────────────────────

    [Fact]
    public void TheEyebrow_NamesTheZones()
    {
        var t = new Table();
        var one = Targets([t.Bolt]);
        var two = Targets([t.Bolt, t.Consider]);
        var mixed = Targets([t.Bolt, t.Ephemerate]);

        ZoneFan.For(one, t.View(one))!.Eyebrow.Should().Be("Bot's graveyard");
        ZoneFan.For(two, t.View(two))!.Eyebrow.Should().Be("Graveyards");
        ZoneFan.For(mixed, t.View(mixed))!.Eyebrow.Should().Be("Graveyard and exile");
    }

    [Theory]
    [InlineData(0, 0, 2, "0 of up to 2")]
    [InlineData(2, 0, 2, "2 of up to 2")]
    [InlineData(1, 2, 2, "1 of 2")]
    [InlineData(1, 1, 3, "1 of 1 to 3")]
    [InlineData(3, 0, null, "3 chosen")]
    public void TheCounter_SaysHowManyOfHowMany(int picked, int min, int? max, string expected) =>
        FanCopy.Counter(picked, min, max).Should().Be(expected);

    [Theory]
    [InlineData(1, 5, "1 of 5 cards can be chosen. It rises.")]
    [InlineData(2, 5, "2 of 5 cards can be chosen. They rise.")]
    [InlineData(5, 5, "Any of the 5 cards can be chosen.")]
    [InlineData(1, 1, "The 1 card here can be chosen.")]
    [InlineData(0, 5, "Nothing here can be chosen.")]
    public void TheSubLine_OfAPile(int choosable, int total, string expected) =>
        FanCopy.ZoneSub(choosable, total).Should().Be(expected);

    [Theory]
    [InlineData(1, 1, 0, "Choose a card")]
    [InlineData(1, 1, 1, "Choose Lightning Bolt")]
    [InlineData(0, 1, 0, "Choose none")]
    [InlineData(2, 2, 1, "Choose 1 more")]
    [InlineData(0, 2, 2, "Choose 2 cards")]
    public void TheChoiceButton_SaysWhatItWillTake(int min, int max, int picked, string expected)
    {
        var names = new[] { "Lightning Bolt", "Lava Spike" }.Take(picked).ToList();
        FanCopy.ChoiceConfirm(names, min, max).Should().Be(expected);
    }

    // ── Staying open for the next pick ──────────────────────────────────

    [Fact]
    public void TheSameKindOfPickFromTheSamePiles_KeepsTheFanOpen()
    {
        var t = new Table();

        FanContinuity.Continues(Targets([t.Bolt]), Targets([t.Spike])).Should().BeTrue();
        FanContinuity.Continues(Choice("PickOne", 1, 1, t.Consider), Choice("PickOne", 1, 1, t.Push)).Should().BeTrue();
        FanContinuity.Continues(Targets([t.Bolt]), Targets([t.Consider])).Should().BeFalse("another owner");
        FanContinuity.Continues(Targets([t.Bolt]), Targets([t.Rift])).Should().BeFalse("another zone");
        FanContinuity.Continues(Targets([t.Bolt]), Choice("PickOne", 1, 1, t.Spike)).Should().BeFalse("another kind of prompt");
    }
}
