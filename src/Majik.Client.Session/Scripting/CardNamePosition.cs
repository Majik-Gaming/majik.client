using Majik.Core.Api;
using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A built-in Eldrazi Tron mirror with its sideboard Needle already wished into
/// hand and a public artifact to name. Used by the hidden click driver.</summary>
public static class CardNamePosition
{
    public static (LocalGameSession Session, LocalGameOptions Options) Start(int seed)
    {
        var options = new LocalGameOptions("You", "EldraziTron", "EldraziTron", seed,
            AutoPass: false, MaxTurns: 30, FirstSeat: 0);
        return (LocalGameSession.Start(options, new SessionTestHooks(ConfigureFacade: Place)), options);
    }

    private static void Place(GameFacade facade)
    {
        var player = facade.SeatsAsSetUp[0];
        var secondSeat = facade.SeatsAsSetUp[1];
        facade.Place(player, player.Zones.Sideboard.GetCards().First(card => card.Name == "Pithing Needle"), ZoneType.Hand);
        facade.Place(player, player.Zones.Library.GetCards().First(card => card.Name == "Wastes"), ZoneType.Battlefield);
        facade.Place(secondSeat, secondSeat.Zones.Library.GetCards().First(card => card.Name == "Expedition Map"), ZoneType.Battlefield);
    }
}
