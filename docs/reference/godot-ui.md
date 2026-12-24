# Godot project: scenes, theme, buttons, scale, motion, debug

The Godot side (`game/`): holds no game logic. Switches are in the README "Run the game".

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- `autoload/SessionHost` owns the session and the `MatchViewModel` (created on the main
  thread) and calls `Pump()` every frame. Starting a game prefetches every deck's images
  (online only); Loading shows "Fetching card images: n of N" and the match starts when they
  are in or after `SessionHost.ImageWait` (12 s), late images popping in. Screens: `scenes/` MainMenu, DeckSelect, Loading,
  Match, GameOver.
- Theme: every colour and size is in `theme/Tokens.cs`; `theme/NightglassTheme.cs` builds the
  one `Theme` (type variations in `NightglassTheme.V`). No per-node colour overrides outside
  the card scene, plates and arrows. Fonts (Inter, Marcellus, Marcellus SC; OFL 1.1) are bundled in `game/assets/fonts/`.
  Numerals that stand alone (life totals, P/T plaques and counts, damage numbers, game-over
  counts, the number picker) are Inter SemiBold lining tabular figures (`V.Numeral`,
  `V.NumeralBig`, #31): Marcellus's zero reads as a capital O.
  Painted surfaces (card frames, art windows, card backs, glows) come from `theme/Paints.cs`,
  rasterised by `Ui/Paint/Painter` (`src/Majik.Client.Ui/Paint/Painter.cs`) (CSS-style gradients, inset rings, Gaussian shadows) and
  cached; 9-slice textures are painted at 1x.
- Window size and scale (#39, owner-approved rule; `Ui.Layout.UiScale`, `BoardSizes`,
  `WindowPlacement`, applied by `SessionHost.ApplyScale`): the design size is 1920x1080 logical.
  - **Factor.** `min(w/1920, h/1080)`, snapped down to 1, 4/3, 3/2 or 2 at or above the design size, so
    2560x1440 is 1920x1080 at exactly 4/3. Below the design size the factor is 1, except under 800 px
    tall, where it is h/800 and never below `Tokens.MinUiScale` 0.9.
  - **How it is applied.** The base size is the window (`ContentScaleSize`), so the stretch is 1 and
    `ContentScaleFactor` is the factor.
  - **Play area.** At most 16:9, centred (`Match.CentrePlayArea`); on an ultrawide the table runs on to
    the edges.
  - **Sizes.** Card and column sizes (`Tokens.CardBattlefield`, `FrontRowMax`, `CardHand`, `HandRoom`,
    `CardPreview`, `CardModal*`, `CardMulligan`, `RightColumn`, `LogWideByDefault`) are properties set
    from `BoardSizes.For(logical canvas)`. They are designed at 1920x1080 and never below today's
    values (`BoardSizes.Minimum`, what 1440x900 and 1280x720 get), growing smoothly in between. The
    log starts wide from a 1800 px play width.
  - **What stays absolute.** Type sizes, hit areas and paddings.
  - **Faces.** `CardNode.Canonical` (the size faces are built at) stays 156x218. `CardNode.BakeScale` is
    `UiScale.BakeScale(factor)` (2, 3 at 4/3 and 3/2, 4 at 2), and every face re-bakes when it changes.
  - **Person's run.** It opens at the remembered size and mode (`ClientSettings.WindowMode` /
    `WindowSize`), else 1920x1080 when the display's usable area fits it, else the largest supported
    size that fits. F11 and Alt+Enter toggle full screen. Debug runs (gallery, autoplay, scenario,
    `--resolution`) never touch the saved window.
- Buttons (#28): one component, `theme/ButtonBox` (a StyleBox), for every button variant
  (primary gold / combat ember / block green, secondary glass, destructive, off, phase stop and
  the current stop, chip, small chip, icon, zone, row, tile, the life sphere). Each variant is a
  `Ui.Paint.ButtonLook` in `Tokens.Buttons`; `Ui.Paint.ButtonSkin` paints it per state (rest,
  hover, pressed, disabled, on) at the button's exact device size (never 9-slice: a slice painted
  at one height squashed the pill's ends at another). Fill, lip and ring come from one outline
  (rect + radius, pill = half the height, the same for every layer); the ring is inset, so its
  outer edge is the button's edge; the lip is a band inside the outline (never a shadow below
  it); the glow is never offset; ring widths are whole device pixels. Pressed: the lip collapses
  to 1 px and the face drops 1 px. Disabled: flat, hatched, paler ring, no lip or glow. Focus: a
  ring of the same shape, 2 px outside. Godot's "pressed" box is On for toggles (stops, chips,
  tiles) and Pressed otherwise. `NightglassTheme.Skin` sets content margins so the hit area is at
  least 44 px and the label's caps sit on the face's centre (`LabelMargins`, cap heights in
  Tokens). Audit rules (pure, tested): `outline-flush` (`Ui.Paint.OutlineCheck`: body and ring
  masks' outer boundaries within 0.5 device px on every side and corner, at the button's real
  size, scale and sub-pixel position), `button-text-clear`, `label-centred`, `button-hit`. Gallery
  85-buttons / 85b-buttons-small show every variant in every state; `--button-sheets=dir` writes
  400% crops of each variant's ends.
- Colour meaning is fixed: gold = playable (including a creature that can attack or block),
  cyan = selectable / target, ember = declared attacker or on the stack, green = assigned
  blocker, dimmed = not actionable (`Ui.Board.CombatGlow` pins the combat cases). A tapped
  permanent is rotated and only slightly dimmed (`CardLook.Slight`, `Tokens.TappedBrightness`);
  the full dim is for cards a prompt does not offer. A declared attacker steps
  `Tokens.AttackStep` toward the combat line (`Ui.Layout.AttackStep`).
- `theme/RichRow`: a focusable Button row whose text holds mana pips, with an optional reason
  line; used by mode, choice and cast-sheet lists (Enter / Space and disabled behave like any
  Button).
- `match/BoardView` keeps one `CardNode` per instance id; positions come from region
  controls plus `Majik.Client.Ui.Layout`. `match/prompts/` has one controller per prompt
  family (`PromptController.For`), each turning clicks into an `Intents` call.
- A button sized by its content takes its keycap width from `Keycap.CentredWidth` (a shifted label widens a
  content margin, which would grow the button and fit it again).
- Card faces are baked (#24): a Control drawn under a rotation rasterises its text and 1 px lines
  at an angle (glyphs snap and wobble, hairlines stair-step; MSAA does not help, and has no effect
  under Compatibility anyway). So `CardNode` renders its face (image or painted frame with its
  text, the hairline, the hand tab, an ability's panel) upright into a per-card `SubViewport` at
  `CardNode.BakeScale` (2x) with a transparent margin, copies it to an `ImageTexture` with
  mipmaps, and shows that one quad; the card's rotation and scale only turn the quad. A draw,
  visibility or rect change inside the face re-bakes next frame; dim and casting tint are on the
  quad (no re-bake). Live overlays stay nodes and stay upright or axis-aligned (glow, rings,
  shadow, counter-rotated badges and upright name). The preview draws live (upright, growing
  frame) in MSDF copies of the theme fonts (`NightglassTheme.PreviewTheme`, `PreviewPipFont`, #77),
  so its text is sharp at any scale; board cards keep the mipmapped fonts. Never resize a face's viewport to free its memory (it redraws and re-bakes every frame). A viewport does not pass its window's theme on: the face sets
  `Theme` itself. Shaders on canvas items read `COLOR` (already texture x modulate), never
  `texture(TEXTURE, UV)` times `COLOR` (that squares the image). Layout audit rule
  `no-rotated-text` (hard): no live text or 1 px bordered panel under a transform that is not a
  multiple of 90 degrees (a card mid-move is exempt). Polygons (`DrawColoredPolygon`) get a soft
  1 px antialiased outline. Snap defaults kept (`gui/common/snap_controls_to_pixels` true for
  upright UI text; `rendering/2d/snap/*` false). Debug: `--no-bake` draws faces live (the before
  picture), `--msaa=0|2|4|8`, `--gallery --frame-time=S` prints frame time and bake stats per scene,
  and a game prints `[faces]` stats on exit. Screenshots read the viewport texture, the same image
  the window shows. `tools/visual-check.ps1` clears only what its tier writes (crops in
  `artifacts/visual-check/aa/` and other folders stay).
- Motion: tweens are 150-250 ms and never block input; Settings > Reduce motion
  (`Settings.ReduceMotion`) makes every move, pulse, flash and fade instant. Event cues
  (`Match.Cue`): a countered spell flashes and fades; a trigger's source pulses once.
  Transitions (#22, `ui/Motion` (`game/ui/Motion.cs`), tokens in the Transitions section): modals scale-and-fade in and
  `ModalShell.Close()` fades them out (always close a modal with `Close()`, never `QueueFree`: it
  re-parents the modal to the window root with `ClosingMeta`, so lookups, focus, input and
  automation skip it at once); damage flashes the hit card or life sphere and floats the amount
  up (`Presentation.Match.DamageCues`, simultaneous hits summed). Motion kinds for the strips:
  damage, modal-open, modal-close, turn, attention, game-over. Each declared attacker also sends an
  ember afterimage toward the combat line. A battlefield-to-graveyard afterimage sinks and
  contracts, and a move into exile folds to a violet line. Cards in one event batch animate
  together for 240 ms. An unseen source pulses its destination pile or compact player plate.
  These input-transparent cues share the damage layer and the attack, death and exile strip marks.
- Three local cues (#291), each one ring or dim and one sound on the UI bus: **my turn** (every
  `TurnStartedEvent` of the viewer, extra turns too) rings the turn line on your plate; **a prompt
  that needs me** rings the modal, else the action cluster; the **match result** dims the board.
  A prompt counts once per interaction: it must offer something besides passing, and rearms when
  you pass or priority goes elsewhere. Redraws, follow-on choices, refused answers and prompts the
  client answers itself (auto-pass, F6, automatic payment) are silent. The result (`GameOver`, a panel over the final board) works from
  its first frame, with the final blow in it; it takes the whole sound of its update. Reduce Motion
  drops the rings and the dim's fade and keeps the sounds.
- The match takes each group from `CardMotionCues` once. A batch of public shuffles separates the
  deck edges of the affected seats and plays one riffle at the first separation. Reduce Motion
  keeps the sound on the board update. Mute all sound in Settings silences the Master bus and is
  saved on close. A resumed guest restores missed events to its log and presents only live cues.
- Keyboard: Space = primary action, Esc = cancel / close, L = hide / show the log; Tab or an arrow with nothing focused
  focuses the first actionable card, then Tab / Shift+Tab / arrows move focus (pale ring, the
  preview shows the card) and Enter acts on the focused card. Focusable: hand cards, glowing cards,
  clickable modal tiles.
  At a table of more than two, P pins the shown board; while declaring attacks 1-9 choose the defender.
- Keyboard: `Match.LinkTabRing` links one explicit Tab ring (cards in layout order, a selectable
  plate, a lit pile of either player, the plates' "Show board" buttons, the pin button under the log, the defender buttons,
  the big button, secondary buttons, phase stops); an open `ModalShell`
  keeps focus (`KeepFocusInModal`). Do not rely on tree order for Tab: the board reorders
  children by z. Focus resting outside the ring (a button disabled under it, #29) is linked into
  the ring every frame, a control leaving the ring loses its links, and `ActionCluster.SetSecondary`
  reuses its buttons (relinking at once when the set changes), so no link names a freed node.
- Debug: `--autoplay` (smoke) and `--gallery` (scripted boards, `debug/Gallery.cs`) are
  offline unless `--online`. The gallery starts a fresh match per scene (nothing leaks from the
  scene before; a scene's log is only its `DemoBoards.Logs` events) and, online, fetches every
  scene's images before the first shot. Scenes 90-94 are the Nightglass mockup moments.
  `--await-images` makes the loading screen wait for every image (design review). `--autoplay --live --turns=N` renders a scripted game and saves the
  first screen of each prompt kind into `docs/screenshots/live/`; `--freeze-cues` holds every
  event cue at its peak for screenshots. See README for switches.
- Quit is `SessionHost.Quit` only (#200): it frees every node and runs every pending finalizer
  while the engine is up (`autoload/EngineShutdown`), because a Godot resource wrapper that is
  garbage at engine shutdown crashes in its finalizer. A node disposes the resources it alone owns
  (`CardNode.DropBaked`); static caches need nothing (Godot disposes what is still reachable).
  Scripted runs hold the finalizer thread at quit so a leftover is always reported as
  `Leaked unsafe reference`; `tools/visual-check.ps1` (exit 97) and `ShutdownScenarios` fail on it.
- Never open the editor GUI. An export runs Godot in editor mode, which writes `*.cs.uid`
  (ignored) and would upgrade the csproj if it lacked an explicit `TargetFramework`.

## Godot commands

```powershell
$g = "tools/godot/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe"
dotnet build Majik.Client.sln
& $g --headless --path game -- --autoplay --seed=1     # smoke; exit 0 = pass
& $g --path game -- --gallery --shots=docs/screenshots # every modal + stress board
tools/export-windows.ps1                               # fetches the pinned export templates if missing
```
