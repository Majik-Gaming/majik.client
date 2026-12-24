using Majik.Core.Api;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A placed position with a pile of identical permanents: <see cref="Treasures"/> Treasure
/// tokens, no lands, and Air Elemental ({3}{U}{U}) in hand, so only several Treasures
/// from the one pile can pay for it (and nothing pays it automatically).</summary>
public static class TreasurePilePosition
{
    public const string Spell = "Air Elemental";
    public const int Treasures = 20;

    public static (LocalGameSession Session, LocalGameOptions Options) Start(int seed)
    {
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, AutoPass: false, MaxTurns: 2, FirstSeat: 0);
        return (LocalGameSession.Start(options, Hooks(0)), options);
    }

    internal static SessionTestHooks Hooks(int seat) =>
        new(
            DeckCards: new Dictionary<int, IReadOnlyList<string>>
            {
                [seat] = [Spell, .. Enumerable.Repeat("Wastes", 59)],
            },
            ConfigureFacade: facade =>
            {
                var player = facade.SeatsAsSetUp[seat];
                facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == Spell), ZoneType.Hand);
                for (var i = 0; i < Treasures; i++)
                {
                    var treasure = TokenFactory.CreateTreasure(player);
                    if (treasure.Zone != ZoneType.Battlefield) facade.Place(player, treasure, ZoneType.Battlefield);
                }
            });
}
