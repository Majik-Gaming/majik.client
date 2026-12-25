# Tests

How the client tests are written and what the guard tests enforce. Commands and the test-slot rule: [`CLAUDE.md`](../../CLAUDE.md).

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

A test about a situation places it (`PlacedGame`, or `GameFacade.Place` through
`SessionTestHooks`), answers each prompt by script and runs in CI (#241). Never loop over seeds
until a bot game happens to reach it. Placing is not casting: a card the engine refuses to cast can
still be on the table (one with no implementation has no abilities there). A test that must cast
such a card uses `[ProvedCardFact("name", "issue")]`, skipped until the engine proves it. `Category=FullGame`
(not run by CI) is only for tests whose subject is whole games, each with a
`[Trait("WholeBotGames", "why")]` on the next line. Guard: `WholeBotGameGuardTests`.
`.github/workflows/whole-game-sweeps.yml` runs them every night (and on manual dispatch) against
engine `main` (#249). A failed run lists affected tests in the Actions summary
(`tools/report-sweeps.ps1`; `-DryRun` prints it locally). The sweep artifact contains the TRX details.
Track follow-up in the [Majik Project](https://github.com/users/bg9m9r/projects/4).

If you are reviewing a pull request and a small job such as `dco` is still running well past its usual
time after the other checks finish, cancel that run (`gh run cancel <run>`) and rerun it once
cancellation completes (`gh run rerun <run>`).

Tests never listen on a public interface (#124), and the shipped game has no TCP play at all (#143):
the TCP transports (`TcpHostTransport`, `TcpGuestTransport`, the address `Invite`) live only in
`tests/Majik.Client.Session.Tests/Online/Tcp/`, next to the in-process `LoopbackTransport`. Every test
hosts through `TestHost.Listen` (loopback: IPv6 `::1` where available, else `127.0.0.1`; connect to
`host.TcpAddress()`, not a literal) and joins through `TestHost.Join`. `LoopbackHostGuardTests` fails a
test that calls `TcpHostTransport.Listen` or binds `IPAddress.Any` itself, and fails if `game/` or
`src/` mention a TCP transport, a raw socket or listener (`TcpClient`, `UdpClient`, `HttpListener`,
`.Bind(`, `IPAddress.Any`), a relay mode other than `ForceRelays`, or Direct connect (the debug-only
`ScenarioHost` is exempt). Denying a Windows Firewall prompt for `testhost`,
`dotnet` or `Majik` during tests is safe: nothing needs a non-loopback connection.

No result may depend on how much real time passes (#119, `RealClockGuardTests`): production code reads the
clock through an injected `TimeProvider`, and waits through it wherever a test checks the timing; a test uses `FakeTimeProvider` and, where real threads must
catch up, waits for a condition (`Eventually.True`), never for a few milliseconds between clock steps.
A condition waited for before advancing the clock must become true only once the timer is set (`SlowToArmClock`
in the online tests shows a signal that comes too early).

xUnit + FluentAssertions. Session tests start real engine games, so they share the
`EngineSession` xUnit collection (no intra-collection parallelism). `FullGameTests` plays the
scripted human (`SimplePromptAnswerer`) against the bot under both `AnswerPolicy.Active`
(plays lands, casts, attacks with everything eligible) and `AnswerPolicy.Passive`: every
ordered pair of the decks the engine deals (`BuiltInDecks.Names`; the game count changes as decks become available) x seeds 1-3 x both policies, split over eight
`FullGameTests_ShardN` classes so xUnit runs them in parallel; about 80 s on 16 threads. Known
engine defects that stop a game are listed in `tests/Majik.Client.Session.Tests/KnownStuckGames.cs`
and skipped with a reason. With the engine's default combat budget a game is reproducible per
seed only on an idle machine (the deep combat pass is wall-clock bounded; `SameSeedTests` replays
two games with a generous budget), so defects that strike only some runs are matched by failure
signature (`KnownStuckGames.IntermittentFaults`) and written to the test output, not failed.
Every prompt a full game raises for the scripted human is also checked against what is clickable
(#93, `Ui.Interaction.PromptReach`, from the same `PickHomes` / `PromptSurfaces` model the screen
draws): every legal choice has a clickable home (board, hand, stack, a lit pile and the fan it opens into, or the
prompt's panel; a permanent in a pile comes up as the ones above it are picked) and something is always clickable (a choice, pass, done, decline or cancel); a miss
fails the game naming the prompt kind, the card, the choice and its zone, with deck pair and seed.
`SimplePromptAnswerer` tries each cast option once per priority window, and never casts the same
card twice in one step (the stack growing and emptying does not reopen it): a card offered again
after it was cast and not taken back, back in the zone it was cast from with the state moved on, is a
no-op cast (a refused cast leaves the state as it was and is not one; a flashback recast is not one) (`SimplePromptAnswerer.Findings`, by name),
written as `FINDING` in the full-game output and as `via-ui: no-op casts` in a via-UI run.
Add an entry only with the exact failure text and a repro (none today: since engine d8a8563a a
cast with no choosable mode or no target offers `CancelCastCommand`, and the scripted player takes
the cast back).
Active and Thorough also take the first card at every other optional pick (minimum 0, maximum 1)
whose candidates are all in the `Sideboard`, `Exile`, `Hand` or `Graveyard` zone (Karn, the Great
Creator −2, the Wishes, #169; "you may" picks, engine #5199; alternating by seed like "up to"
targets); every other minimum-0 choice takes nothing. Guard: `KarnWishPickTests`.
`AnswerPolicy.Thorough` (as Active, and it also activates each non-mana ability offered once per
step, before the land drop: fetches, sacrifice costs, channel, loyalty) drives
`DeckPromptCensusTests`. With an `AnswerUsage` shared across games it tries each way to cast a
card (split halves, fuse, evoke) and each ability (`AbilityNames.Key`: "Grist, the Hunger Tide|ability
3") least-used first; a planeswalker with a loyalty ability never used and not offered yet uses its
"+" ability to build toward it; an {X} spell waits until a plain count of untapped mana sources
allows X = 1 (cast at once it would be X = 0 with no prompt); X is the engine's maximum, and an X
with no bound (paid in life) is once per game more than your life, to reach the engine's "Cannot
cast" notice. The census: the owner's decks (Yawg and Burn), main deck and sideboard, in both
seats: 20 main-deck games, then sideboard-heavy games (`SessionTestHooks.DeckCards`, by seat
index: the bot plays its whole sideboard and its `BotTargets`, the human every card of its 75 not yet seen
plus the cards a missing fact needs) until every card of the human's 75 was cast or played and
every `Required` fact was reached (Toxic Deluge's X and its "Cannot cast" notice, an opponent's
Sheoldred's Edict pick, a modal spell's mode then targets, Grist's three loyalty abilities,
Tear and fused Wear // Tear), at most 60. A fused cast needs
both targets and its mana at once, so the census calls `AnswerUsage.WaitForFuse` (each half is cast
once, then held until the fused cast) and, once only that fact is missing, gives the human its lands
and that card. `EngineGaps`
lists facts an engine defect keeps out of reach (printed; reaching one fails the test so it moves to
`Required`). Every prompt must classify (never `UnknownPrompt`). The output is a census (prompt
kinds, options, choices, X chosen against the engine's maximum), a per-card table (`CARD name |
uses | how | prompts it produced`), each human ability with the prompts it produced (`ABILITY`),
the bot's casts and its reversed casts per game (`CastReversals`; the full-game suite prints `BOT
REVERSALS` and `GAME ... Won/Lost/Draw in N turns`). `UndyingLogTests` (a Young Wolf that
Yawgmoth sacrifices, through the view model): each move announced once, no event making two visible
log lines, and the return in the log.
`CastCostCheck` (in the census and `TaxedCastCostTests`, Thalia and Trinisphere on the other side)
asserts that a cast option's cost is what the following mana prompt asks (engine #3833, CR 601.2f).
## Seeds replay the same game

- A seed replays the same game: the bot is the engine's `BotSeat.Create` (engine #3906), whose
  combat search is bounded by work (`SimCombatWorkBudget`), not time, and random rules choices are
  seeded (engine 66cabd6f). `SameSeedTests` plays seeded games twice with the default options and
  compares every command and event. `BotPolicy.Mcts` is still wall-clock bounded (MCTS budget), so
  it does not replay.

## Skipping the full-game suite

`dotnet test <project> --no-build --filter "Category!=FullGame"` leaves out the full-game suite (CI does the same; the nightly "Whole-game sweeps" workflow runs it). Run it through the slot wrapper ([`CLAUDE.md`](../../CLAUDE.md)).
