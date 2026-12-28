using Majik.Bot;
using Majik.Client.Session.Online;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Events;
using Majik.Core.Game;

namespace Majik.Client.Session;

/// <summary>Test-only seams into <see cref="GameHost"/>.</summary>
/// <param name="ConfigureFacade">Runs after the facade is built and subscribed, before the engine starts.</param>
/// <param name="OnEngineCallback">Runs at the top of every engine callback (prompt or event).</param>
/// <param name="DeckCards">By seat index: replaces that seat's built-in deck with this card list (no
/// sideboard); a bot seat keeps its deck name for its strategy.</param>
/// <param name="DeckCommanders">By seat index: the commander of a <paramref name="DeckCards"/> list,
/// one of its cards (a Commander game needs one, CR 903.3).</param>
/// <param name="CreatePrivate">Replaces <see cref="GameFacade.CreatePrivate(Func{GameSetup})"/> for a
/// game without a seed, so a test can fix its keys.</param>
internal sealed record SessionTestHooks(
    Action<GameFacade>? ConfigureFacade = null,
    Action? OnEngineCallback = null,
    IReadOnlyDictionary<int, IReadOnlyList<string>>? DeckCards = null,
    IReadOnlyDictionary<int, string>? DeckCommanders = null,
    TimeProvider? Time = null,
    Func<Func<GameSetup>, GameFacade>? CreatePrivate = null);

/// <summary>
/// Owns one engine game: the <see cref="GameFacade"/>, the background task running it, fault
/// routing and disposal. A table is a list of 2 to 5 seats, each known by its index and each a
/// human (driven through the <see cref="IGameSession"/> from <see cref="SessionFor"/>) or a bot.
/// A local game is one human and 1 to 4 bots (<see cref="LocalGameSession"/>); a player-hosted
/// online game is two human seats, one of them forwarded to the guest.
/// <para>A table without a seed is a private game (#340): the engine draws every id, shuffle and
/// random choice from a secret root that stays in the facade, and in its save, on this computer.</para>
/// <list type="bullet">
/// <item>Human seats keep the facade's default <c>RemoteAgent</c>, so prompts, commands, state and
///   events are the same DTOs the server sends over SignalR. Bot seats get a
///   <see cref="BotPlayerAgent"/> before the game starts.</item>
/// <item>The engine runs inside <see cref="Task.Run(Func{Task})"/>: <c>StartFullGameAsync</c> runs
///   synchronously to its first await and the engine blocks its thread on agent answers, so it
///   must never run on the UI thread. Engine callbacks only enqueue messages.</item>
/// <item>Event-handler faults are routed to this game's sessions as <see cref="EndedMessage"/>
///   (Faulted) through <see cref="EngineFaultRouter"/> instead of crashing the process.</item>
/// </list>
/// </summary>
public sealed class GameHost : IAsyncDisposable
{
    /// <summary>How long dispose / concede wait for the engine task to finish.</summary>
    internal static readonly TimeSpan EngineStopTimeout = TimeSpan.FromSeconds(10);


    private readonly GameFacade _facade;
    private readonly GameHostOptions _options;
    private readonly SessionTestHooks _hooks;
    private readonly SeatSession?[] _sessions;  // by seat index; null = bot seat
    private readonly BotPlayerAgent?[] _bots;
    private readonly Guid[] _playerIds;         // by seat index
    private readonly CancellationTokenSource _cts = new();
    private readonly List<IDisposable> _subscriptions = new();
    private readonly object _submitGate = new();  // one facade submit at a time
    private readonly object _cardNameGate = new();
    private PromptDto? _cardNamePrompt;
    private readonly TimeProvider _time;       // the bounded waits for the engine (a fake clock in tests)
    private int _disposed;
    private bool _finishingLastHumanConcession;
    private Task _engineTask = Task.CompletedTask;

    private GameHost(GameFacade facade, GameHostOptions options, SessionTestHooks hooks)
    {
        _facade = facade;
        _options = options;
        _hooks = hooks;
        _time = hooks.Time ?? TimeProvider.System;
        _playerIds = facade.SeatsAsSetUp.Select(p => p.Id).ToArray();
        _sessions = new SeatSession?[_playerIds.Length];
        _bots = new BotPlayerAgent?[_playerIds.Length];
    }

    /// <summary>The background task running the engine. Completes after the game ends, is
    /// conceded, the host is disposed, or the engine faults; it never faults itself.</summary>
    internal Task EngineTask => _engineTask;

    /// <summary>How many seats the table has.</summary>
    public int SeatCount => _playerIds.Length;

    /// <summary>Engine player id of the seat at index <paramref name="seat"/>.</summary>
    public Guid PlayerId(int seat) => _playerIds[seat];

    /// <summary>The session of a human seat. Every call for the same seat returns the same session.</summary>
    /// <exception cref="ArgumentException"><paramref name="seat"/> is a bot seat.</exception>
    public IGameSession SessionFor(int seat) => Seated(seat);

    internal SeatSession Seated(int seat) =>
        _sessions[seat] ?? throw new ArgumentException($"Seat {seat} is played by the bot; it has no session.", nameof(seat));

    /// <summary>The bot agent on <paramref name="seat"/>, or null for a human seat (test seam).</summary>
    internal BotPlayerAgent? BotOn(int seat) => _bots[seat];

    /// <summary>The engine's strategy name for <paramref name="policy"/> (<c>BotConfig.Strategy</c>).</summary>
    internal static string StrategyFor(BotPolicy policy) => policy switch
    {
        BotPolicy.Heuristic => BotSeat.DefaultStrategy,
        BotPolicy.Mcts => "mcts",
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown bot policy."),
    };

    /// <summary>Bot configuration for a bot seat playing <paramref name="deck"/>: the engine's
    /// (<c>BotSeat.ConfigFor</c>, engine #3906). Its combat search is bounded by work, not time,
    /// so a seed plays the same game on any machine and under any load.</summary>
    internal static BotConfig BotConfigFor(string deck, int seed, BotPolicy policy) =>
        BotSeat.ConfigFor(deck, seed, StrategyFor(policy));

    /// <summary>The one place a bot seat's agent is built: the engine's <c>BotSeat.Create</c>, the
    /// same construction as the engine's full-game gate (engine #3849 / #3906, majik.client#45).</summary>
    private static BotPlayerAgent CreateBot(Majik.Core.Players.Player player, GameHostOptions o, int seat, Action<bool> onThinking) =>
        BotSeat.Create(player, o.Seats[seat].Deck, o.Seed!.Value, StrategyFor(o.BotPolicy), onThinking);

    /// <summary>The seat that plays first when no one chose: the seed's draw over the seats
    /// (CR 103.1). At two seats it is the engine's coin flip (<c>BotSeat.FirstPlayerSlot</c>, which
    /// draws between two only), so a seed starts the same game as in the engine's gate.</summary>
    internal static int FirstPlayerSlot(int seed, int seats = GameFacade.MinSeats) => new System.Random(seed).Next(seats);

    /// <summary>Seat that plays first: the chosen one, else the seed's draw (CR 103.1).</summary>
    internal static int StartingSlot(int? chosen, int seed, int seats = GameFacade.MinSeats) => chosen ?? FirstPlayerSlot(seed, seats);

    // What a seat is dealt: card names, one per copy, with the sideboard and the names the list
    // marks as commanders (CR 903.3).
    private static (string List, IReadOnlyList<string> Main, IReadOnlyList<string> Sideboard, IReadOnlyList<string> Commanders)
        DeckFor(SeatOptions seat) =>
        seat.List is { } list
            ? (list.Name, list.Main, list.Sideboard, list.Commanders)
            : (seat.Deck, BuiltInDecks.GetCardNames(seat.Deck), BuiltInDecks.GetSideboardNames(seat.Deck),
                BuiltInDecks.GetCommanderNames(seat.Deck));

    // The engine's setup of one seat: the shells in list order, the commanders among them (the
    // same objects, CR 903.6).
    private static SeatSetup SetupFor(Majik.Core.CardData.ICardRepository repo, SeatOptions seat,
        IReadOnlyList<string>? custom, string? customCommander)
    {
        if (custom != null)
        {
            var dealt = BuiltInDecks.BuildCards(repo, "(custom)", custom);
            return new SeatSetup(seat.Name, dealt)
            {
                Commanders = customCommander == null ? [] : [(Majik.Core.Cards.ICard)dealt[IndexOf(custom, customCommander)]],
            };
        }
        var deck = DeckFor(seat);
        var cards = BuiltInDecks.BuildCards(repo, deck.List, deck.Main);
        return new SeatSetup(seat.Name, cards, BuiltInDecks.BuildCards(repo, deck.List, deck.Sideboard))
        {
            Commanders = deck.Commanders.Select(name => (Majik.Core.Cards.ICard)cards[IndexOf(deck.Main, name)]).ToList(),
        };
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
            if (string.Equals(names[i], name, StringComparison.Ordinal)) return i;
        throw new InvalidOperationException($"The commander '{name}' is not a card of its deck (CR 903.3).");
    }

    /// <summary>A fresh setup of the table: new shells for every deck and sideboard. A private game
    /// is made from it, and restoring its save calls it again, so it must make the same cards in the
    /// same order each time.</summary>
    internal static GameSetup NewSetup(GameHostOptions o, SessionTestHooks hooks)
    {
        var repo = CardPool.Value;
        var setups = o.Seats.Select((seat, i) =>
            SetupFor(repo, seat, hooks.DeckCards?.GetValueOrDefault(i), hooks.DeckCommanders?.GetValueOrDefault(i))).ToList();
        return new GameSetup(setups, repo, new GameOptions { Format = o.Format.Engine });
    }

    /// <summary>Build every seat's deck, create the game and start the engine on a background task.
    /// Returns once the engine task is scheduled; each human seat's first message is its
    /// mulligan prompt (possibly preceded by events).</summary>
    /// <exception cref="ArgumentException">Unknown deck name, or too few or too many seats.</exception>
    /// <exception cref="IllegalDeckException">A seat's deck or sideboard is illegal in the format.</exception>
    /// <exception cref="InvalidOperationException">A deck card is missing from the pool.</exception>
    public static GameHost Start(GameHostOptions options) => Start(options, new SessionTestHooks());

    internal static GameHost Start(GameHostOptions o, SessionTestHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(o.Seats);
        if (o.Seats.Count is < GameFacade.MinSeats or > GameFacade.MaxSeats)
            throw new ArgumentException($"A table seats {GameFacade.MinSeats} to {GameFacade.MaxSeats} players, not {o.Seats.Count}.", nameof(o));
        foreach (var seat in o.Seats)
        {
            ArgumentNullException.ThrowIfNull(seat);
            ArgumentException.ThrowIfNullOrWhiteSpace(seat.Name);
        }
        if (o.MaxTurns < 1) throw new ArgumentOutOfRangeException(nameof(o), "MaxTurns must be at least 1.");
        if (!Enum.IsDefined(o.BotPolicy)) throw new ArgumentOutOfRangeException(nameof(o), o.BotPolicy, "Unknown bot policy.");
        if (o.FirstSeat is { } first && (first < 0 || first >= o.Seats.Count))
            throw new ArgumentOutOfRangeException(nameof(o), first, "No seat has that index.");
        // #4817 — a list checked for fewer seats than the table has is not checked for this game.
        if (o.Seats.Any(s => s.List is { } list && list.Seats < o.Seats.Count))
            throw new ArgumentException("A deck list was checked for fewer players than this table has.", nameof(o));
        if (o.Seed == null && o.Seats.Any(s => s.Controller == SeatController.Bot))
            throw new ArgumentException("A game with a bot needs a seed: the bot's choices are drawn from it.", nameof(o));

        // CR 100.2, 903.5 — the engine's deck check, before any game is built (the facade checks no
        // deck). A card the engine cannot play yet is not a matter of format and does not stop a
        // game here.
        for (var i = 0; i < o.Seats.Count; i++)
            if (hooks.DeckCards?.ContainsKey(i) != true) IllegalDeckException.ThrowIfIllegal(o.Seats[i], o.Format);

        var facade = o.Seed == null
            ? (hooks.CreatePrivate ?? GameFacade.CreatePrivate)(() => NewSetup(o, hooks))
            : GameFacade.Create(NewSetup(o, hooks));

        var host = new GameHost(facade, o, hooks);
        for (var i = 0; i < o.Seats.Count; i++)
        {
            var player = facade.SeatsAsSetUp[i];
            if (o.Seats[i].Controller == SeatController.Bot)
            {
                // A bot raises no prompt: the facade published the views when the bot got to decide.
                var bot = CreateBot(player, o, i, thinking => { if (thinking) host.OnSnapshotPublished(null); });
                facade.ReplaceAgent(player.Id, bot);
                host._bots[i] = bot;
            }
            else
            {
                host._sessions[i] = new SeatSession(host, i, player.Id);
            }
        }

        host.Subscribe();
        hooks.ConfigureFacade?.Invoke(facade);
        host._engineTask = Task.Run(host.RunEngineAsync);
        return host;
    }

    /// <inheritdoc />
    /// <remarks>Detaches every seat session, stops the engine and releases the game.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var s in _sessions) s?.Detach(); // nothing more is reported after dispose
        foreach (var s in _subscriptions) s.Dispose();
        _subscriptions.Clear();

        // The result screen disposes the session as soon as it sees the loss. Give the engine
        // time to apply that concession and reach OnPlayerLost before cancelling it ourselves.
        if ((Volatile.Read(ref _finishingLastHumanConcession) && await WaitForEngineAsync().ConfigureAwait(false))
            || await StopEngineAsync().ConfigureAwait(false))
        {
            _facade.EventBus.Unsubscribe<PlayerLostEvent>(OnPlayerLost);
            _facade.Dispose();
            _cts.Dispose();
        }
        else
        {
            // The engine is blocked somewhere that ignores cancellation. Leave its objects alone
            // (it still holds them) and say so; a new game is unaffected.
            Console.Error.WriteLine(
                $"[majik.client] engine task for game {_facade.GameId} did not stop within {EngineStopTimeout.TotalSeconds:F0}s of dispose.");
        }
    }

    internal GameStateDto? GetStateFor(Guid viewerId) =>
        Volatile.Read(ref _disposed) != 0 ? null : _facade.GetStateFor(viewerId);

    internal SubmitResult Submit(GameCommand command)
    {
        lock (_submitGate)
        {
            // GameFacade.SubmitAsync hands the command to the seat's RemoteAgent synchronously,
            // then awaits the engine's next prompt. A refusal therefore surfaces as an
            // already-faulted task, with the same prompt still pending; anything that faults later
            // is the game loop and reaches RunEngineAsync.
            PromptDto? answeringName;
            lock (_cardNameGate) answeringName = _cardNamePrompt;
            var submitted = _facade.SubmitAsync(command, CancellationToken.None);
            if (submitted.IsFaulted) return SubmitResult.Rejected(submitted.Exception!.GetBaseException().Message);
            if (command is ChooseCardNameCommand && answeringName?.PlayerId == command.PlayerId)
                lock (_cardNameGate)
                    if (ReferenceEquals(_cardNamePrompt, answeringName)) PublishCardNameWait(null);
            _ = submitted.ContinueWith(
                static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        return SubmitResult.Ok;
    }

    /// <summary>CR 104.3a — <paramref name="playerId"/> concedes through the engine and loses.
    /// A sole remaining player wins (CR 104.2a). With more players, the engine applies the departure
    /// (CR 800.4a) and play continues for the people still seated.
    /// <para>The last person gets their loss immediately. Once the engine applies their concession,
    /// the host stops any remaining bot play because nobody is left to watch.</para></summary>
    internal async Task ConcedeAsync(Guid playerId)
    {
        Task concede;
        lock (_submitGate)
        {
            if (Volatile.Read(ref _disposed) != 0 || SessionOf(playerId) is not { } conceder
                || conceder.HasEnded) return;
            var players = _facade.SeatsAsSetUp;
            if (players[conceder.Seat].HasLost) return;

            var lastHuman = _sessions.All(s => s == null || s == conceder || s.HasEnded || players[s.Seat].HasLost);
            var othersStayIn = players.Count(p => p.Id != playerId && !p.HasLost);
            concede = _facade.ConcedeAsync(playerId);
            var standing = _facade.Standing;
            var conceded = standing.Rows.Any(row => row.Player.Id == playerId && row.Left == LeaveReason.Conceded);

            // With two or more other players, the engine applies the departure at a state check.
            // Another player's open prompt can delay that check without faulting the game (#256).
            if (conceded ? standing.Winner == null : othersStayIn > 1)
            {
                if (conceded || !concede.IsCompleted)
                {
                    if (lastHuman) Volatile.Write(ref _finishingLastHumanConcession, true);
                    conceder.Leave();
                }
                _ = ObserveConcessionAsync(concede, playerId);
                return;
            }

            // The facade records a game-ending concession synchronously. Show the last person's
            // result while the engine finishes unwinding (a bot may still be mid-decision).
            if (lastHuman && conceded && standing.Winner is { } winner)
            {
                Volatile.Write(ref _finishingLastHumanConcession, true);
                conceder.End(winner.Id, null);
            }
        }

        try
        {
            await concede.WaitAsync(EngineStopTimeout, _time).ConfigureAwait(false);
        }
        catch (TimeoutException) when (!concede.IsCompleted)
        {
            Fault($"The engine did not finish player {playerId}'s concession within {EngineStopTimeout.TotalSeconds:F0}s.");
            return;
        }
        catch (Exception ex)
        {
            Fault($"The engine failed while conceding: {ex}");
            return;
        }
        await WaitForEngineAsync().ConfigureAwait(false);
    }

    // A concession in a game that goes on has no deadline: it completes when the engine takes it up.
    // Only a failure of the engine itself faults the game.
    private async Task ObserveConcessionAsync(Task concession, Guid playerId)
    {
        try
        {
            await concession.ConfigureAwait(false);
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Fault($"The engine failed while player {playerId} conceded: {ex}");
        }
        catch (Exception) { /* we are stopping; the end is already reported */ }
    }

    private void Subscribe()
    {
        _subscriptions.Add(_facade.SubscribePrompts(OnPrompt));
        _subscriptions.Add(_facade.SubscribeEnvelopes(OnEnvelope));
        _facade.EventBus.Subscribe<PlayerLostEvent>(OnPlayerLost);
    }

    // The engine has applied CR 800.4a. Stop a bot-only continuation because nobody is left to watch.
    private void OnPlayerLost(PlayerLostEvent lost)
    {
        if (lost.Reason != LeaveReason.Conceded) return;
        var remaining = _facade.SeatsAsSetUp.Where(p => !p.HasLost).ToArray();
        if (remaining.Length > 1 && remaining.All(p => SessionOf(p.Id) == null)) RequestStop();
    }

    private SeatSession? SessionOf(Guid playerId) =>
        Array.IndexOf(_playerIds, playerId) is var seat and >= 0 ? _sessions[seat] : null;

    // Engine thread. Enqueue only.
    private void OnPrompt(PromptDto prompt)
    {
        _hooks.OnEngineCallback?.Invoke();
        var prompted = SessionOf(prompt.PlayerId);
        OnSnapshotPublished(prompted);
        lock (_cardNameGate) PublishCardNameWait(prompt.CardNameView == null ? null : prompt);
        prompted?.Enqueue(new PromptMessage(prompt));
    }

    // Called under _cardNameGate. No private prompt fields cross to another seat.
    private void PublishCardNameWait(PromptDto? prompt)
    {
        var previous = _cardNamePrompt?.PlayerId;
        _cardNamePrompt = prompt;
        if (previous == prompt?.PlayerId) return;
        foreach (var session in _sessions)
            if (session != null && session.ViewerId != prompt?.PlayerId)
                session.Enqueue(new AwaitingCardNameMessage(prompt?.PlayerId));
            else if (session != null && previous != null)
                session.Enqueue(new AwaitingCardNameMessage(null));
    }

    // Engine thread. Enqueue only. The facade publishes every seat's snapshot when one seat is asked
    // something, and a viewer may already have drained the preceding events against an older one.
    // A seat is told only if its own view changed (SeatSession.TryDequeue).
    private void OnSnapshotPublished(SeatSession? prompted)
    {
        foreach (var session in _sessions)
            if (session != null && session != prompted)
                session.Enqueue(SnapshotChangedMessage.Instance);
    }

    // Engine thread. Enqueue only. Each seat gets its own CR 706 masked variant.
    private void OnEnvelope(EventEnvelope envelope)
    {
        _hooks.OnEngineCallback?.Invoke();
        foreach (var session in _sessions)
        {
            if (session == null) continue;
            var dto = envelope.PerPlayer is { } perPlayer && perPlayer.TryGetValue(session.ViewerId, out var mine)
                ? mine
                : envelope.Public;
            session.Enqueue(new EventMessage(dto));
        }
    }

    private void EndAll(Guid? winnerId, string? faultText)
    {
        foreach (var s in _sessions) s?.End(winnerId, faultText);
    }

    /// <summary>A line for this computer's log: detail the seats of a shared game are not told.</summary>
    internal void Diagnose(string line)
    {
        // Reporting must never prevent a refusal, a prompt or the final result from being delivered.
        try { (_options.Diagnostics ?? Console.Error.WriteLine)($"[majik.client] game {_facade.GameId}: {line}"); }
        catch (Exception) { /* The host's diagnostic sink is unavailable. */ }
    }

    private void Fault(string text)
    {
        if (_options.Online)
        {
            // An exception's text never leaves this computer, nor goes into a shared game's log.
            Diagnose(text);
            text = GuestText.Fault;
        }
        EndAll(null, text);
        RequestStop();
    }

    private async Task RunEngineAsync()
    {
        // Everything the engine does from here on (including continuations resumed by
        // SubmitAsync on other threads) carries this flow's fault route.
        using var faultScope = EngineFaultRouter.Enter(OnEngineFault);
        try
        {
            var seed = _options.Seed;
            await _facade.StartFullGameAsync(
                // The seating is the setup's, so a seat index is the engine's slot. A private game
                // draws the starting player itself when nobody chose one (CR 103.1).
                firstPlayerSlot: seed is { } drawn ? StartingSlot(_options.FirstSeat, drawn, SeatCount) : _options.FirstSeat,
                maxTurns: _options.MaxTurns,
                ct: _cts.Token,
                rng: seed is { } s ? new Majik.Core.Random.GameRandom(s) : null,
                // The facade never applies these to a bot seat.
                autoPassPrefsProvider: _options.AutoPass ? _ => AutoPassPrefs.Default : null).ConfigureAwait(false);
            var result = await _facade.FullGameTask!.ConfigureAwait(false);
            EndAll(result.Winner?.Id, null);
        }
        catch (Exception) when (_cts.IsCancellationRequested)
        {
            // We stopped it (dispose or an earlier fault); the end is already reported.
        }
        catch (Exception ex)
        {
            Fault($"The engine stopped with an error: {ex}");
        }
    }

    // Engine thread (inside the event bus). Must not throw and must not block.
    private void OnEngineFault(Exception ex, GameEvent @event)
    {
        if (_cts.IsCancellationRequested) return; // collateral of a stop we asked for
        Fault($"An engine event handler failed while handling {@event.GetType().Name}: {ex}");
    }

    private void RequestStop()
    {
        try
        {
            // Callbacks run on the thread pool, not on the caller (UI or engine) thread.
            _ = _cts.CancelAsync();
        }
        catch (ObjectDisposedException) { }
    }

    private Task<bool> StopEngineAsync()
    {
        RequestStop();
        return WaitForEngineAsync();
    }

    private async Task<bool> WaitForEngineAsync()
    {
        try
        {
            await _engineTask.WaitAsync(EngineStopTimeout, _time).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }
}
