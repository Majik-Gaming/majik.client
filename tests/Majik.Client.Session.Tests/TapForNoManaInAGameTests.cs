using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit.Abstractions;

namespace Majik.Client.Session.Tests;

/// <summary>#344 with the real engine: what the board offers for a mana source whose set is empty
/// (CR 106.5, 605.2), what clicking it sends, and what the log then says. The engine takes each
/// command: Command Tower outside a Commander game has no colours, Urborg makes it a Swamp too
/// (CR 305.6), and Everflowing Chalice with no charge counters makes nothing.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class TapForNoManaInAGameTests(ITestOutputHelper output)
{
    private const string Tower = "Command Tower";
    private const string Urborg = "Urborg, Tomb of Yawgmoth";
    private const string Chalice = "Everflowing Chalice";

    [Theory]
    [InlineData(Tower, null, "Tap for no mana", false, 0, "You tap Command Tower for no mana")]
    [InlineData(Chalice, null, "Tap for no mana", false, 0, "You tap Everflowing Chalice for no mana")]
    [InlineData(Tower, Urborg, "Add {B}", true, 1, "You tap Command Tower for {B}")]
    public async Task TheOneRow_IsTakenByTheEngine_AndTheLogSaysWhatWasMade(
        string source, string? beside, string rowText, bool oneClick, int black, string logLine)
    {
        (string, ZoneType)[] mine = beside is null
            ? [(source, ZoneType.Battlefield)]
            : [(source, ZoneType.Battlefield), (beside, ZoneType.Battlefield)];
        await using var game = PlacedGame.Start(mine, also: beside is null ? null : SwampsForAll);
        // The view model belongs to the thread that makes it, so the whole script runs on one.
        await Task.Factory.StartNew(() => Script(game, source, rowText, oneClick, black, logLine),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    // Placing announces no move, so Urborg's static is attached here (CR 305.7: each land is also a
    // Swamp). Urborg is not castable yet, and no proved card gives a land one mana colour.
    private static void SwampsForAll(GameFacade facade)
    {
        var urborg = facade.SeatsAsSetUp[Seat.Alice].Zones.Battlefield.GetCards().Single(c => c.Name == Urborg);
        new GrantLandSubtypeStaticEffect((Permanent)urborg, facade.ContinuousEffects, facade.EventBus,
            ObjectFilter.Is(CardType.Land), CardSubtype.Swamp).Attach();
    }

    private void Script(PlacedGame game, string source, string rowText, bool oneClick, int black, string logLine)
    {
        var vm = new MatchViewModel(game.Session, CardInfoService.Shared);
        PromptModel? answered = null;
        var sent = false;
        var quiet = 0;

        while (true)
        {
            // A hang bound only: a game that stops asking fails here instead of looping for ever.
            if (!game.Session.HumanSeat.WaitForMessage(TimeSpan.FromMilliseconds(100)))
                (++quiet).Should().BeLessThan(600, "the game keeps asking until the script is done");
            vm.Pump();
            vm.Ended.Should().BeNull("the script finishes inside the game");
            if (vm.CurrentPrompt is not { } prompt || ReferenceEquals(prompt, answered)) continue;
            answered = prompt;
            var command = game.Passive(new PlacedGame.Moment(prompt.Raw, prompt, vm.View, game.Session.GetState()!));
            if (prompt is PriorityPrompt p && sent) break;
            if (prompt is PriorityPrompt main && vm.View.ActivePlayerId == vm.View.You.Id
                && (vm.View.Phase ?? "").Contains("Main", StringComparison.Ordinal))
            {
                var card = vm.View.You.Battlefield.Single(c => c.Name == source);
                var rows = AbilityMenu.For(main, card, null);
                output.WriteLine($"{source}: colours '{card.ProducedManaColors}', rows {string.Join(" / ", rows.Select(r => $"{r.Text} -> {r.Command}"))}");
                var row = rows.Should().ContainSingle().Which;
                row.Text.Should().Be(rowText);
                AbilityMenu.ActsAtOnce(rows).Should().Be(oneClick);
                command = row.Command!;
                sent = true;
            }
            vm.Submit(command).Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
            vm.LastRejection.Should().BeNull();
        }

        vm.View.You.Battlefield.Single(c => c.Name == source).Tapped.Should().BeTrue();
        vm.View.You.Mana.Black.Should().Be(black);
        (vm.View.You.Mana.White + vm.View.You.Mana.Blue + vm.View.You.Mana.Red + vm.View.You.Mana.Green + vm.View.You.Mana.Colorless).Should().Be(0);
        foreach (var l in vm.Log) output.WriteLine($"LOG {l.Text} (minor {l.IsMinor})");
        vm.Log.Where(l => !l.IsMinor && l.Text.Contains(source, StringComparison.Ordinal)).Select(l => l.Text)
            .Should().Contain(logLine);
    }
}
