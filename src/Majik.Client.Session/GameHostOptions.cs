namespace Majik.Client.Session;

/// <summary>Who answers a seat's decisions.</summary>
public enum SeatController
{
    /// <summary>A person (local UI, a scripted test player, or later a remote guest): the seat
    /// keeps the engine's default <c>RemoteAgent</c> and is driven through an <see cref="IGameSession"/>.</summary>
    Human,

    /// <summary>The built-in bot (<c>BotPlayerAgent</c>), using <see cref="GameHostOptions.BotPolicy"/>.</summary>
    Bot,
}

/// <summary>How a bot seat decides.</summary>
public enum BotPolicy
{
    /// <summary>The pure-heuristic strategy (<c>BotConfig.Strategy = "heuristic"</c>). The M1
    /// default: a whole game in milliseconds, and it never runs a search over the live game.</summary>
    Heuristic,

    /// <summary>MCTS-backed search (<c>BotConfig.Strategy = "mcts"</c>). Not for M1 play: the
    /// engine review (2026-11-27) found the search mutates the live game through shared ability
    /// objects, allocates tens of GB per game and thinks 0.7-1.6 s per decision.</summary>
    Mcts,
}

/// <summary>One seat of a hosted game. A seat is known by its index in
/// <see cref="GameHostOptions.Seats"/> (0 to 4), which is also the turn order (CR 103.1, 800.1);
/// which index a person or bot sits at is the host's choice, so nothing should assume the viewer is
/// seat 0.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Deck">A name from <see cref="BuiltInDecks.Names"/> or, for a format with
/// commanders, <see cref="BuiltInDecks.CommanderNames"/>; for a bot seat also its archetype.</param>
/// <param name="Controller">Human (answered through a session) or bot.</param>
/// <param name="List">A player's own list the seat is dealt instead of <paramref name="Deck"/>
/// (#185); null for a built-in deck. A bot seat with one still gives a <paramref name="Deck"/> name
/// as its archetype.</param>
public sealed record SeatOptions(string Name, string Deck, SeatController Controller = SeatController.Human,
                                 PlayableDeck? List = null);

/// <summary>Options for <see cref="GameHost.Start(GameHostOptions)"/>.</summary>
/// <param name="Seats">The table in seat order, 2 to 5 seats (engine #4777).</param>
/// <param name="Seed">Drives the shuffle, the bots' randomness and who plays first. Null makes a
/// private game (#340): the engine keys everything from a fresh secret, so nobody can replay or
/// work out its libraries (CR 401.2). Its seats are all human.</param>
/// <param name="AutoPass">Skip priority windows where passing is a human seat's only action.</param>
/// <param name="MaxTurns">Turn cap; reaching it ends the game as a draw.</param>
/// <param name="BotPolicy">Strategy for every bot seat.</param>
/// <param name="FirstSeat">The index of the seat that plays first, when the players chose one
/// (CR 103.1); null = decided by the seed, or the private game's own draw.</param>
public sealed record GameHostOptions(IReadOnlyList<SeatOptions> Seats, int? Seed,
                                     bool AutoPass = true, int MaxTurns = 200,
                                     BotPolicy BotPolicy = BotPolicy.Heuristic,
                                     int? FirstSeat = null)
{
    /// <summary>The game's format (#183): each seat's deck is checked against it.</summary>
    public MatchFormat Format { get; init; } = MatchFormat.Modern;

    /// <summary>The game is shared with another computer: an engine failure reaches the seats in
    /// fixed words, and the detail goes to <see cref="Diagnostics"/>.</summary>
    public bool Online { get; init; }

    /// <summary>Where the host's own diagnostics go; null = standard error.</summary>
    public Action<string>? Diagnostics { get; init; }
}
