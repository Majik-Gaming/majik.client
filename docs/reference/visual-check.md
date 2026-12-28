# Visual check and click-driven games

How the visual check runs and what its layers guard. The tier table and what each layer catches are in the README "Visual check"; the rules for agents are in [`CLAUDE.md`](../../CLAUDE.md).

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- **Automated runs never show a window or take focus** (the machine may be in use). Every
  rendering run an agent or a tool starts goes through `tools/VisualCheck hidden -- <godot> ...`:
  Godot runs on its own Win32 desktop (`CreateDesktop`), so no window, focus change, taskbar entry
  or mouse/keyboard reaches it, and it dies with the launcher (job object). It renders the same:
  the goldens match the visible-window run within tolerance (pixel-identical in the check,
  1280x720 and 1440x900). `tools/visual-check.ps1` does this by default (`-Visible` shows the
  windows, for debugging the tool) and passes `--audio-driver Dummy`; the scenario host
  (`ClientProcess`) does too (`MAJIK_SCENARIO_VISIBLE=1` shows it). The launcher warns
  `[hidden] WARNING: the foreground window changed...` (naming the program) if the visible
  desktop's foreground changes during a run; visual-check prints those as warnings. Input in
  via-UI and scenario runs is injected into Godot (`UiInput`), never OS-level: nothing calls
  `WarpMouse` or captures the mouse, and the real mouse cannot reach another desktop.
  Headless runs (`--headless`, `dotnet test`) need nothing. `tools/run.ps1` is for a person and
  shows a normal window. Never start a bare Godot window from an automated task.
- `tools/visual-check.ps1` (`-Quick` default: gallery audit + goldens at 1920x1080 and 1280x720, #39;
  `-Full`: the gallery at all four sizes (1280x720, 1440x900, 1920x1080, 2560x1440), plus via-UI play
  by mouse and keyboard and one mouse game at each size, UI scenario tests, review pack; `-DesignReview`:
  online gallery + two via-UI playthroughs at both sizes with sidecars and contact sheets; `-Motion`
  (also in Full): a `--write-movie` .avi, then three via-UI games at `--fixed-fps 60` with
  `--motion=dir` (`debug/MotionRecorder`: a 30-frame burst after each `debug/MotionTrace` mark
  — cast, resolve, stack-leave, tap, attack, damage, death, arrow, modal-open, draw, hover,
  game-over) cut by `VisualCheck strips` into `motion/strips/<kind>.png` + sidecar, with the
  measures and checks of `Ui.Imaging.MotionStrip` (slow, jump, instant, unsettled) in
  `strips/findings.txt`;
  `-Scenes`, `-Tests`, `-UpdateGolden`, `-ChangedOnly`). `tools/VisualCheck fidelity` builds
  mockup / build side-by-sides. Run Quick after a UI change, Full before a milestone. It is
  not in `dotnet test`; of its layers CI runs only the UI scenario tests (below). Output: `artifacts/visual-check/` (gitignored).
- **UI scenario tests run in CI** (`.github/workflows/ui-scenarios.yml`): on every pull request that
  can change the screen, on a push to `main` that can change it and whose tree no pull request run
  tested, and nightly (the client builds against engine `main`). `tools/ci-plan.py` decides and names
  the files that can't change the screen. A red one is a red pull request. They run on `windows-latest`, which draws in software and matches the same
  goldens, in 10 shards dealt by recorded duration (`tools/scenario-shard.ps1`; refresh
  `tools/scenario-durations.tsv` with `-Record` when the shards drift apart).
- **The gallery goldens are not run in CI.** A hosted runner has no graphics card: 27 of 183 pictures
  at 1280x720 differed along edges by 0.11 to 0.48%, and that one size took 14 minutes (#378). A pull
  request that moves a picture updates it at all four sizes (`-Gallery -UpdateGolden`, then look):
  Quick captures only two of them. `-Gallery` compares the four without the rest of `-Full`. A change
  under 0.1% of the pixels passes; renders of one commit on one machine are identical, so compare
  with `VisualCheck golden --threshold 0` against a render of `main` to see it.
- **Preview sweep** (`PreviewSweepScenarios`): pool cards through the floating preview (table and
  dialogs), the zone fan's and the deck builder's, and as hand, small permanent, stack, fan and choice
  cards, at four window sizes. It fails on a preview that changes its frame more than 20 times for
  one card (named, with the size), or on no reply within 120 s (the client's last `[sweep]` line
  names the card). A pull request shows the cards chosen by shape (`Ui/Board/PreviewSweepSet.cs`,
  chosen from the pool each run, and fails if there are under 400, or under 30,000 for the whole pool); `.github/workflows/preview-sweep.yml` shows the whole pool nightly
  (locally: `MAJIK_PREVIEW_SWEEP=all`). Names and rules text not drawn whole are printed and do not
  fail it. It paints no textures (`Paints.Unpainted`): no layout depends on their pixels. Not in it:
  the deck select commander picker's card and pile tops, which show no enlarged preview.
- A scenario's goldens and clicks must not depend on which scenario ran before it: the client process
  is shared by a class, and a shard runs a different set.
- A scenario deletes its temp folders only with `DeleteFolders` (`ScenarioTest`), which ends the
  client first: it outlives `ClientApp` and may still be saving there. Guard: `ScenarioFolderGuardTests`.
- Quick captures every gallery scene at both its sizes, in under 3 minutes without the build (#250).
  The gallery runs with `--fixed-fps 60 --disable-vsync`, two sizes at once, each with its own
  `user://` (`APPDATA` points into the output folder): a scene's waits are
  game time and pass much faster than wall time, so a scene that needs work off the main thread must
  wait for that work to finish (as the deck-select scenes do), never for a number of seconds.
- Layers: `debug/LayoutAudit.cs` + `Ui.Audit.LayoutAuditRules` (allowed overlaps are listed
  there with reasons: add one there, with a test, never suppress in Godot code). Rules from real
  games: no arrow crosses the previewed card, no battlefield card under the hidden hand, no cut
  hand tab, no defect text, stack and log columns apart, no two texts intersecting (`text-apart`);
  a literal "…" elsewhere (outside the log
  and `EllipsisCopy`) is a warning. Gallery scenes 50b and 54 reproduce the real-game cases;
  `debug/UiDriver.cs` (via-UI); `--gallery --golden` + `tools/VisualCheck` (baselines in
  `tests/golden/<size>/`, rewritten only by `-UpdateGolden`; look at the diffs first);
  review pack + `rubric.md`; `debug/ScenarioHost.cs` + `tests/Majik.Client.UiScenarios`.
- `debug/UiInput` sends real input events; the via-UI driver and the scenario host must never
  call `Intents` or the session to play (setting up a game or a scripted board is allowed).
- Golden / scenario mode: `SessionHost.Steady` (text-only cards, no motion, cues frozen, fixed
  size; golden also ignores the real mouse) and `SessionHost.Now` (a fixed clock in golden mode;
  use it for anything drawn on screen that shows a time).

## Click-driven games

- Click-driven games (#94): before a build is offered for hand testing, `tools/click-games.ps1` passes
  for the decks under test (default Yawg vs Burn, both seats, seeds 1-5, `--policy=thorough`; `-Decks`,
  `-Seeds`). Each game is `--autoplay --clicks` on a hidden desktop: the scripted player picks its
  answer, and only the on-screen control performs it (board card, the zone fan (lit pile first when it is put away),
  prompt-panel button, pass / done / cancel; `UiDriver.Strict`); a prompt or choice no control does,
  or a candidate `PickHomes` homes on the board with no `BoardView` node (#102), is exit 2 naming the
  prompt and the choice. The handoff to the owner states what was and wasn't driven through the UI:
  the decks, seats and seeds played, the prompt kinds the script prints as driven, what the client
  answered by itself (auto-pass), and anything not played this way (other decks, cards the games
  never drew, online play).

- `PromptDriverScenarios` answers a reachable fixture for each prompt model, surface and choice
  shape in the scripted boards. Its coverage check reads the prompt model types, surfaces and
  engine choice kinds. A placed Ponder game also reverses three Islands through the order
  window by mouse and by keyboard. Trigger and card order rows both carry the item ID.

`-Saved <name> -DecksDir <folder>` plays your seat with a saved deck of that folder, and
`-BotDecks 'a;b;c'` names each bot seat's deck (a saved name works).

`-Seats 4` (Commander) puts three bots at the table with a mix of decks; `--spread-attacks` divides
the scripted player's attackers among them and `--table-log` prints each turn's time, memory, life
and commander tax, and who is attacked.
- A scenario's goldens and clicks must not depend on which scenario ran before it: the client process
  is shared by a class, and a shard runs a different set.
- Quick captures every gallery scene at both its sizes, in under 3 minutes without the build (#250).
  The gallery runs with `--fixed-fps 60 --disable-vsync`, two sizes at once, each with its own
  `user://` (`APPDATA` points into the output folder): a scene's waits are
  game time and pass much faster than wall time, so a scene that needs work off the main thread must
  wait for that work to finish (as the deck-select scenes do), never for a number of seconds.
- Layers: `debug/LayoutAudit.cs` + `Ui.Audit.LayoutAuditRules` (allowed overlaps are listed
  there with reasons: add one there, with a test, never suppress in Godot code). Rules from real
  games: no arrow crosses the previewed card, no battlefield card under the hidden hand, no cut
  hand tab, no defect text, stack and log columns apart, no two texts intersecting (`text-apart`);
  a literal "…" elsewhere (outside the log
  and `EllipsisCopy`) is a warning. Gallery scenes 50b and 54 reproduce the real-game cases;
  `debug/UiDriver.cs` (via-UI); `--gallery --golden` + `tools/VisualCheck` (baselines in
  `tests/golden/<size>/`, rewritten only by `-UpdateGolden`; look at the diffs first);
  review pack + `rubric.md`; `debug/ScenarioHost.cs` + `tests/Majik.Client.UiScenarios`.
- `debug/UiInput` sends real input events; the via-UI driver and the scenario host must never
  call `Intents` or the session to play (setting up a game or a scripted board is allowed).
- Golden / scenario mode: `SessionHost.Steady` (text-only cards, no motion, cues frozen, fixed
  size; golden also ignores the real mouse) and `SessionHost.Now` (a fixed clock in golden mode;
  use it for anything drawn on screen that shows a time).

## Click-driven games

- Click-driven games (#94): before a build is offered for hand testing, `tools/click-games.ps1` passes
  for the decks under test (default Yawg vs Burn, both seats, seeds 1-5, `--policy=thorough`; `-Decks`,
  `-Seeds`). Each game is `--autoplay --clicks` on a hidden desktop: the scripted player picks its
  answer, and only the on-screen control performs it (board card, the zone fan (lit pile first when it is put away),
  prompt-panel button, pass / done / cancel; `UiDriver.Strict`); a prompt or choice no control does,
  or a candidate `PickHomes` homes on the board with no `BoardView` node (#102), is exit 2 naming the
  prompt and the choice. The handoff to the owner states what was and wasn't driven through the UI:
  the decks, seats and seeds played, the prompt kinds the script prints as driven, what the client
  answered by itself (auto-pass), and anything not played this way (other decks, cards the games
  never drew, online play).

`-Saved <name> -DecksDir <folder>` plays your seat with a saved deck of that folder, and
`-BotDecks 'a;b;c'` names each bot seat's deck (a saved name works).

`-Seats 4` (Commander) puts three bots at the table with a mix of decks; `--spread-attacks` divides
the scripted player's attackers among them and `--table-log` prints each turn's time, memory, life
and commander tax, and who is attacked.
