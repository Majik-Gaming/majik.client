# majik.client

Desktop client for **Majik**, an open-source Magic: The Gathering rules engine. It is a Godot 4
(.NET) app that runs the engine in the same process. Play against the built-in bot on your own
computer, or play a friend online (one player's computer hosts the game; there is no server).

This is an early alpha: some cards are not implemented and some rules may be wrong. Status and
plans live on the [project board](https://github.com/users/bg9m9r/projects/4).

## Download

Windows builds are on the [releases page](https://github.com/Majik-Gaming/majik.client/releases). Unzip
anywhere (nothing is installed) and run `Majik.exe`. The build is not signed, so Windows may show
"Windows protected your PC": choose "More info", then "Run anyway".

## Report a bug

Use the [bug report form](https://github.com/Majik-Gaming/majik.client/issues/new?template=bug_report.yml). It asks for
the version, the format, the cards involved, the steps and the log, and says where the log is. Report
a security problem [privately](https://github.com/Majik-Gaming/majik.client/security/advisories/new).

## Playing

- **Play against the bot**: pick one of the built-in decks or one of your own, then each bot's
  deck. The bot uses the heuristic policy. Every prompt the engine raises has a screen.
- **Play online**: see below.
- **Decks**: the engine's bot decks (for example Burn, Prowess, Yawgmoth, Affinity), and **Import a
  deck list** on the deck screen: paste an MTGO, Moxfield, Archidekt or Arena text export. A deck
  holding a card that is not fully proved yet is listed as not available, with what it waits on. A list plays only when the engine accepts every card of its
  main deck and sideboard; the rest are listed with what they wait on. Imported decks are **saved on
  this computer**: you can rename and delete them, and you and any bot can play them in games against
  bots. There is no deck builder yet.
- **Format**: Modern unless you change it with **Format** on the deck screen (Standard, Pioneer,
  Legacy, Vintage, Pauper, Commander). A deck the format does not allow is marked with the reason and
  starts no game. Online, the choice applies to a game you host; a joined game uses the host's format.
  Commander is not offered online.
- **Commander decks**: import a list with a Commander section (Moxfield, Archidekt) or a Magic Online
  list with the commander in its sideboard; otherwise choose Commander and click the legendary card
  that is the commander (two make a pair). The deck is checked as you go, and each problem names its
  card. Commander games are played against bots, with 2 to 5 players.
- **Settings** (main menu): sound cues (volume and mute per channel, mute when the window loses
  focus), reduce motion, pay mana automatically, download card images, clear the image cache, and in
  builds with online play, forget your online id. Window mode, full control, phase stops and your online name are
  kept as well. They live in `settings.cfg` in the Godot user folder.
- **Keys**: Space is the big button (pass, attack, confirm), Esc cancels or closes, L hides or
  shows the log. Tab or an arrow key moves focus between cards you can act on, Enter acts on the
  focused card.

### Play online

One player hosts, the other joins. The host's client runs the game and the guest's client shows
its own seat of it, so the host's computer holds the whole game: play with people you trust.

- **Both** need the same build. The handshake compares the client version and a fingerprint of the
  engine, card data and bot, and refuses a mismatch with a readable reason. Two builds from source
  made in different folders do not match.
- **Private shuffles** require a host build that includes [#342](https://github.com/Majik-Gaming/majik.client/pull/342).
  The host's game draws its shuffles, starting player, random choices and object ids from a secret
  that stays on the host's computer. The v0.2.0-alpha.6 release and earlier builds lack this protection.
- **Play online** (main menu) > your name > pick a deck > the Play online screen: the public games
  of players on the same version (Join), Host a public game, Host a private game (shows an invite to
  copy, `majik://eos/...#CODE`), and Join with an invite (`majik://eos/...` only).
  Online play needs a build made with Epic's SDK ([online play](docs/reference/online-play.md)); other
  builds say online play is not available. Games always go through Epic's relay servers, so the
  other player never sees your IP address.
- **Drops:** a lost link waits 90 seconds for the player to reconnect (a banner counts down); after
  that the missing player loses. A player who quits ends the game at once.
- `tools/online-smoke.ps1 [-Seed N] [-DropAtTurn N] [-Exe path]` plays one Epic private game between two
  copies of the build (a host and a guest signed in as a second Epic user) as a check. `-Seed`
  seeds the scripted players' choices; the hosted game's shuffles differ every run.

### Card images

Images come from [Scryfall](https://scryfall.com) the first time a card is shown and are cached in
the Godot user folder (`%APPDATA%/Majik/cache/cards` on Windows), never in this repository. Requests
carry only the card name, a `MajikClient/0.1` User-Agent and an Accept header, at most 10 a second.
Without a network, or with the setting off, or with `--offline`, every card is drawn as a plain
frame (colour gradient, name bar, art window, P/T plaque). No card art is committed anywhere in
this repo: not in the source, tests, goldens or screenshots.

### Fonts

The theme uses Inter for body text and Marcellus / Marcellus SC for names, numbers and headlines.
They ship in `game/assets/fonts/` under the SIL Open Font License 1.1 (licence texts beside them)
and are exported with the game.

## Layout

```
Majik.Client.sln
game/                             Godot 4.7.2 .NET project: scenes, theme, match screen, debug tools
src/Majik.Client.Ui/              Godot-free UI logic: layouts, card faces, selections, auto-pass, audit rules
src/Majik.Client.Presentation/    view model, prompt models, intents, card text, Scryfall image cache (no Godot)
src/Majik.Client.Session/         IGameSession; GameHost (engine on a background task); LocalGameSession;
                                  Online/ (host, guest, invite, handshake, wire protocol)
src/Majik.Client.Online.Eos/      Epic lobbies (needs Epic's SDK; not in the solution)
tests/                            xUnit tests per library, UiScenarios, golden images
docs/reference/                   how each area works
release/                          Epic terms and privacy notice shipped with online builds
tools/                            get-godot, run, export-windows, click-games, visual-check, online-smoke,
                                  release/ and helpers
```

The Godot project renders view state and raises intents on the main thread. The engine
(`Majik.Core`, `Majik.Core.Api`, `Majik.Bot`) comes from the sibling checkout `../majik.core`; the
client talks to it only through `IGameSession`, which wraps the engine's `GameFacade`.

## Build and test

Prerequisites: the .NET SDK in `global.json` (10.0.104 or a later feature band), and a checkout of
[`majik.core`](https://github.com/Majik-Gaming/majik) beside this repo (`../majik.core`), which the
client references by `ProjectReference`. The engine projects do not see this repo's
`nuget.config`, so pass the nuget.org source explicitly:

```powershell
dotnet restore Majik.Client.sln --source https://api.nuget.org/v3/index.json
dotnet build   Majik.Client.sln --no-restore
dotnet test    Majik.Client.sln --no-build
dotnet test    Majik.Client.sln --no-build --filter "Category!=FullGame"   # skip the full-game suite
```

The `FullGame` category (`FullGameTests`) plays a scripted-human game for every ordered pair of
available built-in decks with seeds 1, 2 and 3, under an active and a passive policy (the game
count grows with the decks). `DeckPromptCensusTests` plays the Yawgmoth and Burn decks, main deck and
sideboard, until every card has been cast or played, and checks that every prompt the engine raises
has a screen (never `UnknownPrompt`). CI leaves the category out; the "Whole-game sweeps" workflow
runs it every night against engine `main` and reports failures in the Actions summary. The UI scenario tests
skip unless `MAJIK_UI_SCENARIOS=1`
(see "Visual check").

## Run the game

Godot is portable and lives in `tools/godot/` (gitignored). `tools/get-godot.ps1 -From <dir>`
links an existing Godot 4.7.2 .NET folder; without `-From` it downloads the official zip.

```powershell
tools/run.ps1                       # build, then open the game window
tools/run.ps1 -NoBuild -- --offline # no network: cards show as plain frames
tools/run.ps1 -Headless -- --autoplay --seed=1   # smoke run without a window
```

Command-line switches (after `--`):

| Switch | Effect |
| --- | --- |
| `--offline` | Never contact Scryfall; cached images only. |
| `--resolution=WxH` | Window size, e.g. `1280x720`. |
| `--autoplay [--seed=N] [--deck=Burn] [--bot=Yawg] [--policy=active\|passive] [--games=N] [--delay-ms=40] [--timeout-s=90] [--shots=dir]` | Smoke run: walks menu, deck select, match and game over, answering every prompt with `SimplePromptAnswerer` through the real view model and scenes. Exit 0 on success; 1 exception or a missing or damaged engine file, 2 unanswerable prompt, 3 engine fault, 4 no progress, 5 refused answers, 8 `--deck` / `--bot` names a deck that is not available (#205; with neither, deck select's own choice of available decks plays). |
| `--autoplay --online=public\|private --host` / `--join[=invite]` `[--invite-file=path] [--fake-lobbies=N\|unavailable] [--reach] [--eos-fresh-device]` | Online through the Play online screen, every online control pressed by an injected click and the invite typed as keys. Public: the guest joins the oldest listed game. Private: the host writes its copied invite to `--invite-file` (never printed: it names a lobby id), which the guest reads. `--fake-lobbies` uses an in-memory lobby service with N games by others (or one that cannot be reached); `--reach` exits 0 once the clicked control reached the lobby screen. `--eos-fresh-device` signs in as a new Epic user with its own cache, for a second client on one PC. |
| `--gallery --shots=dir [--only=name]` | Scripted boards for every modal and a stress board, captured as PNGs. |
| `--autoplay --format=<id>` | Chooses the format (`modern`, `standard`, `pioneer`, `legacy`, `vintage`, `pauper`, `commander`; `--seats=N` the number of players in Commander) on deck select by clicking the format button and its row; exit 8 when the decks are refused in it (#183). |
| `--autoplay --live[=dir] --turns=N` | Renders a scripted game for N turns and saves the first screen of each prompt kind (not staged) into `docs/screenshots/live/` (never commit them: they show card art). |
| `--freeze-cues` | Holds every event cue (countered flash, trigger pulse, casting glow) at its peak, for screenshots. |
| `--image-dir=path` | Use another image cache folder (debug). |
| `--online` | Let autoplay / gallery download images (they are offline by default). Only the bare flag: `--online=...` picks autoplay's online game. |
| `--quit-after-s=N` | Close as if the window were closed: exit 0, or 1 when the start screen shows that the game could not start. |
| `--audit=dir [--audit-layer=name]` | Run the layout audit on every saved screenshot and record it in `dir/frames-<layer>.json`. With `--autoplay --audit-every [--turns=N]`: capture and audit the screen at every prompt. |
| `--autoplay --via-ui[=mouse\|keyboard]` | Answer every prompt through the screen with real input events (visual check layer 2); exit 6 if an on-screen answer did not work. |
| `--autoplay --clicks[=mouse\|keyboard] [--policy=thorough]` | Click-driven games (#94): as `--via-ui`, but strict: an answer no on-screen control performs, or a board candidate with no node, ends the run with exit 2 naming the prompt and choice (nothing is submitted behind the screen). `--policy=thorough` also uses each non-mana ability once per step. `tools/click-games.ps1 [-Decks Yawg,Burn] [-Seeds 5]` runs every seat pairing hidden and prints pass/fail per game. |
| `--cue-benchmark=on --board-update-check` | Checks card identity, visibility, input and bounded update counts on the crowded board. The Full visual check runs both motion settings at a fixed simulation rate. |
| `--autoplay --import=path[;path...]` | Each list is imported on deck select by clicks and typed text; your deck is the last unless `--deck=` names another; exit 8 if the engine refuses one. `tools/click-games.ps1 -Import tools/sample-decks/burn-moxfield.txt` plays it against the bot. |
| `--decks-dir=path` | Keep saved decks there; automated runs otherwise hold them in memory. `--import-only` exits once the lists are saved. `--deck=` / `--bot=` also take a saved deck's name, `--bot=a;b;c` one per bot. |
| `--gallery --golden` | Deterministic captures for the golden compare (refuses `--online`). |
| `--scenario-host` | Debug builds: serve the UI scenario tests on 127.0.0.1 (random port, printed). |

```powershell
$g = "tools/godot/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe"
& $g --headless --path game -- --autoplay --seed=1        # smoke, no window
```

## Export and release

From the client checkout with the build prerequisites above, run in PowerShell:

```powershell
./tools/export-windows.ps1
./tools/release/pack-zip.ps1 -Version local
```

The export downloads the pinned portable Godot and its matching .NET Windows x64 templates into
the gitignored `tools/godot/` cache. To prime the cache separately, run
`./tools/get-godot.ps1 -ExportTemplates`. The export runs headlessly and produces a self-contained
Windows x64 build in `dist/windows/` (`-Debug` selects the debug template).

Run `dist/windows/Majik.exe`, or extract `dist/Majik-local-windows-x64.zip` and run `Majik.exe`
from the extracted folder. Keep `Majik.pck` and the data folder beside the executable. The package
bundles the .NET runtime. Card images are downloaded and cached at runtime.

To verify the package in Windows Sandbox or a clean Windows VM, copy over the ZIP, extract it,
and run this from the extracted folder:

```powershell
$run = Start-Process -FilePath .\Majik.exe -ArgumentList '--headless', '--log-file', 'smoke.log', '--', '--autoplay', '--offline', '--seed=1', '--delay-ms=0' -WindowStyle Hidden -Wait -PassThru
Get-Content smoke.log | Select-String '\[autoplay\] (game|done|FAILED)'
$run.ExitCode
```

A pass logs a completed game and `done: exit 0`, with process exit code `0`.
Release publishing is documented in [Releasing](docs/reference/releases.md).

## Visual check

`tools/visual-check.ps1` renders the client and checks it by machine, so a person does not have
to look at every screenshot. It is a periodic check, not part of the inner loop: nothing in it
runs under `dotnet test Majik.Client.sln` (the UI scenario tests skip unless
`MAJIK_UI_SCENARIOS=1`). CI runs the UI scenario tests on every pull request that can change the
screen, on `main` when no pull request run tested that tree, and nightly (`ui-scenarios.yml`); the rest
is not a CI gate.

| When | Command | Time (16 threads) |
| --- | --- | --- |
| After a UI change | `tools/visual-check.ps1` (= `-Quick`): layout audit over the gallery + golden compare at 1920x1080 and 1280x720, every scene at both | about 3 min, plus the build |
| A few scenes only | `tools/visual-check.ps1 -Scenes 33` (gallery scenes whose name contains it) | under 1 min |
| Before a milestone, after a larger feature | `tools/visual-check.ps1 -Full`: the gallery at all four sizes (1280x720, 1440x900, 1920x1080, 2560x1440); also builds and runs the Ui/Presentation tests, plays 3 deck pairs x seeds 1-2 by mouse and by keyboard through the screen (audited at every prompt), runs the UI scenario tests, and writes the review pack | see the run times below |
| The gallery alone, on a machine with a graphics card (not a CI check) | `tools/visual-check.ps1 -Gallery [-Size <size>]`: gallery audit + golden compare at all four sizes or those named; with `-UpdateGolden`, how every baseline is refreshed | about 4 min for all four, plus the build |
| Some scenario tests | `tools/visual-check.ps1 -Tests "FullyQualifiedName~BoardScenarios"` | |
| Accept the current look | `tools/visual-check.ps1 -UpdateGolden` (rewrites `tests/golden/`; never touched otherwise) | as Quick |
| Design review (online, real card images) | `tools/visual-check.ps1 -DesignReview`: every gallery scene plus two via-UI playthroughs (Prowess vs Burn, Dimir Midrange vs Azorius Control; the first screen of each prompt kind and the board every third turn from turn 6) at 1440x900 and 1280x720, all images fetched before any capture; a JSON sidecar per frame and contact sheets, in `artifacts/visual-check/design-review/` | several minutes |
| Motion (also in `-Full`) | `tools/visual-check.ps1 -Motion`: Godot's movie writer over a short via-UI game (Prowess vs Burn, seed 1, offline): `motion/prowess-vs-burn-s1.avi` (30 fps, 3 turns, to watch) and a 15 fps PNG sequence for 2 turns with contact sheets in `motion/1440x900/` | about 40 s |
| Compare with the Nightglass mockups | render the mockups to PNG, shoot the gallery's mockup scenes (`--gallery --only=mock`), then `dotnet run --project tools/VisualCheck -- fidelity --mock <mockup pngs> --build <shots> --out artifacts/visual-check/fidelity/offline --pairs "Nightglass=90-mock-respond-to-bolt,Attack=91-mock-attack,..."` | |

Rendering runs never show a window or take focus: Godot runs on its own hidden Win32 desktop (`tools/VisualCheck hidden`) with the audio off; `-Visible` shows the windows when debugging the tool. Output goes to `artifacts/visual-check/` (gitignored): `report.html` (open it), `report.json`,
`golden/` (captures, diff images, `golden.json`), `audit/` (frame records), `review/`. A run
clears the folder except `fidelity/`, `design-review/` and `motion/` (other commands write those). The exit
code is 0 only when every hard check passed. `-ChangedOnly` packages only frames whose golden
changed or that have audit findings.

What each layer catches, and what it does not:

1. **Layout audit** (`game/debug/LayoutAudit.cs`, rules in `Majik.Client.Ui.Audit`): controls
   off screen or clipped, unintended overlaps, text under the size floor or below contrast
   4.5:1 (3:1 at 24 px and up; from the theme colours, composited over the table gradient), a
   prompt with no enabled answer control or an unlabelled primary button, a modal with no
   focused control, highlights that do not match the prompt, a dimmed card that is clickable,
   a glow colour off the fixed mapping, engine-defect text on screen (outside the scene made to
   show it), the stack and log columns intersecting or a column's banner leaving it, nodes at
   (0,0), outside their region, still moving after
   the screen settled, or duplicated. It does not judge taste (spacing, hierarchy), images, or
   anything drawn without a Control (arrows).
2. **Via-UI play** (`--autoplay --via-ui[=mouse|keyboard]`, `game/debug/UiDriver.cs`): the
   scripted answerer decides what to answer; the driver finds the on-screen control and sends
   real input (mouse with a hit test; or Tab / Enter / Space / Esc only). A missing, hidden,
   covered or dead control, or a click that sends nothing (or something else), fails with a
   screenshot. It does not cover prompts the games never reach (the report lists them; the
   gallery and the scenario tests cover those).
3. **Golden images** (`--gallery --golden`, `tools/VisualCheck`): every gallery scene at each
   size against `tests/golden/<size>/`; a pixel counts as changed when a channel differs by
   more than 24/255, and a scene fails above 0.1% changed. A capture with no baseline fails, and so does a baseline of a captured size with no capture (a scene removed, renamed or skipped), except in a `-Scenes` run. Golden mode is deterministic (painted
   frames, no motion, cues frozen, real mouse ignored, a fixed clock, 1440x900 default) and
   refuses `--online`. It catches any visual change, wanted or not; it says nothing about
   whether the new look is right. If the project fonts are absent the default font is used in
   both baseline and capture (the log says which).
4. **Review pack** (`artifacts/visual-check/review/`): each frame with a JSON sidecar (purpose,
   prompt, expected headline / buttons / glows, audit findings, golden change and diff),
   `contact-sheet-N.png` (12 labelled thumbnails each) and `rubric.md` for a vision reviewer
   (checks against the Nightglass mockups; output: a JSON list of scene, severity, region,
   issue, fix). Nothing scores it automatically.
5. **UI scenario tests** (`tests/Majik.Client.UiScenarios`): xUnit tests that drive the client
   like a player through `--scenario-host` (see below).

**Updating goldens.** Look at the diff images in `artifacts/visual-check/golden/diff/` (or the
review pack). If every change is intended, run `tools/visual-check.ps1 -UpdateGolden` and commit
`tests/golden/`. Baselines are PNGs under `tests/golden/<size>/` and `tests/golden/scenarios/`.

**Adding an allowed overlap.** Overlaps the design intends are listed in
`LayoutAuditRules.AllowedOverlaps` (`src/Majik.Client.Ui/Audit/LayoutAuditRules.cs`), each with
its reason: add a rule there (and a test in `AuditTests.cs`), never silence the audit in the
Godot code. Cards that are meant to overlap as a group share `AuditNode.Group`.

**CI notes (not set up).** The capture steps need a real renderer and a window; they are not
headless. On a CI runner without a GPU, Godot's `--rendering-driver opengl3` with a software
OpenGL (Mesa llvmpipe, e.g. `opengl32.dll` from mesa-dist-win beside the exe) is the usual way;
this was not verified here, and software rendering may shift anti-aliasing enough to need its
own baselines.

### Writing a UI scenario test

A scenario test launches the real client (one Godot process per test class, tests in series)
with `--scenario-host`: windowed, fixed size, offline, no motion, cues frozen, listening on
127.0.0.1 at a random port (debug builds only; compiled out of exports). Every action is a real
mouse or key event; reads come from the view model and the screen. No request calls `Intents` or
the session to play.

```csharp
public sealed class MyScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    [UiScenarioFact]
    public void BoltTheBot()
    {
        using var app = Launch(new ScenarioOptions { Deck = "Prowess", BotDeck = "Burn", Seed = 1 });
        app.Mulligan.Keep();
        var bolt = PlayUntilPlayable(app, c => c.Name == "Lightning Bolt");
        app.Hand.Card(bolt.Id).Click();
        app.WaitForPrompt("Targets");
        app.Prompt.Should().BeTargets();
        app.Plate("opponent").Click();
        app.WaitUntilStackEmpty();
        app.State.Opponent.Life.Should().Be(17);          // functional
        app.Log.Should().ContainLine("Lightning Bolt");    // structural
        app.Layout.ShouldBeClean();                        // audit
    }
}
```

- **Launch**: `ScenarioOptions { Deck, BotDeck, Seed }` starts a real seeded game (the bot gets
  a combat-search budget it never exhausts, so a seed replays the same) — use these for flows.
  `ScenarioOptions { Board = Boards.X }` shows a scripted gallery board — deterministic, use
  these for exact assertions and pixel goldens; read what the screen sent with
  `app.State.Commands`. `AutoPayMana = false` for manual payment, `Size = "1280x720"`.
- **Find**: `app.Hand.Card("Mountain", index)`, `app.Board` / `app.OpponentBoard` /
  `app.Stack` / `app.Modal.Card(...)`, `.Card(id)`, `.At(position)`, `app.Modal.Row("mode:1")`
  (a row's answer tag), `app.Button("Keep hand")` (label without the key hint), `app.Primary`,
  `app.Cancel`, `app.Plate("you" | "opponent")`. A selector that matches nothing fails with a
  list of what is on screen.
- **Act**: `.Click()`, `.RightClick()`, `.Hover()`, `.Focus()` (Tab until focused), and
  `app.Keyboard.Tab() / ShiftTab() / Enter() / Space() / Escape()`.
- **Wait**: `WaitForPrompt(kind)`, `WaitForKind(kind)`, `WaitUntilIdle()`,
  `WaitUntilStackEmpty()`, `WaitForScreen("GameOver")`; a timeout fails with a screenshot.
- **Assert**: `app.Prompt.Should().BeTargets().WithHeadline(..).WithPrimary(..)`,
  `element.Should().Glow(Glow.Target)` / `BeDimmed()` / `BeDisabled()` / `HaveFocus()`,
  `app.State...` (life, zones, stack, commands), `app.Log.Should().ContainLine(..)`,
  `app.Screen.ShouldMatchGolden("name")` / `RegionShouldMatchGolden("name", element)` (baselines
  in `tests/golden/scenarios/`), `app.Layout.ShouldBeClean()`. Give each test a functional
  assertion, a structural one, and a golden or `Layout.ShouldBeClean()`.
- On a failure (and after every test) `artifacts/ui-scenarios/<Class.Test>/` gets the
  screenshot, the audit, the prompt, the last log lines, the last UI actions and the client's
  last output.
- Run: `tools/visual-check.ps1 -Tests "FullyQualifiedName~MyScenarios"` (add `-UpdateGolden` to
  write new goldens), or `$env:MAJIK_UI_SCENARIOS=1; dotnet test tests/Majik.Client.UiScenarios`
  after a build.

## Licence

Apache-2.0. See `LICENSE` and `NOTICE`.

Magic: The Gathering is a trademark of Wizards of the Coast. Majik is not affiliated with, endorsed by or sponsored by Wizards of the Coast. Majik is unofficial Fan Content; see `NOTICE`.
