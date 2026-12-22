using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A placed position where the floating mana leaves a choice (CR 601.2h): a Treasure
/// token, two Forests and Grizzly Bears ({1}{G}) in hand. Take red from the Treasure and tap both
/// Forests, or take green: either way one mana is left over, and which one is the player's.</summary>
public static class FloatingManaPosition
{
    public const string Spell = "Grizzly Bears";
    public const string Land = "Forest";

    public static (LocalGameSession Session, LocalGameOptions Options) Start(int seed)
    {
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, AutoPass: false, MaxTurns: 2, FirstSeat: 0);
        return (LocalGameSession.Start(options, Hooks(0)), options);
    }

    /// <summary>The position for <paramref name="seat"/>; <paramref name="configure"/> runs after it and
    /// <paramref name="extra"/> names further cards of that seat's deck for it to place.</summary>
    internal static SessionTestHooks Hooks(int seat, Action<GameFacade>? configure = null,
        IReadOnlyList<string>? extra = null) =>
        new(
            DeckCards: new Dictionary<int, IReadOnlyList<string>>
            {
                [seat] = [Spell, Land, Land, .. extra ?? [], .. Enumerable.Repeat("Wastes", 57 - (extra?.Count ?? 0))],
            },
            ConfigureFacade: facade =>
            {
                Place(facade, seat);
                configure?.Invoke(facade);
            });

    internal static void Place(GameFacade facade, int seat)
    {
        var player = facade.SeatsAsSetUp[seat];
        void Put(string name, ZoneType zone) =>
            facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), zone);
        Put(Land, ZoneType.Battlefield);
        Put(Land, ZoneType.Battlefield);
        Put(Spell, ZoneType.Hand);
        var treasure = TokenFactory.CreateTreasure(player);
        if (treasure.Zone != ZoneType.Battlefield) facade.Place(player, treasure, ZoneType.Battlefield);
    }
}
