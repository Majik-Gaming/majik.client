using Majik.Core.Api;
using Majik.Core.Zones;

namespace Majik.Client.Session.Scripting;

/// <summary>A placed position with a large hand ("large-hand-7" to "large-hand-20"), so ending the
/// turn from more than seven asks for a cleanup discard (CR 514.1). The cards over the opening hand
/// of seven Wastes are named ones, some of them twice or more, placed there before it is drawn.</summary>
public static class LargeHandPosition
{
    public const string Large = "large-hand-16";
    public const string Small = "large-hand-13";

    private const string Prefix = "large-hand-";

    private static readonly string[] Named =
        ["Lightning Bolt", "Mountain", "Grizzly Bears", "Lightning Bolt", "Island", "Counterspell", "Mountain", "Air Elemental", "Lightning Bolt",
         "Island", "Grizzly Bears", "Counterspell", "Mountain"];

    public static bool Is(string? position) => Placed(position) != null;

    private static int? Placed(string? position) =>
        position != null && position.StartsWith(Prefix, StringComparison.Ordinal)
        && int.TryParse(position.AsSpan(Prefix.Length), System.Globalization.CultureInfo.InvariantCulture, out var cards)
        && cards - 7 >= 0 && cards - 7 <= Named.Length ? cards - 7 : null;

    public static (LocalGameSession Session, LocalGameOptions Options) Start(string position, int seed)
    {
        var placed = Placed(position) ?? throw new ArgumentException($"not a large-hand position: {position}", nameof(position));
        var options = new LocalGameOptions("You", "Burn", "Burn", seed, AutoPass: false, MaxTurns: 2, FirstSeat: 0);
        return (LocalGameSession.Start(options, Hooks(placed)), options);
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
