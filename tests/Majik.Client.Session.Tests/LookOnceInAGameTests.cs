using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>A look the next question shows in full is that question, not a notice of its own as well, with the
/// real engine and the match view model (the engine publishes the look, then asks).</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class LookOnceInAGameTests
{
    [Theory]
    [InlineData("Elegant Parlor", ZoneType.Hand, "Surveil 1: put it into your graveyard or leave it on top", 1)]
    [InlineData("Crystal Ball", ZoneType.Battlefield, "Scry 2: put each on the bottom of your library or leave it on top", 2)]
    public async Task SurveilAndScry_AskOneQuestion_AndTheLogSaysLook(string name, ZoneType zone, string question, int count)
    {
        await using var game = PlacedGame.Start([("Island", ZoneType.Battlefield), (name, zone)], myFiller: "Mountain");
        var vm = new MatchViewModel(game.Session, CardInfoService.Shared);

        var asked = await PlayUntil(game, vm, name, p => p is SurveilPrompt or ScryPrompt);

        asked.Text.Should().Be(question);
        vm.Reveals.Count.Should().Be(0, "the question shows every card looked at");
        vm.FoldedLook!.Cards.Should().HaveCount(count);
        vm.Log.Select(l => l.Text).Should().Contain("You look at Mountain").And.NotContain(t => t.StartsWith("You reveal"));
    }

    [Fact]
    public async Task LookingAtTheTopCardsToChoose_IsOneQuestion_NotASearch()
    {
        await using var game = PlacedGame.Start(
            [("Brightwood Tracker", ZoneType.Battlefield), .. Enumerable.Repeat(("Forest", ZoneType.Battlefield), 6)], myFiller: "Grizzly Bears");
        var vm = new MatchViewModel(game.Session, CardInfoService.Shared);

        var asked = (LibraryPickPrompt)await PlayUntil(game, vm, "Brightwood Tracker", p => p is LibraryPickPrompt);

        asked.IsSearch.Should().BeFalse();
        asked.Library.Should().HaveCount(4);
        vm.Reveals.Count.Should().Be(0);
    }

    [Fact]
    public async Task ABauble_HasNoQuestion_SoItsNoticeIsShownOnce()
    {
        await using var game = PlacedGame.Start([("Mishra's Bauble", ZoneType.Battlefield)], myFiller: "Mountain");
        var vm = new MatchViewModel(game.Session, CardInfoService.Shared);

        await PlayUntil(game, vm, "Mishra's Bauble", p => p is PriorityPrompt && vm.Reveals.Current != null);

        vm.Reveals.Count.Should().Be(1);
        vm.Reveals.Current!.Kind.Should().Be(RevealKind.Look);
        vm.Reveals.Current.Cards.Should().ContainSingle();
    }

    // Plays the named card (a land, a spell or an ability of it), passing everything else, until the prompt matches.
    private static async Task<PromptModel> PlayUntil(PlacedGame game, MatchViewModel vm, string name,
        Func<PromptModel, bool> wanted)
    {
        var used = false;
        PromptModel? seen = null;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            vm.Pump();
            if (vm.Ended != null) break;
            var prompt = vm.CurrentPrompt;
            if (prompt != null && wanted(prompt)) return prompt;
            if (prompt == null || ReferenceEquals(prompt, seen)) { await Task.Delay(10); continue; }
            seen = prompt;
            var command = game.Passive(new PlacedGame.Moment(prompt.Raw, prompt, vm.View, game.Session.GetState()!));
            if (prompt is PriorityPrompt p && !used)
            {
                var card = vm.View.You.Hand.FirstOrDefault(c => c.Name == name);
                var permanent = vm.View.You.Battlefield.FirstOrDefault(c => c.Name == name);
                if (card != null && p.PlayableLandIds.Contains(card.InstanceId)) (command, used) = (Intents.PlayLand(card.InstanceId), true);
                else if (card != null && p.CastableCardIds.Contains(card.InstanceId)) (command, used) = (Intents.Cast(card.InstanceId), true);
                else if (permanent != null && p.AbilitiesOf(permanent.InstanceId) is [var ability, ..]) (command, used) = (Intents.Activate(ability), true);
            }
            await vm.Submit(command);
        }
        throw new InvalidOperationException($"the question never came (last prompt: {seen?.Text})");
    }
}
