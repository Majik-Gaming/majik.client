# Match view, game log and game over

What `Presentation.Match` builds from the engine's state and events, and how the match screen reads it.

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- `Match/MatchViewBuilder.Build(state, viewerId, prompt)` → immutable `MatchView` (stack top
  first; highlights only from ids the viewer's prompt carries).
- A match is a list of players (#190; Commander design, section 4.1). `MatchView.Players` is every
  seat in the engine's seat order with the viewer among them: `You` (the viewer's seat), `Others`
  (everyone else in turn order from the viewer's seat), `Player(id)`, `OtherName(id)`,
  `HolderOf(card)`, `WithPlayer`. There is no `Opponent` and no per-"other player" field anywhere:
  read a player by id. Two seats are a list of two, never a branch. Which other player's
  battlefield and hand are drawn across from yours is decided in one place, `Ui.Board.BoardFocus`
  (table layout design, "Which board is shown"): your block prompt, then your pin, then whoever is
  attacking you (from `AttackersDeclaredEvent`), then the
  controller of the top stack object when you are asked to act, then the active player, then the board
  already shown. It does not move while a choice of yours is half made (a spell of yours still being cast counts) or the pointer is over the shown
  board. "Show board" looks at a board until those rules give another answer; a pin (P, or the shown
  button under the log) stays until unpinned or the player leaves (CR 800.4a). With two or more opponents the
  active player's plate has a "TURN" tag and a brass bar. `TableFocus.Shown(view, id)` draws it: `BoardRows.Split(height,
  shown, you)`, `BoardView.Render(view, shown, ...)`, the arena and the hidden hand take it. On the
  match screen (`Match.Shown`, `ShowPlayer`, `Seats`, `PlateOf`, `OtherPlates`) every other player has
  a `PlayerPlate` in the left column in turn order; the ones not shown are short (`Compact`: life
  ring, name, status, "Show board", and the piles only while one is lit), so every player can be
  targeted from their plate. A plate's wrapped status line starts at the width the plate gives it
  (`PlayerPlate`): at width 0 it reports one word a line, and a column sorted with that height keeps
  it. The glass, the stack labels, the arena and the shown hand are placed from the settled layout:
  `Match.SettleInlay`, once a frame after the containers have sorted, and only when a redraw or a
  rectangle they are placed from changed, so placing them must never change one. The arena lights a
  half as active only for the viewer or the shown player. Gallery 96-98 (three and four seats), 99
  (five seats, every life ring a target), 99b (five seats after "Show board"). Guards:
  `SingleOpponentGuardTests` (Session tests: no production name for one opponent and no "first other
  player" outside its listed files, each with a reason and an exact count) and `TableGameTests`
  (real three- and four-seat games on the facade) and `TableSeatTests` (2 to 5 seat
  Commander games through the session layer).
  Not built yet: the opponent strip (#191), play at a table (#192).
- CR 702.26: each player’s snapshot supplies the count and identities for the phased-out chip.
  Its browse fan shows one run for each return line, each host followed by its attachments
  (found by root across seats). It pages more than three runs and can be reviewed from the result screen.
  A chip is one more row on its plate: where the left column has no room for it (five seats), the
  count hangs on the life sphere as "2 out" instead, with the same tooltip and click. The dedicated
  events fade visible cards in place and produce one log line per group. When an untap both
  phases cards out and in, the log uses both snapshots to name the groups. The live battlefield
  and its action surfaces exclude the phased-out projection. The gallery’s `--only=phased-out`
  filter opens the phased-out scenes.
- `Match/MatchViewModel` is owned by the thread that constructs it. Call `Pump()` every frame;
  it drains the session, re-snapshots once and raises `Changed` once. `Submit` never throws:
  a refusal sets `LastRejection` and keeps `CurrentPrompt`.
- `MatchView.PriorityPlayerId` means exactly "the engine is waiting for this player's
  priority decision now": the viewer while a priority prompt is pending for them, else
  `GameStateDto.PriorityPlayerId` (null during state-based actions, triggers going on the
  stack, resolution, or any non-priority prompt). A prompt for the viewer is authoritative:
  never hide or disable it because of this field, and never infer the holder from the turn.
- `Match/EngineActivity`: the waiting line ("Bot is deciding...", "Bot is casting X",
  "Resolving X", else "Working...") from the holder, the stack and the latest events
  (`MatchViewModel.Activity`).
- `StackItemView.IsBeingCast`: a spell still being cast (CR 601.2a) is the top stack entry from
  the moment it leaves the hand, with the id it keeps once cast and its targets filling in; it
  disappears if the cast is cancelled. Abilities being activated are not shown.
- `Match/GameLogExport` writes the outcome and the seat's log for an online game. Only local
  games include replay options, fault text and safety net details in the saved file.
- `Match/GameLog` formats every log line from event payloads (one per view model, tested in
  `GameLogTests`): "You" with second-person verbs, the opponent by short name ("Bot", from
  `PlayerView.ShortName`; the full "Bot — Burn" only on the plate); a tap folded into its
  mana ability / attack / activation and targets folded into the cast line become minor;
  consecutive mana abilities of one payment are one line ("You tap Steam Vents and Mountain
  for {U}{R}"); the payment right before a cast goes on the cast line ("Bot casts Goblin Guide
  for {R}"); a tap that adds no mana (CR 106.5) reads "… for no mana" on its own line and joins
  neither; a permanent spell's resolve and enter are one line; a counter names its source or
  says the targets are gone; masked or unknown names read "a card" / "a permanent", never an
  id. "Enters the battlefield tapped" comes from `CardMoved.tapped`; damage names its source
  (`sourceName`); a creature going battlefield → graveyard "dies"; a cancelled cast (hand →
  stack → hand with no `SpellCast`) prints nothing (its lines go minor). An ability's "resolves"
  line goes minor when its effect lines (since the last `AllPlayersPassed`) show; a sacrifice and
  its battlefield → graveyard move are one line; a fetch land's activation, life payment and
  sacrifice are "Bot cracks Arid Mesa for Steam Vents (pays 1 life)" (the found land only when
  its search shows it, never past an intervening line). A trigger line's
  `LogEntry.Link` is its ability id, so the log can point at the stack entry. `Match/LogSections` gives the reader's log: chronological, minor lines out, each turn's
  header ("Turn 3 · Your turn") above its lines.
- Added text (#267, engine #5351): the engine says what is native to a card (printed or copied) and what an
  effect added (`CardSnapshotDto.KeywordDetails`, `AbilityDto.Added` / `AddedByCardName`; the source is null when
  hidden from the viewer). `Ui.Board.AddedText.For(CardView)` is the one place that turns it into lines
  (`AddedLine`: "+ Haste — from Swiftfoot Boots"; the plus is the cue that does not rely on colour); the client
  guesses nothing from printed text (an older engine without the fields shows nothing added). Every surface
  draws them in `Tokens.Added` (theme variations `V.Added`, `V.AddedRich`; `AddedText.InkRgb`, contrast-tested on
  every dark surface it sits on): the hover preview's note under the card (`PreviewPanel`, after the printed
  text), the ability menu's rows (blue text, "+ from <card>"), and a blue plus mark above a board card's top-left
  corner (`match/AddedMark`). Only battlefield permanents have added text (the engine reports a card in any
  other zone as native), so hands, piles, the fan and the log (which prints no keyword or ability text) have
  nothing to draw. The engine does not yet report abilities or keywords an effect removed, nor rules text for an
  added triggered or static ability (it says "Triggered ability"). The preview's note is `CardFace.StateNote`:
  the current P/T when an effect changed it, refusals and legality. Gallery 58c, 58f.
- Face-down permanents (CR 708): `CardView.IsFaceDown`, and `FaceDownCard` for the controller
  only; never show a name the DTO does not give.
  Turning one face up is a special action (CR 116.2b, no stack): `LegalActionsDto.TurnFaceUpOptions` becomes
  `PriorityPrompt.TurnUpOptions` and a `turnup:<id>` row in the permanent's `AbilityMenu` (never acts at once, it
  shows the price), answered with `Intents.TurnFaceUp` (`TurnFaceUpCommand`) using the offered id only. A turn-up
  counts as an action, so `AutoPass` never passes a window whose only action is one. The `PermanentTurnedFaceUp`
  event (`faceDownId`, `cardId`, both public) fills `MatchView.TurnedUp`; `BoardView` re-keys the node from the
  alias to the revealed id when the battlefield snapshot catches up. The controller may already have known
  the card under `cardId` while it was face down (one object, CR 708.8), so the log takes the name from the
  face-up snapshot, never the one remembered for that id; if the event arrives first, it fills the name in on
  the original line. The strict UI driver clicks the permanent and the exact offered menu row.
  An opponent's cancelled hidden cast arrives with no `cardId` and is folded by owner.
  The `GameEnd` reveals are no notice: `RevealNotices.EndReveals` feeds one line on the game-over screen.
- A look (`CardRevealedEvent` with `viewerIds`) is not a reveal (CR 701.20, 701.25a): the log says "You look at X"
  / "Bot looks at a card". `RevealNotices` holds its notice until the viewer's next prompt decides it: a prompt
  showing every card id (scry, surveil, revealed, library pick, card options) replaces the notice
  (`MatchViewModel.FoldedLook` heads that question as a look); otherwise the notice shows. With no prompt it shows
  after `RevealNotices.QuestionGrace` (injected `TimeProvider`). A public reveal is never held or dropped.
  A library pick without `SearchedLibraryOf` is a look (`LibraryPickPrompt.IsSearch`), never worded as a search.
- Tokens (#324, engine #5700): the battlefield marks the viewer's `CardSnapshotDto.IsToken`,
  and face-up tokens carry the label in the hover preview. Same-name tokens and cards use
  separate piles. A visible token's
  `CardMovedPayload.IsToken` explains its destination and disappearance in the log (CR 111.7,
  111.8, 704.5d). The board retires the token without a card flight. Zone contents and counts
  still come from snapshots.
- `MatchViewModel.SafetyNetMessage`: the engine's loop safety net ended the game (a draw,
  reported as an engine fault on GameOver).
- `Match/Intents` builds every `GameCommand`; Godot scripts never construct commands.
- Stack nodes are keyed by stack id (each trigger firing has its own). A spell being cast is
  one continuous node: `BoardView.Continue` re-keys the hand card's node to the new stack entry
  (and back on a cancelled cast), paired by `StackObjectDto.SourceCardId` (`Ui.Board.CastContinuity`),
  never by name. Hovering an ability on the stack rings its source permanent. An ability is
  drawn over its source card, dimmed (`CardFace.Source`), with its description as the title and
  `RulesText` under it; the preview shows the ability's full text. A trigger's log line and
  its trigger pulse reach the stack entry by `AbilityId`. A spell countered because its targets
  are gone shows "Fizzled" over the stack column. A card leaving the stack flies to the zone its
  `CardMoved` names (exile for flashback).
- Game over (#20, `scenes/GameOver`): the result word (warm / cool blue / grey, a soft halo
  behind it), the final blow (the source card of the last damage event to the loser, ringed in the
  result's colour, "Monastery Swiftspear attacked for 4." / "Lightning Bolt dealt 3 damage."),
  six counts (turns, damage to the bot, damage to you, spells you cast, cards you drew after the
  opening hand, biggest hit), Play again (same decks) / Change decks / Review the game log / Main
  menu (Save the log only for a fault or the safety net). Everything comes from
  `Presentation.Match.GameRecap` (`MatchViewModel.Recap`, fed every event; `MatchResult.Recap`): a
  card only from a damage payload's `sourceName`; life loss after the last damage, poison (ten
  counters from `CounterAddedEvent`), an empty library, a concession (`MatchViewModel.YouConceded`)
  or an unexplained loss say so in the line under the word, never a guessed card. Gallery 70-73
  (`DemoGames` event streams).
  A life loss counts as damage while damage to that player has not yet taken its life: the recorder
  adds up each player's damage and takes their losses off it, because the engine may announce the
  damage to everyone before any life change, with one change for each hit or one for several. A life
  gain changes nothing; a life payment, or the next priority, step or turn, ends the wait (damage that
  took no life, such as infect).
