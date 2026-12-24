using Majik.Core.Api;
using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A placed position with a large hand, so ending the turn asks for a cleanup discard
/// down to seven (CR 514.1). Nine named cards (some of them twice or three times) are in hand before
/// the opening hand of seven Wastes is drawn; <see cref="Large"/> holds sixteen, <see cref="Small"/> thirteen.</summary>
public static class LargeHandPosition
{
    public const string Large = "large-hand-16";
    public const string Small = "large-hand-13";

    private static readonly string[] Named =
        ["Lightning Bolt", "Mountain", "Grizzly Bears", "Lightning Bolt", "Island", "Counterspell", "Mountain", "Air Elemental", "Lightning Bolt"];

    public static bool Is(string? position) => position is Large or Small;

    public static (LocalGameSession Session, LocalGameOptions Options) Start(string position, int seed)
    {
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, AutoPass: false, MaxTurns: 2, FirstSeat: 0);
        return (LocalGameSession.Start(options, Hooks(position == Small ? 6 : 9)), options);
    }

    private static SessionTestHooks Hooks(int placed) =>
        new(
            DeckCards: new Dictionary<int, IReadOnlyList<string>>
            {
                [0] = [.. Named.Take(placed), .. Enumerable.Repeat("Wastes", 60 - placed)],
            },
            ConfigureFacade: facade =>
            {
                var player = facade.SeatsAsSetUp[0];
                foreach (var name in Named.Take(placed))
                    facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), ZoneType.Hand);
            });
}
