using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests;

/// <summary>#153 with the real engine: a card that may be cast from exile (CR 601.3b) has a clickable
/// home, your lit Exile pile and the fan it opens into, and the engine accepts the cast from there.
/// The permission is a Junk token's ("Exile the top card of your library. You may play that card this
/// turn"), made by Crimson Caravaneer's combat damage over a library of Lightning Bolts.</summary>
[Collection(EngineSessionCollection.Name)]
public sealed class ExileCastHomeTests
{
    private const string Caravaneer = "Crimson Caravaneer";
    private const string Bolt = "Lightning Bolt";

    [Fact]
    public async Task ACardCastableFromExile_HasALitPileHome_AndIsCastFromThere()
    {
        await using var game = PlacedGame.Start(
            [(Caravaneer, ZoneType.Battlefield), ("Mountain", ZoneType.Battlefield)], myFiller: Bolt);
        Guid? exiled = null;
        var cast = false;

        while (true)
        {
            var m = game.Next();
            PickHomes.Unhomed(m.Model, m.View).Should().BeEmpty("every legal candidate needs a clickable home on screen");
            if (cast && m.Model is PriorityPrompt && m.View.Stack.Count == 0) break;
            // Double strike made two; one is enough.
            var junk = m.View.You.Battlefield.FirstOrDefault(c => c.Name is "Junk" or "Junk Token");
            var command = game.Passive(m);
            switch (m.Model)
            {
                case AttackersPrompt a when junk == null:
                    var attacker = m.View.You.Battlefield.Single(c => c.Name == Caravaneer).InstanceId;
                    a.EligibleAttackerIds.Should().Contain(attacker);
                    command = Intents.Attack([new AttackerDeclarationDto(attacker, m.View.Others.Single().Id)]);
                    break;
                case PriorityPrompt p when !cast && m.View.You.Exile.Count == 0 && junk != null && p.AbilitiesOf(junk.InstanceId).Count > 0:
                    command = Intents.Activate(p.AbilitiesOf(junk.InstanceId).Single());
                    break;
                case PriorityPrompt p when !cast && m.View.You.Exile.SingleOrDefault() is { } card && p.CastableCardIds.Contains(card.InstanceId):
                    exiled = card.InstanceId;
                    card.Name.Should().Be(Bolt);
                    PickHomes.InPile(p, m.View, m.View.You.Id, PickHomes.Exile).Should().Equal(card.InstanceId);
                    PickHomes.HomeOf(card.InstanceId, p, m.View).Should()
                        .Be(new PickHome(card.InstanceId, PickHomeKind.Pile, m.View.You.Id, PickHomes.Exile));
                    command = Intents.Cast(card.InstanceId, p.OptionsFor(card.InstanceId).FirstOrDefault()?.Id);
                    cast = true;
                    break;
                case TargetsPrompt:
                    command = Intents.Targets([m.View.Others.Single().Id]);
                    break;
            }
            await game.SubmitAsync(command);
        }

        var end = game.Session.GetState()!.Players;
        end.SelectMany(p => p.Graveyard.Cards).Select(c => c.InstanceId).Should().Contain(exiled!.Value, "the Bolt cast from exile resolved");
    }
}
