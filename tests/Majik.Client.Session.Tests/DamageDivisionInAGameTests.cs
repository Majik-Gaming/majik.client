using System.Threading.Channels;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

// The same stepper model and command used by the damage modal, driven by real seat prompts.
[Collection(EngineSessionCollection.Name)]
public sealed class DamageDivisionInAGameTests
{
    private const string Wurm = "Craw Wurm";
    private const string Bears = "Grizzly Bears";
    private const string Bob = "Bob";
    private const string Giant = "Hill Giant";
    private const string Memnite = "Memnite";
    private const string Knight = "Knight of Sorrows";
    private const string Thrasta = "Thrasta, Tempest's Roar";
    private const string Liliana = "Liliana of the Veil";

    [Fact]
    public async Task MultipleBlockers_CanPutAllDamageOnOneBlocker()
    {
        var result = await Fight([Wurm], [Bears, Giant], null,
            (split, _) => Allocate(split, (Bears, 6), (Giant, 0)));

        result.Prompts.Should().ContainSingle().Which.Seat.Should().Be(Seat.Alice);
        result.Damage.Should().ContainSingle(d => d.Source == Wurm).Which.Should().Be(new Hit(Wurm, Bears, 6));
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(6, 0)]
    public async Task Trample_CanSpillOrOverassignToABlocker(int toBlocker, int toPlayer)
    {
        var result = await Fight([Wurm], [Bears], cards => Grant(cards[Wurm], "trample"),
            (split, _) => Allocate(split, (Bears, toBlocker), (Bob, toPlayer)));

        result.Prompts.Should().ContainSingle();
        result.Damage.Should().Contain(new Hit(Wurm, Bears, toBlocker));
        result.Damage.Where(d => d.Source == Wurm && d.Target == Bob).Sum(d => d.Amount).Should().Be(toPlayer);
    }

    [Fact]
    public async Task DeathtouchWithTrample_CanAssignOneToTheBlocker()
    {
        const string engineer = "Plague Engineer";
        var result = await Fight([engineer], [Bears], cards => Grant(cards[engineer], "trample"),
            (split, _) => Allocate(split, (Bears, 1), (Bob, 1)));

        result.Prompts.Should().ContainSingle();
        result.Damage.Should().Contain(new Hit(engineer, Bears, 1)).And.Contain(new Hit(engineer, Bob, 1));
    }

    [CombatDamageMinimumsFact]
    public async Task SingleBlockerTrample_RefusesEditsBelowTheMinimum_AndDealsAnAllowedDivision()
    {
        var result = await Fight([Wurm], [Bears], cards => Grant(cards[Wurm], "trample"),
            (split, _) =>
            {
                var blocker = split.Prompt.Targets.Select((target, index) => (target, index))
                    .Single(row => row.target.Name == Bears);
                var defender = split.Prompt.Targets.Select((target, index) => (target, index))
                    .Single(row => row.target.Name == Bob);
                // CR 702.19b: the single blocker must receive lethal damage before any can trample over.
                blocker.target.MinimumAmount.Should().Be(2);
                split.TrySetAmount(blocker.index, 2).Should().BeTrue();
                split.CanDecrease(blocker.index).Should().BeFalse();
                split.Decrease(blocker.index).Should().BeFalse();
                split.TrySetAmount(blocker.index, 1).Should().BeFalse();
                split.Amounts[blocker.index].Should().Be(2);

                split.TrySetAmount(defender.index, 4).Should().BeTrue();
                split.CanConfirm.Should().BeTrue();
                return split.Command();
            });

        result.Prompts.Should().Equal(new Asked(Wurm, Seat.Alice, false));
        result.Damage.Where(d => d.Source == Wurm).Should().BeEquivalentTo(
            new[] { new Hit(Wurm, Bears, 2), new Hit(Wurm, Bob, 4) });
    }

    [Fact]
    public async Task IllegalTrample_ReopensWithAReason_AndUsesTheCorrectedDivision()
    {
        var result = await Fight([Wurm], [Bears, Giant], cards => Grant(cards[Wurm], "trample"),
            (split, revised) =>
            {
                if (revised)
                {
                    split.Prompt.Notice.Should().Contain("not a legal assignment of combat damage");
                    return Allocate(split, (Bears, 2), (Giant, 3), (Bob, 1));
                }

                // CR 702.19b: the zero row minimums allow all damage to either blocker.
                // Once any goes to the defender, the engine requires lethal for both.
                split.Prompt.Targets.Should().OnlyContain(target => target.MinimumAmount == 0);
                return Allocate(split, (Bears, 1), (Giant, 3), (Bob, 2));
            });

        result.Prompts.Should().Equal(new Asked(Wurm, Seat.Alice, false), new Asked(Wurm, Seat.Alice, true));
        result.Damage.Where(d => d.Source == Wurm).Should().BeEquivalentTo(
            new[] { new Hit(Wurm, Bears, 2), new Hit(Wurm, Giant, 3), new Hit(Wurm, Bob, 1) });
    }

    [CombatDamageMinimumsFact]
    public async Task FlankingPastAMarkedIndestructibleBlocker_BothDivisionsCanBeSubmitted()
    {
        foreach (var toPlayer in new[] { 0, 1 })
        {
            var result = await Fight([Memnite], [Bears], cards =>
            {
                Grant(cards[Memnite], "flanking");
                Grant(cards[Memnite], "trample");
                Grant(cards[Bears], "indestructible");
                cards[Bears].MarkDamage(1);
            }, (split, _) => Allocate(split, (Bears, 1 - toPlayer), (Bob, toPlayer)));

            result.Prompts.Should().ContainSingle();
            result.Damage.Should().ContainSingle(d => d.Source == Memnite).Which
                .Should().Be(new Hit(Memnite, toPlayer == 0 ? Bears : Bob, 1));
        }
    }

    [CombatDamageMinimumsFact]
    public async Task Thrasta_DividesDamageBetweenTheAttackedPlaneswalkerAndItsDefender()
    {
        foreach (var toWalker in new[] { 3, 5 })
        {
            var result = await Fight([Thrasta], [], null, (split, _) =>
            {
                var walker = split.Prompt.Targets.Single(target => target.Name == Liliana);
                var player = split.Prompt.Targets.Single(target => target.Name == Bob);
                walker.TargetId.Should().NotBe(player.TargetId);
                walker.MinimumAmount.Should().Be(3);
                player.MinimumAmount.Should().Be(0);
                return Allocate(split, (Liliana, toWalker), (Bob, 7 - toWalker));
            }, planeswalker: Liliana);

            result.Prompts.Should().ContainSingle().Which.Should().Be(new Asked(Thrasta, Seat.Alice, false));
            result.Damage.Where(d => d.Source == Thrasta).Should().BeEquivalentTo(
                new[] { new Hit(Thrasta, Liliana, toWalker), new Hit(Thrasta, Bob, 7 - toWalker) });
        }
    }

    [CombatDamageMinimumsFact]
    public async Task ReopenedDivision_ShowsReasonAndAcceptsEditsFromTheNewSuggestions()
    {
        var result = await Fight([Wurm, Bears], [Knight, Memnite], cards => Grant(cards[Wurm], "trample"),
            (split, revised) => split.Prompt.SourceCardName switch
            {
                Wurm when !revised => Allocate(split, (Knight, 1), (Bob, 5)),
                Wurm => Allocate(split, (Knight, 3), (Bob, 3)),
                Bears => Allocate(split, (Knight, 0), (Memnite, 2)),
                Knight => split.Command(),
                var source => throw new InvalidOperationException($"Unexpected damage source: {source}."),
            }, blocks: [(Knight, Wurm), (Memnite, Bears)], extraBlock: (Knight, Bears));

        foreach (var source in new[] { Wurm, Bears })
            result.Prompts.Where(p => p.Source == source).Should().Equal(
                new Asked(source, Seat.Alice, false), new Asked(source, Seat.Alice, true));
        result.Damage.Should().Contain(new Hit(Wurm, Knight, 3)).And.Contain(new Hit(Wurm, Bob, 3))
            .And.Contain(new Hit(Bears, Memnite, 2));
    }

    private sealed record Hit(string Source, string Target, int Amount);
    private sealed record Asked(string Source, int Seat, bool Revised);

    private static async Task<(List<Asked> Prompts, List<Hit> Damage)> Fight(
        string[] attackers, string[] blockers, Action<Dictionary<string, Permanent>>? configure,
        Func<DamageSplit, bool, GameCommand> choose, (string Blocker, string Attacker)[]? blocks = null,
        (string Blocker, string Attacker)? extraBlock = null, string? planeswalker = null)
    {
        var defendingCards = planeswalker is null ? blockers : [.. blockers, planeswalker];
        blocks ??= blockers.Select(blocker => (blocker, attackers[0])).ToArray();
        var placed = new Dictionary<string, Permanent>(StringComparer.Ordinal);
        var queue = Channel.CreateUnbounded<PromptDto>();
        var hits = new List<Hit>();
        IDisposable? subscription = null;
        var hooks = new SessionTestHooks(
            ConfigureFacade: facade =>
            {
                Place(Seat.Alice, attackers);
                Place(Seat.Bob, defendingCards);
                using (facade.SeatsAsSetUp[Seat.Alice].Game!.EnterScope())
                    configure?.Invoke(placed);
                // Arrange the shared blocker after declaration until Knight of Sorrows can declare
                // its additional block (Majik-Gaming/majik#5571).
                if (extraBlock is { } extra)
                    facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ =>
                        EntersAttacking.Block(placed[extra.Blocker], placed[extra.Attacker]));
                facade.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
                    hits.Add(new Hit(e.Source.Name, e.TargetCard?.Name ?? e.TargetPlayer!.Name, e.Amount)));
                subscription = facade.SubscribePrompts(p => queue.Writer.TryWrite(p));

                void Place(int seat, string[] names)
                {
                    PlacedGame.Place(facade, seat, names.Select(name => (name, ZoneType.Battlefield)).ToArray());
                    foreach (var card in facade.SeatsAsSetUp[seat].Zones.Battlefield.GetCards().OfType<Permanent>())
                        placed.Add(card.Name, card);
                }
            },
            DeckCards: Seat.Cards([.. attackers, .. Enumerable.Repeat("Wastes", 60 - attackers.Length)],
                [.. defendingCards, .. Enumerable.Repeat("Wastes", 60 - defendingCards.Length)]));
        await using var host = GameHost.Start(new GameHostOptions(
            [new SeatOptions("Alice", "Burn"), new SeatOptions(Bob, "Burn")], Seed: 1, MaxTurns: 1, FirstSeat: Seat.Alice), hooks);
        using var prompts = subscription;
        IGameSession[] sessions = [host.SessionFor(Seat.Alice), host.SessionFor(Seat.Bob)];
        var probes = sessions.Select(s => new SessionProbe(s)).ToArray();
        var defenderId = sessions[Seat.Bob].ViewerId;
        var passive = new SimplePromptAnswerer(AnswerPolicy.Passive);
        var asked = new List<Asked>();
        using var deadline = new CancellationTokenSource(SessionProbe.DefaultTimeout);

        while (true)
        {
            var raw = await queue.Reader.ReadAsync(deadline.Token);
            var seat = Array.FindIndex(sessions, session => session.ViewerId == raw.PlayerId);
            seat.Should().BeGreaterThanOrEqualTo(0);
            probes[seat].NextPrompt().Prompt.Should().BeSameAs(raw);
            var state = sessions[seat].GetState()!;
            var prompt = PromptClassifier.Classify(raw);
            var view = MatchViewBuilder.Build(state, raw.PlayerId, prompt);
            if (view.Phase == "PostCombatMain") return (asked, hits);

            var command = prompt switch
            {
                AttackersPrompt when seat == Seat.Alice => Intents.Attack(attackers.Select(a =>
                    new AttackerDeclarationDto(placed[a].InstanceId,
                        planeswalker is null ? defenderId : placed[planeswalker].InstanceId))),
                BlockersPrompt when seat == Seat.Bob => Intents.Block(blocks.Select(b =>
                    new BlockerDeclarationDto(placed[b.Blocker].InstanceId, placed[b.Attacker].InstanceId))),
                DamageDivisionPrompt damage => Divide(damage, seat),
                _ => passive.Answer(raw, state),
            };
            var result = await sessions[seat].SubmitAsync(command);
            result.Accepted.Should().BeTrue(result.RejectionReason);
        }

        GameCommand Divide(DamageDivisionPrompt prompt, int seat)
        {
            var split = new DamageSplit(prompt);
            split.Amounts.Should().Equal(prompt.Raw.DamageDivisionView!.Targets.Select(t => t.SuggestedAmount!.Value));
            split.CanConfirm.Should().BeTrue();

            var revised = prompt.Raw.Label?.Contains("Revise", StringComparison.Ordinal) == true;
            if (revised) prompt.Text.Should().Be(prompt.Raw.Label).And.Contain("short of lethal damage");
            if (prompt.Notice is { } notice)
            {
                notice.Should().Contain("not a legal assignment of combat damage");
                revised = true;
            }
            asked.Add(new Asked(prompt.SourceCardName, seat, revised));
            return choose(split, revised);
        }
    }

    private static GameCommand Allocate(DamageSplit split, params (string Target, int Amount)[] allocation)
    {
        split.Prompt.Targets.Select(target => target.Name).Should().BeEquivalentTo(allocation.Select(row => row.Target));
        var amounts = allocation.ToDictionary(row => row.Target, row => row.Amount);
        for (var index = 0; index < split.Prompt.Targets.Count; index++)
        {
            var target = split.Prompt.Targets[index];
            split.TrySetAmount(index, amounts[target.Name]).Should().BeTrue($"the amount for {target.Name} is offered");
        }
        split.CanConfirm.Should().BeTrue();
        return split.Command();
    }

    private static void Grant(Permanent creature, string keyword) =>
        creature.ActiveEffects!.Register(AbilityEffects.GrantUntilEndOfTurn(creature, keyword));
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class CombatDamageMinimumsFactAttribute : FactAttribute
{
    // Remove this gate once client CI's engine baseline guarantees per-recipient minimums.
    internal static bool Supported => typeof(DamageDivisionTargetDto).GetProperty("MinimumAmount") is not null;

    public CombatDamageMinimumsFactAttribute()
    {
        if (!Supported)
            Skip = "Requires engine combat damage prompts with per-recipient minimums.";
    }
}
