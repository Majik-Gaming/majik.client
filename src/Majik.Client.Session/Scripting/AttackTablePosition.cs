using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A real four-seat Commander game from a set start, for attacking: you go first with three
/// creatures, the second bot has one, and every library is lands, so the bots' turns are quick.</summary>
public static class AttackTablePosition
{
    public static readonly IReadOnlyList<string> Yours = ["Savannah Lions", "Elite Vanguard", "Silvercoat Lion"];

    /// <summary>The second bot's creature, which attacks on its turn.</summary>
    public const string Theirs = "Serra Angel";

    private const string Commander = "Akroma, Angel of Wrath", BotCommander = "Griselbrand", Land = "Plains";

    public static (LocalGameSession Session, LocalGameOptions Options) Start(int seed)
    {
        var list = $"Commander\n1 {Commander}\n\nDeck\n{string.Concat(Yours.Select(c => $"1 {c}\n"))}{99 - Yours.Count} {Land}\n";
        var read = DeckImport.Check(list, MatchFormat.Commander, seats: 4);
        var deck = read.Deck ?? throw new InvalidOperationException("The engine refuses the scripted attack deck: " +
            string.Join("; ", read.Problems.Concat(read.Unreadable).Concat(read.Unknown.Select(c => c.ToString()))
                .Concat(read.Refused.Select(c => c.ToString()))));
        var bot = BuiltInDecks.AllCommanderNames[0];
        var options = LocalGameOptions.With(deck, "You", [bot, bot, bot], seed)
            with { Format = MatchFormat.Commander, FirstSeat = 0 };
        List<string> lands = [BotCommander, .. Enumerable.Repeat(Land, 99)];
        List<string> angel = [BotCommander, Theirs, .. Enumerable.Repeat(Land, 98)];
        var hooks = new SessionTestHooks(
            ConfigureFacade: facade =>
            {
                void Place(int seat, string name)
                {
                    var player = facade.SeatsAsSetUp[seat];
                    facade.Place(player, player.Zones.Library.GetCards().First(c => c.Name == name), ZoneType.Battlefield);
                }
                foreach (var name in Yours) Place(0, name);
                Place(2, Theirs);
            },
            DeckCards: new Dictionary<int, IReadOnlyList<string>> { [1] = lands, [2] = angel, [3] = lands },
            DeckCommanders: new Dictionary<int, string> { [1] = BotCommander, [2] = BotCommander, [3] = BotCommander });
        return (LocalGameSession.Start(options, hooks), options);
    }
}
