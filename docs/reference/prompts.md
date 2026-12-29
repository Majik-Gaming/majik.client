# Prompts: classifying, showing and answering them

One section per kind of prompt. The classifier and the answer builders are in `Presentation` and `Ui.Interaction`; the Godot controllers only turn clicks into `Intents` calls.

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

## Classification

- `Prompts/PromptClassifier.Classify(PromptDto)` → one `PromptModel` record per prompt kind;
  a prompt it cannot read (or a required view missing) becomes `UnknownPrompt`.
- Several modes (CR 700.2) arrive as a `ChoicePrompt` with `Modes` (`IsModes`); its text is
  the printed pick words (`ChoicePrompt.ModeWords`: "Choose two", "Choose one or both").
  A mode with `IsChoosable` false is shown disabled with its `UnavailableReason`
  (`ChoicePrompt.Unavailable`); `SimplePromptAnswerer` never picks one.

## Priority and passing

- Priority words (`Ui.Interaction.PriorityCopy`) are literal: "Bot's X will resolve if you
  pass" with "Pass"; "Resolve" only when the top object is yours; "Pass" on an empty stack
  (the prompt does not say what passing leads to). A modal prompt leaves the status area at
  "Answer the question"; the question is only in the modal.
- Client pass preference: `AutoPass` passes a priority window whose only actions are mana
  abilities unless Full control or a phase stop (bot's turn) says otherwise. It decides no
  legality. Priority comes back to the caster after a cast (CR 117.3c, engine 66cabd6f): the
  same rule applies, so with nothing else to cast or activate the client passes for you (a cast
  never needs a second click); with something castable it stops on "Resolve"; Full control
  always stops.
  F6 yield (#150, `Ui.Interaction.TurnYield`, `Match.Yield` / `ToggleYield`, per match, never saved): F6 or the "Yield · F6"
  button next to Full control (it reads "Yielding" while on) passes every plain priority window until the first priority of
  your next turn, even with something to cast, Full control or a phase stop (`PriorityController.YieldNow`). Any prompt that is
  not a priority pass (blockers, targets, choices) is shown and leaves the yield on; the next turn's first priority turns it
  off and is shown. F6 or a click turns it off. Scripted: `--autoplay --clicks --yield` presses F6 once per game from turn 2
  through `UiInput` (`Yield(F6)` in the exercised list); guard `TurnYieldInAGameTests`. Gallery 45k.

## Casting

- Casting prompts (CR 601.2): when the engine lists `CancelCastCommand` (`PromptModel.CanCancelCast`:
  targets, modes, X, a cost choice, payment) the board shows "Cancel" in the cluster and a
  modal adds a "Cancel cast" button; Esc cancels (at targets Esc first clears a pick). A cast the
  engine reverses comes back as the same priority prompt with `PromptDto.Notice` (CR 734.1),
  shown once where a refusal shows ("Taken back: ...", `RejectionText.Notice`).
- Cast options (CR 601.2b, `LegalActionsDto.CastOptions`, `PriorityPrompt.OptionsFor` /
  `CastableFrom`): `Ui.Interaction.CastChoice` reads them. One way casts at once with its id
  (`Intents.Cast(id, optionId)`) unless `CastOptionDto.SpendsOtherPermanents` is true. Then the
  sheet asks "Pay this cost?" even with automatic mana payment on. Its row shows the engine's
  cost and a lone visible sacrifice. Only choosing the row starts casting. The sheet stays clear
  of the opening click, even on a raised graveyard card. A second click there, Cancel, Escape or
  a click outside closes the sheet. Several ways open a "How do you cast it?" sheet with the
  engine's labels in its order (`CastChoice.RowText` adds the cost when the label has none, and the
  true total, engine #3833, beside a label naming a different printed cost: "... {R}  (total {1}{R})";
  rows tagged `cast:<option id>`; Cancel / Esc closes it). Cards castable from your graveyard or
  exile light that pile (`V.ZoneLit`, gold, with a count disc) and the hint line names it; the pile joins
  the Tab ring and, opened in the zone fan, lights those cards gold and casts on click / Enter. A two-faced card's
  back face is one more option (kind `BackFace`, id `back-face`, "Play Soporific Springs (land)",
  engine #3643; gallery 42i). A spell cast
  from a pile starts its stack node at the pile (`BoardView`, from the last laid-out view); a
  cancelled one flies back there and a flashback spell leaving the stack flies to exile, both by
  `Destination`. Gallery 42e-42h.
- Card actions (engine #3716, `Ui.Interaction.CardActions`): clicking a card in your hand or a pile lists
  what the priority prompt offers for it, in this order: play it as a land (`land`), each cast option
  (`cast:<id>`), each listed non-mana ability (`ability:<id>|`; cycling, channel, graveyard abilities). One
  row acts at once unless its spell or ability can spend a permanent. Several open the sheet ("How do you cast it?" when every row is a cast, else "What do
  you do with it?"). Only listed abilities count (engine #3740: `ExpectedKinds` may name
  `ActivateAbilityCommand` with nothing listed). A browsed pile's hint says "use" instead of "cast" when its
  cards have abilities. Ability rows are labelled by `AbilityText` from the printed text for the card's
  zone (the snapshot names activated abilities by type, Majik-Gaming/majik#3764); a readable description wins.
  Unknown cast option kinds (split halves, fuse, adventure, engine #3732) show the engine's label.
  Gallery 58, 58b, 42j.
- Ability menu (#114, owner decision 2026-12-04; `Ui.Interaction.AbilityMenu`, `Ui.Layout.MenuPlacement`,
  `match/AbilityMenuPanel`, `theme/AbilityRowButton`): clicking one of your permanents at priority lists one
  row per action: the mana colours offered (as before), then every activated and loyalty ability in printed
  order, then the abilities lent by other cards (Agatha's Soul Cauldron, engine #4350) with "from <card>".
  Each row has its cost in a fixed column (pips, a loyalty shield, short words: "Remove a +1/+1 counter"),
  the ability's whole text, and its number key. Abilities the engine does not offer are greyed and can't be
  picked, with the engine's reason (`PriorityPrompt.Unavailable`, engine `LegalActionsDto.UnavailableAbilities`,
  Majik-Gaming/majik#4362; "Can't activate now" when it gives none; an older engine with no list shows only
  offered rows). Identical rows get "(copy N)". One offered row and nothing greyed, or a single mana row,
  acts on the click (`AbilityMenu.ActsAtOnce`); greyed rows alone still open the menu.
  One click never spends another permanent: a row whose ability's cost can take one
  (`AbilityDto.SpendsOtherPermanents`: station, crew, saddle, "Sacrifice a creature: Add ...") opens the
  menu even when it is the only row. A mana row names no ability, so any such mana ability of the permanent
  counts; an offered ability the snapshot does not name counts too. The client never reads cost text to
  decide this. Such a mana row shows its cost ("Sacrifice a Goblin") from the printed "cost: Add" line, when
  there is exactly one and no effect added a mana ability; else "Uses another permanent". A hand or pile card's lone ability that does the same (ninjutsu, CR 702.49a) opens the sheet
  instead (`CardActions.ActsAtOnce`). Choosing payment sources needs no rule: a click only chooses them,
  and the payment button spends.
  A permanent offered a mana ability with no produced colour (a set that is empty now, CR 106.5) has
  the row "Tap for no mana" and never acts on the click (#344). A lone mana row of a permanent with
  several mana abilities names its ability in the command (the colour, or "0" for none), else sends "".
  There is no "Tap for no mana" row beside other mana colours: the snapshot does not say when that
  ability is usable. The menu sits on the
  modal layer beside the card as drawn (right side first, else left, moved up and clamped on screen),
  never at the mouse; number keys 1-9, Enter / Space, a click; Esc or a click outside closes it. Tab goes
  round the enabled rows. Rows keep the tags `ability:<id>|<colour>` (greyed: `ability-off:<id>`). Gallery
  58c (lent), 58d (Grist, −5 greyed), 58e (near the edge). Guard: `AbilityMenuInAGameTests`.

## Paying mana and X

- `PayManaPrompt` reads `PromptDto.ManaPayment` when present: `Heading` ("Pay {1}{R} for
  Lightning Bolt"), `Remaining` (only as the engine reports it; the client never subtracts),
  `CanAutoPay` and `PaysFor` (stack entry, else source card, to light). Null → the old wording.
  Every mana prompt lights your untapped permanents with a mana ability (`ProducedManaColors`;
  the prompt lists no sources) as Selectable, so they are clickable and in the Tab ring. With
  `CanAutoPay` false (a Treasure-only cost, an attack tax, escalate) there is never a one-click
  or automatic pay, even with the AutoPayMana setting. The hint says why in the engine's terms only
  (`ManaPick.NoAutoPayHint`; the prompt carries no reason, so "Paying this needs a source you would
  lose or restricted mana: choose the sources", naming no source): pick sources, then "Pay with N chosen",
  or Cancel / Esc (gallery 43d). While picking, Enter or Space on a focused lit source picks it
  (Space elsewhere pays), and the info line lists what each chosen source can make against the
  engine's cost (`Ui.Interaction.ManaPick`: "Chosen 2: Forest {G}, Treasure {W}/{U}/{B}/{R}/{G} ·
  cost {1}{G}"; no client judgement of what pays; gallery 43e). Identical picks are counted
  ("5× Treasure {W}/{U}/{B}/{R}/{G}"). Picking several identical permanents: see the pile rules in
  [table-layout](table-layout.md).
- When a payment has an automatic proposal and `ManaPayment.Preference` (CR 601.2h), the payment
  panel names what the spell counts and shows what "Pay automatically" (Space) gives. With the
  setting on, the client still asks unless the proposal meets a printed minimum or maximum,
  or the engine's best count shows it is unreachable. A missing best count leaves the choice to the player. Ordinary
  spells continue to pay immediately. The chosen-source line lists the available mana from each
  source. The engine supplies a count for its proposal and determines the actual payment on submit.
  When the floating mana covers the whole cost the engine names no source
  (`PayManaPrompt.FloatingPaysAll`, CR 601.2g): the hint says the floating mana pays, no permanent
  is lit or can be picked, and there is no "Pay with N chosen".
  Gallery 43i. Real-game UI scenarios: `PaymentCountsScenarios`.
- Which floating mana pays (CR 601.2h, engine #6868): a prompt with `ManaPayment.FloatingChoice`
  always stops, also with "Pay mana automatically" on, and is answered in its own window
  (`Ui.Interaction.FloatingManaPick`, surface `ManaUnits`): "Which mana do you spend?", the cost,
  one stepper for each kind of floating mana that can pay (kinds are equal in type, Treasure, snow,
  restriction, rider and how long they last; words say which, not colour alone), what is left in the
  pool, "Pay" (Space) and "Cancel cast" (Esc). For a spell that counts its payment, the proposal's
  count is shown above the rows. The engine's proposal is filled in, so Pay without a
  change sends the empty command; a change sends `Intents.PayFloating`, the units matched to the
  symbols of one entry of `FloatingChoice.Costs`. Plus spends one more of a kind in place of
  another; minus does the reverse; a button that can change nothing is disabled. No permanent is lit
  and `ManaController` is never made for this prompt. The client matches units to the listed
  symbols and judges nothing else. Position: `Session.Scripting.FloatingManaPosition`; gallery 43g,
  43h.
- Phyrexian mana (CR 107.4f, engine #4042): auto-pay never spends life. A mana prompt with
  `ManaPayment.PhyrexianPips` always stops (even with AutoPayMana) and shows one toggle per pip
  (`Ui.Interaction.PhyrexianChoice`: "Black: 2 life" / "Black: mana", starting on life when the
  engine says it cannot pay automatically) and "Paying 4 life (you have 17)"; Pay sends the life
  pips by index with auto-pay (or the chosen sources) for the rest (`Intents.AutoPayMana(lifePips)`),
  disabled when the life total is short (CR 119.4). The scripted player pays a cost of Phyrexian
  pips only with life while that leaves life to spare, else takes the cast back. Gallery 43f.
- The X chooser's words come from the spell being cast (`Ui.Interaction.XCopy`): a "pay X life"
  spell (Toxic Deluge, CR 119.4) reads "X is the life you pay for Toxic Deluge" and "You have N
  life."; otherwise the engine's mana bound (gallery 39b).

## Combat, targets and card picks

- Damage division uses the engine's suggested amounts and each recipient's minimum. Type amounts
  or use the step buttons. The modal shows how much damage to add or remove and enables confirmation
  when the full total is assigned. The engine judges whether the division is legal. A refusal
  shows its reason and keeps the edits. A reopened prompt shows the engine's label or notice and
  starts from its new suggestions. The prompt's player chooses, even for another seat's source.

- Combat options (engine #3702, `Session.Prompts.CombatChecks`, `Ui.Interaction.AttackPlan` /
  `BlockPlan`, words in `CombatCopy`): attacks and blocks come only from `AttackOptions` / `BlockOptions`.
  With more than one legal defender (players, planeswalkers, battles; CR 508.1b) the cluster shows a button
  for each (`Ui.Interaction.AttackDefenders`), keys 1-9; a life total or planeswalker click does the same.
  A creature clicked attacks the chosen one at once (the first in turn order to begin with, never the
  board shown); an attacker clicked again is armed and the next pick moves it alone. "Attack <name> with
  all" sends every eligible creature there. Attackers are tagged "→ name", also at a table where only one
  defender is legal (one defender in a two-player game: "Attacking", as
  before). Must-attack creatures are tagged "Must attack". Attackers show their offered block rule, such as "2+ blockers" or "1 blocker max".
  When an attacker's `MaxBlockers` is reached, it stops glowing as a target for an additional blocker.
  Players can still remove an existing pair. A restored proposal above the cap shows the reason and
  disables confirmation until corrected (CR 509.1b). The primary stays
  disabled, with the reason first in the info lines, until the declaration obeys every restriction and
  `RequirementsToObey` (CR 508.1d, 509.1c). An attacker can obey several requirements, and how many
  depends on what it attacks (`RequirementsByDefender`, goad CR 701.15b): the count is summed, and an
  attacker goes by default at a defender where it obeys the most. The scripted player uses `CombatChecks.LegalAttack` for
  attacks and the engine's proposed or default declaration for blocks. An older engine without the fields checks nothing.
  Gallery 56, 56b, 57, 57b.
- Target counts (#116, engine #4356 `PromptDto.TargetsView`): `TargetsPrompt.MinTargets` / `MaxTargets` /
  `Step`; `TargetPick` confirms at any count from the minimum to the maximum (capped at the candidates
  offered; 1..any without a view), and a pick beyond the maximum drops the oldest (one target: a new
  pick replaces it). With nothing chosen and a minimum of 0 the primary reads "No target" (one "up to
  one" target) or "Choose none" (CR 115.1b; #115's wording, never Cancel). The heading states the
  requirement from the label ("Choose up to one target creature"; a label naming its source keeps it
  first: "Yawgmoth, Thran Physician: choose up to one target creature"), else the view's count words, and
  "Target 1 of 2 · " with several requirements. `PromptReach` counts "No target" as an action. The
  scripted player answers every other "up to" prompt with no target (the first when the seed is even;
  `SimplePromptAnswerer(seed:)`, autoplay passes `--seed`), else the minimum (at least one); the
  via-UI driver counts it as `Targets(no target)` and prints `[via-ui] no target: ...`. Guard:
  `UpToTargetTests` (real engine, placed position: Yawgmoth's ability with no target draws). Gallery 42n, 42o.
- Picking cards in your own hand (`HandPickController`, `HandPick.Applies`: a PickN/PickOne choice whose
  options are all cards in your hand, e.g. the cleanup discard, CR 514.1, engine #3714) happens on the
  board, not in a modal: picked cards glow brighter and rise, the primary reads "Discard N". Gallery 59.

## Optional choices

- Optional choices (#115, `Ui.Interaction.OptionalChoice`): a declining answer is never Cancel. A yes / no
  answers in the question's own words ("Sacrifice a creature" / "Don't sacrifice"; the engine's labels win;
  a question that is not an action keeps Yes / No); an "up to" choice confirms "Choose none" / "Discard
  none"; searches and reveals decline with "Find nothing" / "Take nothing". While a spell or ability
  resolves (`MatchViewModel.Resolving`, `Match/Resolution`: followed through `StackObjectAddedEvent` and
  `AllPlayersPassedEvent`, because the engine takes the object off the stack before it resolves and may
  auto-pass for you; re-read from the snapshot only at a prompt) a modal says so: "Resolving · Grist, the
  Hunger Tide" and "Your Grist, the Hunger Tide ability is resolving. It can't be taken back now." Cancel /
  Esc only with `CancelCastCommand` (`OptionalChoice.CancelLabel`). Gallery 41c.
- "Always choose this" (`Ui.Interaction.AlwaysChoose`, `QuestionController`, `ui/RememberedAnswersModal`): a
  yes / no question whose `YesNoViewDto.AbilityKey` is set (engine: a triggered "you may" that needs nothing
  more and means the same each time) has a checkbox (key A). Pressing an answer with it ticked keeps that answer
  for this ability for this match, never saved. Later prompts with the key get the same command through the
  normal submit, only while that prompt is still current, without a window, and the log says so. An online game can ask the
  next question before the last answer is confirmed; the answer then waits and is sent at the next change. "Auto N" in the
  log header (key R) lists the answers in force and switches them off. The client judges nothing: it compares
  keys, never card names or question text. A reflexive "you may" (`ChoiceCommand`) and questions asked inside an
  ability's effect carry no key. Guards: `AlwaysChooseTests`, `AlwaysChooseInAGameTests`, the
  `always-choose` position in `AlwaysChooseScenarios`.

## Choose a card name

A card-name prompt (CR 201.3) opens a window with the engine's suggestions and a search box.
Type a name to search the catalog, use the arrows or Page Up and Page Down to highlight a result,
and press Enter or click Choose. Clicking a row highlights it, and double-clicking chooses it.
Typing on the result list goes back to the search box ("+" and "-" too: they are letters of a name
here, not the deck builder's add and remove). Escape clears the search. Show table collapses the
window while the choice stays pending; the table under it can be hovered and its piles opened.

The window starts building the engine's name index as it opens. The catalog search and the
highlighted card's preview data load off the Godot thread. The
engine supplies the nonland constraint and validates the submitted name. In an online game the
other seats see who is choosing. Once a permanent has a chosen name, its battlefield tile,
preview and log show the name from the public state. The line on the tile is cut to the card's
width (inside the tile for a compact one); the preview and the log have the whole name.

To drive a real name prompt from the Eldrazi Tron sideboard, use the hidden click driver with
`--autoplay --clicks=mouse --card-name-position --policy=thorough --seed=1`. This plays a
built-in deck mirror from a placed position with Pithing Needle in hand.
