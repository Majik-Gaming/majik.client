using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session;

/// <summary>
/// A local game against bots: a <see cref="GameHost"/> with the human on seat 0 and a
/// <see cref="Majik.Bot.BotPlayerAgent"/> on each of seats 1 to 4. Everything else (threading,
/// faults, masking) is the host's; this wrapper only owns the host, so disposing it ends the game.
/// </summary>
public sealed class LocalGameSession : IGameSession
{
    /// <summary>The seat index of the person in a local game.</summary>
    internal const int PlayerSeat = 0;

    private readonly GameHost _host;
    private readonly SeatSession _seat;

    private LocalGameSession(GameHost host)
    {
        _host = host;
        _seat = host.Seated(PlayerSeat);
    }

    /// <inheritdoc />
    public Guid ViewerId => _seat.ViewerId;

    /// <summary>The host running this game.</summary>
    internal GameHost Host => _host;

    /// <summary>The human seat's session.</summary>
    internal SeatSession HumanSeat => _seat;

    /// <inheritdoc cref="GameHost.EngineTask"/>
    internal Task EngineTask => _host.EngineTask;

    /// <summary>Build every deck, create the game and start the engine on a background task.
    /// Returns once the engine task is scheduled; the first message is the human's mulligan
    /// prompt (possibly preceded by events).</summary>
    /// <exception cref="ArgumentException">Unknown deck name.</exception>
    /// <exception cref="IllegalDeckException">A deck is illegal in the game's format (#183).</exception>
    /// <exception cref="InvalidOperationException">A deck card is missing from the pool.</exception>
    public static LocalGameSession Start(LocalGameOptions o) => Start(o, new SessionTestHooks());

    internal static LocalGameSession Start(LocalGameOptions o, SessionTestHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentException.ThrowIfNullOrWhiteSpace(o.PlayerName);
        ArgumentNullException.ThrowIfNull(o.OtherDecks);
        var bots = o.OtherDecks.Count;
        var host = GameHost.Start(new GameHostOptions(
            [
                new SeatOptions(o.PlayerName, o.PlayerDeck, SeatController.Human, o.PlayerList),
                .. o.OtherDecks.Select((deck, i) => new SeatOptions(BotName(o, i, bots), deck, SeatController.Bot, o.OtherList(i))),
            ],
            Seed: o.Seed, AutoPass: o.AutoPass, MaxTurns: o.MaxTurns, BotPolicy: o.BotPolicy,
            FirstSeat: o.FirstSeat) { Format = o.Format }, hooks);
        return new LocalGameSession(host);
    }

    // "Bot — Burn" alone; at a larger table the bots are told apart ("Bot 2 — Burn"): the part
    // before the dash is what the log and the status lines call them (PlayerView.ShortName).
    private static string BotName(LocalGameOptions o, int index, int bots) =>
        bots > 1 ? $"Bot {index + 1} — {o.OtherDeckLabel(index)}"
            : o.OtherList(index) is { } list ? $"Bot — {list.Name}" : BuiltInDecks.BotName(o.OtherDecks[index]);

    /// <summary>Seat that plays first (0 = human) when no one chose, derived from the seed.</summary>
    internal static int FirstPlayerSlot(int seed, int seats = Majik.Core.Api.GameFacade.MinSeats) => GameHost.FirstPlayerSlot(seed, seats);

    /// <inheritdoc />
    public GameStateDto? GetState() => _seat.GetState();

    /// <inheritdoc />
    public bool TryDequeue(out SessionMessage message) => _seat.TryDequeue(out message);

    /// <inheritdoc cref="SeatSession.WaitForMessage"/>
    internal bool WaitForMessage(TimeSpan timeout) => _seat.WaitForMessage(timeout);

    /// <inheritdoc cref="SeatSession.WaitForMessage"/>
    internal Task<bool> WaitForMessageAsync(TimeSpan timeout) => _seat.WaitForMessageAsync(timeout);

    /// <inheritdoc />
    public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default) =>
        _seat.SubmitAsync(command, ct);

    /// <inheritdoc />
    /// <remarks>Engine concede (CR 104.3a): the human loses. A sole remaining bot wins (CR 104.2a).</remarks>
    public Task ConcedeAsync() => _seat.ConcedeAsync();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _host.DisposeAsync();
}
