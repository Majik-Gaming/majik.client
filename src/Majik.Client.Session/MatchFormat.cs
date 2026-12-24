using Majik.Core.Api;
using Majik.Core.Rules;

namespace Majik.Client.Session;

/// <summary>
/// The format a game is played in (#183), as the rest of the client knows it: the engine's
/// <see cref="GameFormat"/> behind a name and an id (screens use no engine type). The list is the
/// engine's own, so a new engine format is offered without a client change.
/// </summary>
public sealed class MatchFormat
{
    private MatchFormat(GameFormat engine) => Engine = engine;

    /// <summary>Every format a game against the bot can be set up in, Modern first (the engine's
    /// order).</summary>
    public static IReadOnlyList<MatchFormat> All { get; } =
        Enum.GetValues<GameFormat>().Select(f => new MatchFormat(f)).ToList();

    /// <summary>The formats an online game can be hosted in. A format with commanders is left out
    /// until the lobby and the handshake carry each seat's commanders (Commander design, section
    /// 5.3: stage 2).</summary>
    public static IReadOnlyList<MatchFormat> Online { get; } = All.Where(f => !f.HasCommander).ToList();

    /// <summary>What a game is in unless said otherwise (the engine's default).</summary>
    public static MatchFormat Modern { get; } = All.Single(f => f.Engine == GameFormat.Modern);

    /// <summary>CR 903 (#186): what a list that names a commander is checked in.</summary>
    public static MatchFormat Commander { get; } = All.Single(f => f.Engine == GameFormat.Commander);

    /// <summary>A deck of this format marks its commander (CR 903.3): the engine's
    /// <c>DeckRules.HasCommander</c>.</summary>
    public bool HasCommander => Engine.DeckRules().HasCommander;

    /// <summary>The cards a deck of this format needs, commanders included (Commander: exactly
    /// these, CR 903.5a): the engine's <c>DeckRules.MinimumCards</c>.</summary>
    public int DeckSize => Engine.DeckRules().MinimumCards;

    /// <summary>The offered format with this <see cref="Id"/>, or null.</summary>
    public static MatchFormat? Find(string? id) => All.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal));

    internal GameFormat Engine { get; }

    /// <summary>The engine's key ("modern"): what the wire and a command line carry.</summary>
    public string Id => Engine.Key();

    /// <summary>"Modern", as the engine's own messages name it.</summary>
    public string Name => Engine.ToString();

    /// <summary>The table sizes a game against bots is offered at (#188): 2 to 5 players for a
    /// format with commanders (Commander design: free-for-all, with 2 the smallest table), two for
    /// the others. The session layer itself seats <see cref="GameFacade.MinSeats"/> to
    /// <see cref="GameFacade.MaxSeats"/> in any format; this is only what is offered.</summary>
    public IReadOnlyList<int> SeatCounts => HasCommander
        ? Enumerable.Range(GameFacade.MinSeats, GameFacade.MaxSeats - GameFacade.MinSeats + 1).ToList()
        : [GameFacade.MinSeats];

    public override string ToString() => Name;
}
