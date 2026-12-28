using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>Placed positions for looks (CR 701.20, 701.22, 701.25): one card that looks, at a table where the
/// library's top cards are all the same filler, played by clicks in a real game.</summary>
public static class LookPosition
{
    /// <summary>The position names, as a scenario asks for them.</summary>
    public const string Surveil = "look-surveil", Scry = "look-scry", Top = "look-top", Bauble = "look-bauble", Reveal = "look-reveal", Ponder = "look-ponder";

    public static bool Is(string? position) => position is Surveil or Scry or Top or Bauble or Reveal or Ponder;

    public static (LocalGameSession Session, LocalGameOptions Options) Start(string position, int seed)
    {
        const ZoneType field = ZoneType.Battlefield, hand = ZoneType.Hand;
        var (mine, theirs, filler) = position switch
        {
            // Surveil 1 as it enters.
            Surveil => (Cards(("Elegant Parlor", hand)), Cards(), "Mountain"),
            // {1}, {T}: scry 2.
            Scry => (Cards(("Crystal Ball", field), ("Island", field)), Cards(), "Mountain"),
            // {5}{G}, {T}: look at the top four, take a creature card.
            Top => (Cards([("Brightwood Tracker", field), .. Enumerable.Repeat(("Forest", field), 6)]), Cards(), "Grizzly Bears"),
            // Look at the top card: no question follows.
            Bauble => (Cards(("Mishra's Bauble", field)), Cards(), "Mountain"),
            // A public reveal (CR 701.20): the bot reveals its hand, then you choose from it.
            Reveal => (Cards(("Swamp", field), ("Thoughtseize", hand)), Cards(), "Mountain"),
            // CR 401.4: keep the top three in a chosen order. Duplicate names expose label-based matching.
            Ponder => (Cards(("Island", field), ("Ponder", hand)), Cards(), "Island"),
            _ => throw new ArgumentException($"no look position '{position}'", nameof(position)),
        };
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, MaxTurns: 4, FirstSeat: 0);
        var hooks = new SessionTestHooks(
            DeckCards: new Dictionary<int, IReadOnlyList<string>>
            {
                [0] = Deck(mine, filler),
                // Every card of the bot's is a spell, so its hand always has one to choose whatever it mulligans.
                [1] = Deck(theirs, position == Reveal ? "Lightning Bolt" : "Mountain"),
            },
            ConfigureFacade: facade =>
            {
                Place(0, mine);
                Place(1, theirs);
                void Place(int seat, IReadOnlyList<(string Name, ZoneType Zone)> cards)
                {
                    var player = facade.SeatsAsSetUp[seat];
                    foreach (var (name, zone) in cards)
                        facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), zone);
                }
            });
        return (LocalGameSession.Start(options, hooks), options);
    }

    private static IReadOnlyList<(string Name, ZoneType Zone)> Cards(params (string, ZoneType)[] cards) => cards;

    private static IReadOnlyList<string> Deck(IReadOnlyList<(string Name, ZoneType Zone)> placed, string filler) =>
        [.. placed.Select(p => p.Name), .. Enumerable.Repeat(filler, 60 - placed.Count)];
}
