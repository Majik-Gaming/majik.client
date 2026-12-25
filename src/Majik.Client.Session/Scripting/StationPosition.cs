using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A real game from a set start, for station (CR 702.184, 722), at two seats or at a table of four: you go
/// first with a Spacecraft of two levels and four creatures to tap for it, one in hand and one in the graveyard.
/// The bots have a creature each and only lands behind it, so their turns are quick.</summary>
public static class StationPosition
{
    public const string Duel = "station", Table = "station-table";

    /// <summary>The table with the other marks of a lower left corner: a Spacecraft as your commander (CR 903.3)
    /// and two of one ship in a pile.</summary>
    public const string Marks = "station-marks";

    public const string CommanderShip = "I.K.S. Negh'Var, Imperial Flagship", Piled = "Galvanizing Sawship";

    /// <summary>2+ and 12+, a 3/5 creature from 12.</summary>
    public const string Ship = "Lumen-Class Frigate";

    /// <summary>The ship in your hand.</summary>
    public const string InHand = "Class-4 Tactical Cube";

    /// <summary>The ship in your graveyard.</summary>
    public const string InGraveyard = "Wedgelight Rammer";

    /// <summary>Power 2, 5, 4 and 2, tapped in that order: 2, 7, 11 and 13 charge counters.</summary>
    public const string Small = "Savannah Lions", Big = "Baneslayer Angel", Middle = "Serra Angel", Last = "Elite Vanguard";

    private const string Commander = "Akroma, Angel of Wrath", BotCommander = "Griselbrand", Land = "Plains";

    private static readonly (string Name, ZoneType Zone)[] Mine =
    [
        (Ship, ZoneType.Battlefield), (Small, ZoneType.Battlefield), (Big, ZoneType.Battlefield),
        (Middle, ZoneType.Battlefield), (Last, ZoneType.Battlefield), (InHand, ZoneType.Hand), (InGraveyard, ZoneType.Graveyard),
    ];

    public static bool Is(string? position) => position is Duel or Table or Marks;

    public static (LocalGameSession Session, LocalGameOptions Options) Start(string position, int seed)
    {
        var table = position is Table or Marks;
        var marks = position == Marks;
        var seats = table ? 4 : 2;
        var cards = new Dictionary<int, IReadOnlyList<string>>();
        LocalGameOptions options;
        if (table)
        {
            var list = $"Commander\n1 {Commander}\n\nDeck\n{string.Concat(Mine.Select(c => $"1 {c.Name}\n"))}{99 - Mine.Length} {Land}\n";
            var read = DeckImport.Check(list, MatchFormat.Commander, seats: 4);
            var deck = read.Deck ?? throw new InvalidOperationException("The engine refuses the scripted station deck: " +
                string.Join("; ", read.Problems.Concat(read.Unreadable).Concat(read.Unknown.Select(c => c.ToString()))
                    .Concat(read.Refused.Select(c => c.ToString()))));
            var bot = BuiltInDecks.AllCommanderNames[0];
            options = LocalGameOptions.With(deck, "You", [bot, bot, bot], seed) with { Format = MatchFormat.Commander, FirstSeat = 0 };
            for (var seat = 1; seat < seats; seat++)
                cards[seat] = [BotCommander, Small, .. Enumerable.Repeat(Land, 98)];
        }
        else
        {
            options = new LocalGameOptions("You", "Burn", "Burn", seed, MaxTurns: 6, FirstSeat: 0);
            cards[0] = [.. Mine.Select(c => c.Name), .. Enumerable.Repeat(Land, 60 - Mine.Length)];
            cards[1] = [Small, .. Enumerable.Repeat(Land, 59)];
        }
        var commanders = table ? Enumerable.Range(1, seats - 1).ToDictionary(s => s, _ => BotCommander) : null;
        if (marks)
        {
            commanders![0] = CommanderShip;
            cards[0] = [CommanderShip, Piled, Piled, .. Mine.Select(c => c.Name), .. Enumerable.Repeat(Land, 97 - Mine.Length)];
        }
        var hooks = new SessionTestHooks(
            DeckCards: cards,
            DeckCommanders: commanders,
            ConfigureFacade: facade =>
            {
                void Place(int seat, string name, ZoneType zone)
                {
                    var player = facade.SeatsAsSetUp[seat];
                    facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), zone);
                }
                foreach (var (name, zone) in Mine) Place(0, name, zone);
                if (marks)
                {
                    var you = facade.SeatsAsSetUp[0];
                    facade.Place(you, you.Zones.Command.GetCards().First(c => c.Name == CommanderShip), ZoneType.Battlefield);
                    foreach (var ship in you.Zones.Library.GetCards().Where(c => c.Name == Piled).ToList())
                        facade.Place(you, ship, ZoneType.Battlefield);
                }
                for (var seat = 1; seat < seats; seat++) Place(seat, Small, ZoneType.Battlefield);
            });
        return (LocalGameSession.Start(options, hooks), options);
    }
}
