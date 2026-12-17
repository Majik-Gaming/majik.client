# Session layer and the engine in-process

How `Majik.Client.Session` runs the engine and what the rest of the client may rely on. Layer rules: [`CLAUDE.md`](../../CLAUDE.md) "Layers".

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- `IGameSession` is the only thing the rest of the client knows about a game. Its names and
  signatures are fixed by the plan's "Shared interfaces" block; do not rename them.
- `GameHost` owns one engine game (facade, engine task, fault routing, disposal) and is
  seat-agnostic (#188): `GameHostOptions.Seats` is a list of 2 to 5 (`GameFacade.MaxSeats`), a seat
  is its index in it (the engine's setup order), and each is `SeatController.Human` (default
  `RemoteAgent`, driven through `host.SessionFor(seat)`) or `SeatController.Bot`
  (`BotPlayerAgent`, `BotPolicy.Heuristic` by default; never make MCTS the default). The game is
  built from `GameHost.NewSetup`, which makes every card, sideboards included: a seeded game with
  `GameFacade.Create`, a private one with `GameFacade.CreatePrivate`. `GameHost.DeckFor` is the one place that says what a seat
  is dealt, commanders included (CR 903.3). Nothing may assume two seats, one human seat or that the
  viewer is seat 0. The client uses none of the facade's two-seat members.
- `LocalGameSession` is a thin wrapper: human = seat 0, bots = seats 1 upward (`LocalGameOptions.
  OtherDecks`, in turn order; "Bot — Burn" alone, "Bot 2 — Burn" at a larger table). Disposing it
  disposes the host. `FirstSeat` null draws from the seed (CR 103.1; at two seats the same draw as
  the engine's `BotSeat.FirstPlayerSlot`).
- Online play is two seats of the same list: host 0, guest 1. `OnlineHost.Start` refuses a format
  outside `MatchFormat.Online` (Commander online is a later stage).
- A hosted online game has no seed (#340): `GameHostOptions.Seed` null makes a private game. The
  engine keys ids, shuffles, the starting player and random choices from a secret root that stays in
  the host's facade and in its save, so a restore calls `GameHost.NewSetup` again and never reseeds.
  Its seats are all human. Tests seed a loopback game through the internal `HostSettings` seed, or
  fix a private game's keys with `SessionTestHooks.CreatePrivate`. The client keeps no save of a
  hosted game: closing the host ends it.
- Only the guest's seat view goes on the wire (`HostForwarder`). Even a short engine message with
  a rule citation can name a hidden card. `Online/GuestText` uses fixed guidance for refusals and
  reversal notices, selected from the command or the guest's own prompt. A refused payment leaves
  that prompt open for another attempt. The host's `Diagnostics` receives the original details.
  Both seats receive a fixed fault message. Never send a save, a seed, a key or host options.
- The engine runs inside `Task.Run`; engine callbacks (prompts, events) only enqueue onto each
  seat session's `ConcurrentQueue<SessionMessage>`, which the UI thread drains with `TryDequeue`.
- A refused answer comes back as `SubmitResult.Rejected(reason)` and the same prompt stays
  pending (the engine raises no new prompt); `SubmitAsync` never throws for a rejection.
- `GetState()` off the engine thread returns the engine's published snapshot (exact at a prompt).
  When one seat is asked something (a prompt, or a bot deciding), the other seats get a snapshot
  refresh through their queues, because they may have read the events before it was published. It is
  delivered only if that seat's own masked view changed, so another seat's private choice (a proposal
  taken back, CR 708.2) is not announced. A remote seat can receive it in a batch carrying state alone.
- `ConcedeAsync` calls `GameFacade.ConcedeAsync` at any table size. The conceder loses and leaves
  (CR 104.3a, 800.4a). A sole remaining player wins (CR 104.2a). With two or more players remaining,
  the conceder sees their loss immediately and the engine continues for the people still seated.
  Another player's open prompt may delay the engine's departure processing (#256).
- The last person to concede sees their loss immediately. The host stops any remaining bot play
  after the engine applies the concession, because nobody is left to watch. Disposal from the
  result screen gives the engine time to apply the departure before requesting a stop itself.
- Event-handler faults (`GameFacade.OnEventHandlerError`, process-wide static) are routed per
  game through `EngineFaultRouter` to that game's `EndedMessage(Faulted)`.
- Bot seats are built in one place, `GameHost.CreateBot`: the engine's `BotSeat.Create(player,
  deck, seed, strategy)` (#45), the same bot the engine's full-game gate plays; who plays first
  in a seeded game when no one chose is `GameHost.FirstPlayerSlot(seed, seats)`.
