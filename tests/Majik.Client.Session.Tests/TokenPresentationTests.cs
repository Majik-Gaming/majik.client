using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

[Collection(EngineSessionCollection.Name)]
public sealed class TokenPresentationTests
{
    [Fact]
    public async Task AnOrnithopterAndItsTokenCopy_AppearForBothSeats()
    {
        GameFacade? facade = null;
        Guid original = default;
        await using var game = PlacedGame.Start(
            [("Ornithopter", ZoneType.Battlefield), ("Mirrorpool", ZoneType.Battlefield),
                .. Enumerable.Repeat(("Wastes", ZoneType.Battlefield), 5)],
            also: f => facade = f);

        await PlayAsync(game, (view, prompt) =>
        {
            var pool = view.You.Lands.Single(c => c.Name == "Mirrorpool");
            var copy = prompt.AbilitiesOf(pool.InstanceId).SingleOrDefault(a => a.Kind == "Activated");
            if (copy == null) return null;
            original = view.You.Creatures.Single().InstanceId;
            return Intents.Activate(copy);
        }, (vm, _) =>
        {
            if (vm.View.You.Creatures.Count < 2) return (false, null);

            var other = vm.View.Others.Single().Id;
            var otherState = facade!.GetStateFor(other)!;
            var otherView = MatchViewBuilder.Build(otherState, other, prompt: null);
            foreach (var (state, view) in new[] { (game.Session.GetState()!, vm.View), (otherState, otherView) })
            {
                var shown = view.Player(vm.View.ViewerId)!;
                var engine = state.Players.Single(p => p.Id == shown.Id);
                CheckZones(engine, shown);
                shown.Creatures.Should().HaveCount(2).And.OnlyContain(c => c.Name == "Ornithopter");
                shown.Creatures.Should().ContainSingle(c => !c.IsToken).Which.InstanceId.Should().Be(original);
                shown.Creatures.Should().ContainSingle(c => c.IsToken).Which.InstanceId.Should().NotBe(original);
            }
            var theirViewOfUs = otherView.Player(vm.View.ViewerId)!;
            theirViewOfUs.Hand.Should().NotBeEmpty().And.OnlyContain(c => c.IsHidden && !c.IsToken);
            return (true, null);
        });
    }

    [Fact]
    public async Task ASpentTreasure_IsLoggedOnce_AndDoesNotRemainInAnyZoneOrMotionCue()
    {
        await using var game = PlacedGame.Start(
            [("Strike It Rich", ZoneType.Hand), ("Mountain", ZoneType.Battlefield)]);
        Guid? treasureId = null;
        string? treasureName = null;
        await PlayAsync(game, (view, prompt) =>
        {
            var spell = view.You.Hand.Single(c => c.Name == "Strike It Rich");
            return prompt.CastableCardIds.Contains(spell.InstanceId) ? Intents.Cast(spell.InstanceId) : null;
        }, (vm, prompt) =>
        {
            var state = game.Session.GetState()!;
            CheckZones(state.Players.Single(p => p.Id == vm.View.ViewerId), vm.View.You);
            if (treasureId is null)
            {
                // "Treasure Token" (CR 111.4); an older engine, "Treasure".
                var treasure = vm.View.You.Battlefield
                    .SingleOrDefault(c => c.Name.StartsWith("Treasure", StringComparison.Ordinal));
                if (treasure == null) return (false, null);

                treasure.IsToken.Should().BeTrue();
                treasureId = treasure.InstanceId;
                treasureName = treasure.Name;
                var mana = prompt.AbilitiesOf(treasure.InstanceId).Single(a => a.Kind == "Mana");
                return (false, Intents.Activate(mana, "R"));
            }

            vm.View.FindCard(treasureId.Value).Should().BeNull();
            vm.View.You.Graveyard.Select(c => c.Name).Should().Equal("Strike It Rich");
            vm.Log.Where(l => !l.IsMinor && l.Text.Contains("ceases to exist", StringComparison.Ordinal)).Select(l => l.Text)
                .Should().Equal($"You sacrifice {treasureName} (token, goes to your graveyard and ceases to exist)");
            return (true, null);
        }, cues => cues.SelectMany(c => c.Members).Should().NotContain(m => treasureId != null && m.Card == treasureId));
    }

    private static void CheckZones(PlayerDto engine, PlayerView view)
    {
        view.Battlefield.Should().HaveCount(engine.Battlefield.Cards.Count);
        view.Graveyard.Should().HaveCount(engine.Graveyard.Cards.Count);
        view.Exile.Should().HaveCount(engine.Exile.Cards.Count);
        view.Hand.Should().HaveCount(engine.Hand.Cards.Count);
        view.LibraryCount.Should().Be(engine.Library.Cards.Count);
    }

    // Keep the view model and its live message pump on the same thread.
    private static Task PlayAsync(PlacedGame game, Func<MatchView, PriorityPrompt, GameCommand?> makeToken,
        Func<MatchViewModel, PriorityPrompt, (bool Done, GameCommand? Command)> inspect,
        Action<IReadOnlyList<CardMotionCue>>? checkCues = null) =>
        Task.Factory.StartNew(() =>
        {
            var vm = new MatchViewModel(game.Session, CardInfoService.Shared);
            PromptModel? answered = null;
            var started = false;
            while (true)
            {
                game.Session.HumanSeat.WaitForMessage(SessionProbe.DefaultTimeout).Should().BeTrue("the game keeps prompting");
                vm.Pump();
                checkCues?.Invoke(vm.TakeCardCues());
                vm.Ended.Should().BeNull("the scenario finishes during play");
                if (vm.CurrentPrompt is not { } prompt || ReferenceEquals(prompt, answered)) continue;
                answered = prompt;

                var state = game.Session.GetState()!;
                if (prompt is PriorityPrompt priority)
                {
                    if (started && vm.View.Stack.Count == 0)
                    {
                        var (done, command) = inspect(vm, priority);
                        if (done) return;
                        if (command != null)
                        {
                            Submit(vm, command);
                            continue;
                        }
                    }
                    if (!started && makeToken(vm.View, priority) is { } start)
                    {
                        Submit(vm, start);
                        started = true;
                        continue;
                    }
                }
                Submit(vm, game.Passive(new PlacedGame.Moment(prompt.Raw, prompt, vm.View, state)));
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Submit(MatchViewModel vm, GameCommand command)
    {
        vm.Submit(command).Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        vm.LastRejection.Should().BeNull();
    }
}
