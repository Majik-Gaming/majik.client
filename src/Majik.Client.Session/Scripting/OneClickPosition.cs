using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>Real games from a set start, for abilities whose cost takes another permanent. You go first; the bot
/// has only lands.</summary>
public static class OneClickPosition
{
    /// <summary>A Spacecraft, a Vehicle, an altar, exactly one creature and two Islands, and in hand a spell the
    /// lands alone can't pay.</summary>
    public const string Ship = "one-click";

    /// <summary>A creature whose mana ability sacrifices a Goblin, and exactly one other Goblin.</summary>
    public const string Goblins = "one-click-goblins";

    public const string Frigate = "Lumen-Class Frigate", Vehicle = "Sky Skiff", Altar = "Phyrexian Altar",
        Creature = "Savannah Lions", Land = "Island", Spell = "Darksteel Ingot",
        Prospector = "Skirk Prospector", OtherGoblin = "Raging Goblin";

    public static bool Is(string? position) => position is Ship or Goblins;

    public static (LocalGameSession Session, LocalGameOptions Options) Start(string position, int seed)
    {
        (string Name, ZoneType Zone)[] mine = position == Goblins
            ? [(Prospector, ZoneType.Battlefield), (OtherGoblin, ZoneType.Battlefield)]
            :
            [
                (Frigate, ZoneType.Battlefield), (Vehicle, ZoneType.Battlefield), (Altar, ZoneType.Battlefield),
                (Creature, ZoneType.Battlefield), (Land, ZoneType.Battlefield), (Land, ZoneType.Battlefield),
                (Spell, ZoneType.Hand),
            ];
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, MaxTurns: 6, FirstSeat: 0);
        var cards = new Dictionary<int, IReadOnlyList<string>>
        {
            [0] = [.. mine.Select(c => c.Name), .. Enumerable.Repeat(Land, 60 - mine.Length)],
            [1] = [.. Enumerable.Repeat("Mountain", 60)],
        };
        var hooks = new SessionTestHooks(
            DeckCards: cards,
            ConfigureFacade: facade =>
            {
                var you = facade.SeatsAsSetUp[0];
                foreach (var (name, zone) in mine)
                    facade.Place(you, you.Zones.Library.GetCards().First(c => c.Name == name), zone);
            });
        return (LocalGameSession.Start(options, hooks), options);
    }
}
