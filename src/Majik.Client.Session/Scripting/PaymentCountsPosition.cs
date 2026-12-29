using Majik.Core.Api;
using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A placed game with several ways to pay for converge, sunburst and adamant spells (CR 601.2h).</summary>
public static class PaymentCountsPosition
{
    public const string Name = "payment-counts";
    public const string Converge = "Painful Truths";
    public const string Sunburst = "Engineered Explosives";
    public const string Adamant = "Embereth Paladin";
    public const string Ordinary = "Lightning Bolt";
    public const string Dual = "Sulfur Falls";

    private static readonly string[] Lands =
        ["Swamp", "Swamp", "Swamp", "Forest", "Island", Dual, "Mountain", "Mountain", "Mountain"];
    private static readonly string[] Spells = [Converge, Sunburst, Adamant, Ordinary];

    public static (LocalGameSession Session, LocalGameOptions Options) Start(int seed)
    {
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, AutoPass: false, MaxTurns: 2, FirstSeat: 0);
        var hooks = new SessionTestHooks(
            DeckCards: new Dictionary<int, IReadOnlyList<string>>
            {
                [0] = [.. Lands, .. Spells, .. Enumerable.Repeat("Wastes", 60 - Lands.Length - Spells.Length)],
                [1] = Enumerable.Repeat("Wastes", 60).ToList(),
            },
            ConfigureFacade: Place);
        return (LocalGameSession.Start(options, hooks), options);
    }

    private static void Place(GameFacade facade)
    {
        var player = facade.SeatsAsSetUp[0];
        foreach (var land in Lands)
            facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == land), ZoneType.Battlefield);
        foreach (var spell in Spells)
            facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == spell), ZoneType.Hand);
    }
}
