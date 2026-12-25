# Table layout: the arena, the ranks, the hand and the hover preview

How the match screen lays out the table (`Ui.Layout`, `match/BoardView`) and what draws where.

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- While a creature of yours shows a tag, your half row steps down `Tokens.CompactTagClear` and land piles
  get `PileTagClear` more room, so the tag never covers a tile's name or a pile count (#41, gallery 55h).
- The opponent's hand is a row of card backs over the top edge (`HiddenHandLayout`, at most
  seven; land-card size, 58 px showing, the count beside them), drawn under the board. A card the
  engine sends in full in that hand (`Presentation.Match.HandReveal`, `CardView.IsRevealed`, CR
  701.20) is revealed: a face-up board node (`BoardZone.ShownHand`) in its own position, named on a
  bottom tab, hoverable and in the Tab ring, for exactly as long as the state sends it (never
  remembered from events; every revealed card is drawn, backs fill the rest up to seven). Your own
  card the opponent can see now gets a "Revealed" tag (`CardSnapshotDto.IsRevealed`, engine #3660). A
  reveal event the viewer may not see (`hidden: true`, empty card id) is logged as "reveals a card",
  never named. Gallery 36b-36d.
- Battlefield ranks (#34, `Presentation.Match.BattlefieldRank`, current types only): creatures
  in the front rank (`PlayerView.Creatures`), lands that are not creatures in the back rank,
  planeswalkers and battles (they can be attacked) full-size in their own spot at the front rank's
  left end by the life plates (`PlayerView.Attackables`, `Tokens.AttackableGap`; loyalty on the
  plaque from the state's "Loyalty" counter, `CardFace.CurrentLoyalty`, drawn as a shield,
  `V.LoyaltyPanel`; a creature planeswalker, engine #3645, sits in the creature rank while its types
  include Creature with its P/T plaque and the loyalty shield just left of it, `CardFace.LoyaltyBesidePlaque`,
  #35, gallery 55e/55f; loyalty is never a generic counter badge), and everything else
  (artifacts, enchantments, Clue and other noncreature tokens) in a half row of compact tiles between them (`PlayerView.Others`; `CardNode.CompactTile`: name bar
  and art window, `Tokens.CompactFrameHeight`; an image shows its top, `Tokens.CompactImageCrop`).
  A token is labelled "Token" unless its name already ends so (`CardFace.HasTokenLabel`, gallery 55i): the engine names
  one whose maker states no name "Treasure Token" (CR 111.4), which takes two lines on a small tile.
  The half row takes height only while it has tiles. `Ui.Layout.BoardRows.Split` divides the battlefield
  height: every row first gets its minimum (`Tokens.FrontRowMin`, `CompactRowMin`, `LandRowMin`, or
  `LandRowMinShared` beside a half row), then the spare goes to the creature rows up to `FrontRowMax`,
  then the half rows up to `CompactRowMax`, then the lands (the shorter side catching up first, so the
  combat line stays centred). Identical permanents pile with a count (`LandGroups`): the key is
  everything that tells two apart (name, highlight, tapped, a creature's summoning sickness, P/T,
  keywords, abilities, owner and chosen words, and the stack objects targeting it), and one with
  counters or attachments never piles.
- Picking from a pile (#354192704): what the active prompt has picked (`IBoardOverlay.Picked`, which
  every `PromptController` must state) leaves the pile for a pile of its own, right of the rest,
  drawn chosen with "3 of 7". So a click or Enter on the rest takes the next member (keyboard focus
  stays on the rest), and one on the picked pile gives one back. A pile draws its top card and the
  sliver behind it; the others are identical and come up as these leave. The hover preview of a split
  pile stands beside both halves and clear of your plate. While the prompt asks, a pile it picks from
  holds both places (`LandGroups.Places`; `Picked` is false, not null, for a member it offers), the
  empty one blank, so a pick or its undo slides nothing under a pointer that stays put; a payment the
  client sends itself offers nothing. There is no way to open a pile: members
  that differ are never in one. Guards: `PromptReach` (under a pile), `PileScenarios`. A crowded opponent land row may tighten
  the hidden hand (`HiddenHandLayout` `tight`, `TightStep`) when that shows more of each land. Quiet
  markers show where the planeswalker spot (dashed outline) and the half row (a faint rail) are
  (`BoardView.Markers`, `Tokens.SpotMarker`, `Rail*`). Audit rule `badge-apart` (hard, #38): a board
  card's badge never covers another card's badge or upright name bar (same card or pile allowed). A tapped tile stays upright, slightly dimmed (`CardLook.Slight`), with the tap
  mark (`match/TapMark`: a disc with the tap arrow, `Tokens.TapMarkSize` screen px, bottom-right of the art window, the pile count bottom-left;
  owner decision on #34), which is what tells it from a tile a prompt does not offer (full dim, no mark). Gallery 55-55d. The log
  panel is oldest-first and follows new lines unless scrolled up ("New entries" jumps back).
  A tapped painted frame draws its name upright on a pill. With no image a card is the
  painted frame of `Board/FrameTint` (colours from the engine's printed Colors / ColorIdentity). The right side follows board E: the action cluster's width
  (`Tokens.RightColumn`, 416) split into the stack column and a narrow log column
  (`Tokens.LogCompact`, 122; its header button widens it to `Tokens.LogWide`, 252). L hides or
  shows the log. `HandFanLayout.MinRestVisible`: every hand card
  at rest keeps its top 62% above the window edge. Mana costs are pips from `Tokens.Mana*`
  (`theme/ManaPips`; round pips in the log via `PipTextures`, `Tokens.LogPip` = cap height plus a
  little, inline, so a line never breaks around a pip). A card's name bar never shows "…": one
  line shrinking a little, else two lines shrinking until they hold it (`TextFit.FitLines`; the
  tapped card's upright name too); the audit's `no-cut-card-name` rule is hard. The log type stays at the
  13 px floor (`FontBodyMin`); smaller breaks the legibility audit at 1280x720. A covered hand card with an image never gets a name tab
  (its strip shows the printed name, or only the cost chip); a painted frame gets one only when
  the whole name fits, never a cut name (`Ui.Board.HandTab`, `TextFit`).
- The hand never moves under the pointer or keys (#354452091, #354566261), at every size and in
  every prompt. A raised card covered its neighbours' strips, so a click could take another card
  than the one pointed at (even with 7 cards). The card under the pointer, or focused, is only
  ringed (the keyboard focus ring, `CardNode.SetHovered`); the floating preview shows it in full,
  above the whole fan unless that would take it below `Tokens.PreviewDocked` wide (a long text-only
  card in a small window), when it stands beside the card. It never takes the mouse. A hand that moves under a resting pointer (a draw, a play, a resize) is
  hit-tested again, and a pointer moved onto a card takes the keys' focus, so there is one ring. While a prompt picks a card in the hand (`PickHomes.PicksInHand`: a
  discard, a choice, a target) a picked card rises straight up, and only picked cards are raised
  (`HandFanLayout.ArrangePicking`). Guard: `HandPointerScenarios` (7 to 20 cards, three window
  sizes).
- Hover preview (#77, owner decision 2026-12-03): `PreviewPanel` (`match/LogPanel.cs`) floats beside the hovered
  card, over the board and arrows and under modals, about `Tokens.PreviewFloatScale` (1.7) times
  the old docked preview (`Tokens.PreviewDocked`, 200), shrinking only to fit, and hides when the
  hover ends. `Ui.Layout.PreviewPlacement` (pure, tested) puts it right of the card when there is
  room, else left, centred on it vertically, inside the window, never over the hovered card, the
  action cluster, the log column or the stack's words; the note (face-down, on the stack, what
  changed) goes under it. The left column keeps the hint "Hover any card to enlarge it". Audit rule
  `preview-clear` (hard); arrows and board text under the floating preview are not findings.
  Card-picking modals (#149: scry, surveil, reveal, split into piles, the hand and card choices)
  show the same panel: every `ModalShell` owns a `PreviewPanel` (`ModalShell.Preview`,
  over its panel, `KeepClear` = every visible button of the modal), and a `CardTile` shows the preview of its card
  on hover or keyboard focus (`CardNode.Hovered` fires on both) and hides it when either ends. A rebuild of the
  modal's body (a click toggling a pick) shows it again for the tile with the same key when the pointer is still on
  it. Audit: the modal's preview stays on the window and clear of its card and the modal's buttons (`preview-clear`,
  `ModalPreviewOverlayArea`). Gallery 30b, 31b, 36e, 38b.
- `Majik.Client.Ui.Layout`: `StackLayout` (anchored) centres the top object on the combat line
  at the right of the stack column, older objects fanning upward, all inside the column; the
  "On the stack" caption sits over the highest entry and the info line under the top card, or
  under the caption when it would run into the action cluster (it never pushes the card off
  the line). Stack-to-target arrows (#148, `Ui.Layout.ArrowRoute`, drawn by `match/ArrowLayer` from `Arrow.Between(fromRect, toRect)`)
  start on the edge of their stack entry facing the target and end inside the target's rect (a card, a stack entry, the pile
  holding a card in a graveyard or exile; a player: the top of the life sphere), the whole arrow with its head kept `ArrowRoute.Margin`
  inside the window (a curve that would leave bows the other way, then less; a target at the window's edge is aimed at its visible
  part; an entry hidden under its source is aimed at the part showing). Audit rules `arrow-on-target` and `arrow-clipped` (hard);
  gallery 45c-45j show each target kind.
  Hand cards are `Tokens.CardHand` (156x218, also the canonical card size). A hand card shows a cost
  chip only when its own cost corner is under the next card (`HandTab.CostCovered`). Button
  labels are the action; the key is a keycap at the LEFT edge, vertically centred on the face, full-strength ink on a visible fill and border (#147, `Ui.Interaction.KeycapStyle`; `Tokens.FontKeycap` 16, small 14; `Ui.Interaction.KeyHint`
  splits "Pass  ·  Space"); the label never runs into it (#23, `KeycapFit`: centred on the button when it clears the keycap, else centred in the space right of it, else shrunk to
  `Tokens.FontPrimaryMin`, else the keycap is not drawn; audit rule `keycap-clear`). Combat draws no line across the board in either direction: an
  ember marker at the defending plate and "Taking (up to) N" on it; with nothing able to block,
  the hint says what happens ("Goblin Guide deals 2 to you"). Land rows take the spare height
  (lands up to creature size, centred, `Tokens.LandRowGap` clear of the creature rows' tags);
  with no creatures a land row also takes the empty creature row; the opponent's land row stops
  before their hidden hand or runs below it, whichever shows more of each card (`BoardView.ShownLandsLimit`). A preview
  of a real image shows the image alone (no P/T plaque; "Now 3/2 (printed 2/2)" under it when
  they differ). A painted modal tile or preview puts P/T at the end of its type line; a modal
  tile with a real image has the plaque inside its corner over the printed box (#26; audit rule
  `badge-clear`: never over its rules text, never under another modal card), and a type line shrinks to fit (`Tokens.TypeShrinkFloor`), never cut. The opening hand is a full sheet
  (`ModalShell.Sheet`, `Tokens.CardMulligan`). The preview's painted frame grows downward
  (`CardNode.FrameHeight`) to show the whole rules text before its type shrinks; never cut. Its
  fonts, unlike a table card's, never grow as the preview is drawn smaller: the frame's height
  follows them and the drawn scale follows the height, so the fit would not settle
  (`FanPreviewScenarios`). `HandFanLayout.MinVisibleStrip` keeps each covered hand card's left edge
  in view (up to 10 cards), where `CardNode.SetStrip` shows a cost-then-name tab.
- Table (#27; the owner picked b2, 2026-11-29): the match screen's whole background is the arena
  (`match/ArenaSurface`, look `Tokens.Arena`); there is no other table and no `--table` switch.
  Each half is lit in its deck's colours (`Ui.Board.DeckIdentity` from the deck list's colour
  identity, lands left out, a colour counts at 15% of coloured spells; a scripted board uses the
  plate's deck name, else the visible cards; mono / pair gradient / gold / steel) edge to edge,
  pooling toward each plate and your hand; a front line blending both runs the full width, with
  back rank (lands) and front rank (creatures) bands and dashed ghost slots while a rank is empty;
  the active half a little brighter, the line flaring while attackers are declared and the
  defending half's window edges flashing on combat damage to a player. Reduce motion freezes the
  energy and drops the flash. Soft glass sits behind each text block only (plates, preview hint,
  stack text, log, action cluster: `Match.GlassBlocks`, at most `ArenaSurface.GlassMax`),
  fading out over `Tokens.ArenaScrimEdge` (colour `ArenaScrim`, strength the look's `Scrim`). The
  layout audit reads contrast over the arena from the rendered frame (the median of a ring just
  outside each text rect) instead of a table gradient; other screens keep `TableBackground`.

## Station cards (CR 702.184, 721)

- A station permanent has a levels badge inside its lower left ("✓2+ · 12+", a tick on each number
  its charge counters have reached), above the P/T plaque once it is a creature
  and above a commander's crown or a token's label (on a compact tile, beside the crown and the pile count). The charge count is
  the ordinary counter badge. The enlarged card drops the levels badge and says the same in words.
- The numbers come from the printed "N+ |" lines (`Ui/Board/StationCard.cs`). What the permanent
  has and is comes from the engine, never from the count.
- Off the battlefield there is no power or toughness (CR 721.2c), so no plaque; a text frame writes
  the printed box on its symbol's line ("12+ | 3/5 · Flying, lifelink").
- Ability menu: "Tap another creature" / "Station: put charge counters equal to its power". A
  Spacecraft whose only ability is station opens the menu too, as its cost taps another creature
  (`reference/prompts.md`); the creature pick has Cancel. An ability under a symbol reads with the engine's own words.
- `StationPosition` (`station`, `station-table`) is the scripted start; `StationScenarios` plays it.
