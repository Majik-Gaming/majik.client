# CLAUDE.md

Rules for agents working in **majik.client**, the Godot 4 (.NET) desktop client that runs the Majik
engine in-process. This file holds only what you must do or must not do. Reference for each area
is in `docs/reference/` and is read on demand. **A feature pull request edits its topic document,
not this file**; change this file only to change a rule.

Board, agents, merging and the umbrella rules: [`../CLAUDE.md`](../CLAUDE.md). Engine
rules: [`../majik.core/CLAUDE.md`](../majik.core/CLAUDE.md). Design:
`../docs/superpowers/specs/2026-11-27-godot-desktop-client-design.md`; plan:
`../docs/superpowers/plans/2026-11-27-godot-desktop-client-m1.md`. The code decides; the plan is history.

## Build and test ([testing](docs/reference/testing.md))

The engine is the sibling checkout `../majik.core`. Its projects do not see this repo's
`nuget.config`, so pass the nuget.org source:

```powershell
dotnet restore Majik.Client.sln --source https://api.nuget.org/v3/index.json
dotnet build   Majik.Client.sln --no-restore
```

- Run tests only through the slot wrapper, one test project per run, after one build:
  `../majik.core/tools/test-slot.sh -- dotnet test <one project> --no-build --filter "..."`
  (`..\majik.core\tools\test-slot.ps1` from PowerShell). **At most 3 test runs exist on the machine
  at once**; the wrapper waits for a free slot, so never poll for `testhost`. A solution-wide run
  needs `-m:1`. Locally run only the tests that cover the change; green CI is the full-suite evidence.
- A test of a situation places it (`PlacedGame`) and answers by script; never loop over seeds until
  a bot game happens to reach it. `Category=FullGame` is only for tests of whole games.
- Tests never listen on a public interface and no result depends on real time
  (injected `TimeProvider`).
- Never change user- or machine-level NuGet config. Never edit `../majik.core` from a client task;
  engine changes are separate pull requests there. Name the client impact in an engine PR.
- Sign off commits (`git commit -s`, DCO), one conventional message per task. Cite Comprehensive
  Rules numbers where a rule decides behaviour.

## Layers ([session and engine](docs/reference/session-and-engine.md))

```
Godot project (game/)                     renders view state, raises intents; main thread only
Majik.Client.Ui                           Godot-free UI logic: layouts, selections, auto-pass (tested)
Majik.Client.Presentation                 view state, prompt models, intents, image cache (no Godot)
Majik.Client.Session                      IGameSession; LocalGameSession wraps GameFacade
Majik.Core.Api / Majik.Core / Majik.Bot   from ../majik.core
```

- The engine runs in-process, reached only through `IGameSession` over `GameFacade` and the
  `Majik.Core.Api` DTOs, prompts, events and commands. **The client never re-implements a rule:**
  legality, costs, counts and wording come from the prompt and state DTOs; it judges no card.
- Dependencies point down. No `Majik.Core` type other than `Majik.Core.Api` in `Presentation`'s
  public API or in any Godot script (`Session` may use engine types internally).
- The engine never runs on Godot's main thread; session callbacks never touch Godot objects.
- Godot scripts hold no game logic; gestures become commands in `Presentation` (`Match/Intents`).
- Nothing assumes two seats, one human seat or that the viewer is seat 0 (2 to 5 seats).
- Every colour and size is in `theme/Tokens.cs`; no per-node colour overrides outside the card
  scene, plates and arrows ([godot-ui](docs/reference/godot-ui.md)). Close a modal with `Close()`.
- `net10.0`, nullable on, warnings are errors. Apache-2.0.
- Never open the Godot editor GUI. Godot is fetched by `tools/get-godot.ps1` into `tools/godot/`
  (gitignored); no system installs.

## Visual check ([visual-check](docs/reference/visual-check.md), README "Visual check")

- **Automated runs never show a window or take focus.** Every rendering run goes through
  `tools/VisualCheck hidden -- <godot> ...` (`tools/visual-check.ps1` does it by default). Never
  start a bare Godot window from an automated task; `tools/run.ps1` is for a person.
- Tiers: `tools/visual-check.ps1` (Quick, about 3 minutes) **after every UI change**; `-Scenes <n>`
  for a few scenes; `-Full` **before a milestone or after a larger feature**; `-DesignReview` and
  `-Motion` on request. It is not in `dotnet test`. **The UI scenario tests are a CI check**
  (`ui-scenarios`): a change that moves a scenario golden updates it in the same pull request. The gallery goldens are not:
  compare all four sizes with `-Gallery`.
- Goldens (`tests/golden/`) change only with `-UpdateGolden`, after looking at the diffs. Allowed
  layout overlaps are added to `LayoutAuditRules` with a test, never suppressed in Godot code.
- The via-UI driver and the scenario host send real input (`debug/UiInput`) and never call
  `Intents` or the session to play.

## A build is ready for a hand test only when click-driven games pass

Prompts must be answerable on screen, and that is proved before a build is called ready:
`tools/click-games.ps1` passes for the decks under test (default Yawg vs Burn, both seats, seeds
1-5, `--policy=thorough`), and the handoff states what was and was not driven through the UI: decks,
seats, seeds, prompt kinds driven, what the client answered itself (auto-pass), and anything not
played this way (other decks, cards never drawn, online play). Details:
[visual-check](docs/reference/visual-check.md#click-driven-games).

## Card images

**Card images are never in the repository, issues, commits, goldens or screenshots** (owner
decision, 2026-11-28). The runtime image cache lives in the Godot user folder. Screenshots from
`--autoplay --live` (`docs/screenshots/live/`) are never committed. Scryfall rules (generic
`User-Agent`, at most 10 requests a second, cache forever, only the card name sent):
[cards and images](docs/reference/cards-and-images.md). Automated tests never touch the network.

## Releases ([releases](docs/reference/releases.md))

- **Publish only with `tools/release/publish-release.ps1`** (`-DryRun` checks without `gh`). It
  enforces the trademark notice (Wizards of the Coast) in the zip `README.txt` and on the release
  page and checks the published zip is the tested one.
- A release with Epic lobbies uses `tools/export-windows.ps1 -Eos` with the RELEASE credentials,
  never the dev ones. Never commit Epic SDK files or credentials, never print ids or the secret.
  Run `tools/online-smoke.ps1` on the release export first ([online play](docs/reference/online-play.md)).
- Any change to `release/EPIC-TERMS.txt` or `release/PRIVACY.txt` needs the owner's review;
  `PRIVACY.txt` must stay true of the code, so change it with the feature it describes.

## This repository is public

No personal details or local paths in issues, commits or files. The only runtime network use is the
Scryfall image cache (off by setting or `--offline`), MTGJSON's deck lists when the player asks for
them (off with `--offline`; [precon decks](docs/reference/decks-formats-commander.md#precon-decks)) and
online play.

## Topic documents (`docs/reference/`)

| Document | Holds |
| --- | --- |
| [session-and-engine](docs/reference/session-and-engine.md) | `GameHost`, sessions, seats, threading, concede, faults |
| [prompts](docs/reference/prompts.md) | prompt kinds, priority and pass, casting, mana, targets, combat, optional choices |
| [match-view-and-log](docs/reference/match-view-and-log.md) | `MatchView`, game log wording, added text, stack nodes, game over |
| [table-layout](docs/reference/table-layout.md) | arena, ranks, hand, hover preview, arrows |
| [zone-fan-and-piles](docs/reference/zone-fan-and-piles.md) | zone fan, graveyard and exile piles, picks in a pile |
| [godot-ui](docs/reference/godot-ui.md) | scenes, theme, scale, buttons, baked faces, motion, keyboard, debug switches |
| [decks-formats-commander](docs/reference/decks-formats-commander.md) | deck select, import, formats, Commander |
| [cards-and-images](docs/reference/cards-and-images.md) | printed text, Scryfall cache, refused cards |
| [online-play](docs/reference/online-play.md) | Epic lobbies, online screens, smoke run |
| [visual-check](docs/reference/visual-check.md) | layers, audit rules, golden mode, click-driven games |
| [releases](docs/reference/releases.md) | export, zip, Epic build, trademark notice |
| [testing](docs/reference/testing.md) | test conventions, guard tests, full-game suites, census |
