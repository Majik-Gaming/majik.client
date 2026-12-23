using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>The game-over recap from the real engine's events: one spell damages both players, and the
/// engine announces all of that damage before either player's life change (CR 120.4).</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class RecapInAGameTests
{
    private const string Spell = "Fire Tempest";

    [Fact]
    public async Task ASpellThatDamagesBothPlayers_IsTheFinalBlow()
    {
        await using var game = PlacedGame.Start(
            [(Spell, ZoneType.Hand), .. Enumerable.Repeat(("Mountain", ZoneType.Battlefield), 7)],
            also: f => f.SeatsAsSetUp[Seat.Bob].LoseLife(16));
        // The view model belongs to the thread that makes it, so the whole script runs on one.
        await Task.Factory.StartNew(() => Script(game),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static void Script(PlacedGame game)
    {
        var vm = new MatchViewModel(game.Session, CardInfoService.Shared);
        PromptModel? answered = null;
        var cast = false;
        var quiet = 0;

        while (vm.Ended is null)
        {
            // A hang bound only: a game that stops asking fails here instead of looping for ever.
            if (!game.Session.HumanSeat.WaitForMessage(TimeSpan.FromMilliseconds(100)))
                (++quiet).Should().BeLessThan(600, "the game keeps asking until it ends");
            vm.Pump();
            if (vm.Ended is not null || vm.CurrentPrompt is not { } prompt || ReferenceEquals(prompt, answered)) continue;
            answered = prompt;
            var command = game.Passive(new PlacedGame.Moment(prompt.Raw, prompt, vm.View, game.Session.GetState()!));
            if (prompt is PayManaPrompt) command = Intents.AutoPayMana();
            else if (prompt is PriorityPrompt && !cast && vm.View.ActivePlayerId == vm.View.You.Id
                && (vm.View.Phase ?? "").Contains("Main", StringComparison.Ordinal))
            {
                command = Intents.Cast(vm.View.You.Hand.Single(c => c.Name == Spell).InstanceId);
                cast = true;
            }
            vm.Submit(command).Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
            vm.LastRejection.Should().BeNull();
        }

        var recap = vm.Recap(200)!;
        recap.Ending.Should().Be(EndingKind.Damage);
        recap.Line.Should().Be($"{Spell} dealt 6 damage.");
    }
}
