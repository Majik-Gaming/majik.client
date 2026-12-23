using Majik.Core.Api;
using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A placed position where one red spell makes several "you may gain 1 life" triggers wait
/// at once (CR 603.3b): two Kor Firewalkers and a Dragon's Claw on your side, three Mountains, and
/// three Lightning Bolts in hand. The bot's deck is Wastes, so it only passes.</summary>
public static class AlwaysChoosePosition
{
    public const string Copies = "Kor Firewalker";
    public const string Other = "Dragon's Claw";
    public const string Spell = "Lightning Bolt";

    private static readonly (string Card, ZoneType Zone)[] Mine =
    [
        (Copies, ZoneType.Battlefield), (Copies, ZoneType.Battlefield), (Other, ZoneType.Battlefield),
        ("Mountain", ZoneType.Battlefield), ("Mountain", ZoneType.Battlefield), ("Mountain", ZoneType.Battlefield),
        (Spell, ZoneType.Hand), (Spell, ZoneType.Hand), (Spell, ZoneType.Hand),
    ];

    public static (LocalGameSession Session, LocalGameOptions Options) Start(int seed)
    {
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, AutoPass: false, MaxTurns: 2, FirstSeat: 0);
        var hooks = new SessionTestHooks(
            DeckCards: new Dictionary<int, IReadOnlyList<string>>
            {
                [0] = [.. Mine.Select(c => c.Card), .. Enumerable.Repeat("Wastes", 60 - Mine.Length)],
                [1] = Enumerable.Repeat("Wastes", 60).ToList(),
            },
            ConfigureFacade: Place);
        return (LocalGameSession.Start(options, hooks), options);
    }

    private static void Place(GameFacade facade)
    {
        var player = facade.SeatsAsSetUp[0];
        foreach (var (name, zone) in Mine)
            facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), zone);
    }
}
