using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A placed four-seat game for phasing by playing Defiant and choosing its target (CR 702.26).</summary>
public static class PhasingPosition
{
    public const string Table = "phasing-table";
    public const string Ship = "U.S.S. Defiant, Mirror Migrant";
    public const string Creature = "Savannah Lions";

    public static (LocalGameSession Session, LocalGameOptions Options) Start(int seed)
    {
        const string commander = "Isamaru, Hound of Konda";
        const string land = "Plains";
        var deck = DeckImport.Check($"Commander\n1 {commander}\n\nDeck\n1 {Ship}\n1 {Creature}\n97 {land}\n",
            MatchFormat.Commander, seats: 4).Deck ?? throw new InvalidOperationException("The phasing position is no longer playable.");
        var bot = BuiltInDecks.AllCommanderNames[0];
        var options = LocalGameOptions.With(deck, "You", [bot, bot, bot], seed) with
        {
            Format = MatchFormat.Commander,
            FirstSeat = 0,
        };
        var cards = new Dictionary<int, IReadOnlyList<string>> { [0] = [commander, Ship, Creature, .. Enumerable.Repeat(land, 97)] };
        var commanders = new Dictionary<int, string> { [0] = commander };
        for (var i = 1; i < 4; i++)
        {
            commanders[i] = "Akroma, Angel of Wrath";
            cards[i] = [commanders[i], .. Enumerable.Repeat(land, 99)];
        }

        var hooks = new SessionTestHooks(DeckCards: cards, DeckCommanders: commanders, ConfigureFacade: facade =>
        {
            var viewer = facade.SeatsAsSetUp[0];
            var library = viewer.Zones.Library.GetCards();
            facade.Place(viewer, library.First(c => c.Name == Ship), ZoneType.Hand);
            facade.Place(viewer, library.First(c => c.Name == Creature), ZoneType.Battlefield);
            foreach (var mana in library.Where(c => c.Name == land).Take(2).ToList())
                facade.Place(viewer, mana, ZoneType.Battlefield);
        });
        return (LocalGameSession.Start(options, hooks), options);
    }
}
