# Deck select, deck import, formats and Commander

The deck-select screen, imported decks, formats and legality, and the Commander parts of the match screen.

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- Deck select (#19, `scenes/DeckSelect`): `DeckTile`s (three key cards fanned, as images when
  cached / online and painted frames otherwise, never bundled art; colour pips; archetype; a line
  on how it plays; card count; `CurveStrip`), search plus chips All / Aggro / Midrange / Control /
  Combo (`Ui.Decks.DeckFilter`: chip and search combine; search also matches the description and
  key cards). Counts, pips and curve come from the deck list (`Ui.Decks.DeckSummary`: pips are the
  plain coloured symbols of the spells' costs, a hybrid or Phyrexian symbol only when nothing
  else names a colour; curve buckets 0-5 and 6+). Archetype, description and key cards are the
  hand-written table `Presentation.Decks.DeckProfiles` (one per built-in deck, every key card in
  its list: `DeckProfilesTests`). The bot's deck: the same tiles in a modal, plus "Random opponent"
  (picked from the seed at Start). Who goes first: Coin flip / Me / Bot (at a table Random / Me /
  Bot 1...) → `LocalGameOptions.FirstSeat` (`GameHost.StartingSlot`; null = the seed's draw, CR 103.1).
  Commander (#188): the lists are the engine's `BotCommanderDeckCatalog` (`BuiltInDecks.CommanderNames`
  / `AllCommanderNames`, for you and the bots, beside your saved decks), and the panel's title row
  chooses 2 to 5 players (`MatchFormat.SeatCounts`; other formats offer two). At a table one deck is
  every bot's, or each bot has its own, or "A mix of decks" (`DeckOffer.BotDecks`, per seat: a mix
  seat takes the available decks in turn, from one the seed picks, preferring decks no seat chose).
  Choices are kept per kind of list (`SessionHost.ChosenDeck`, `SessionHost.BotSeats`). Gallery 89o-89s. Tab ring: search, chips, visible
  tiles, panel buttons, Start; Space starts (not while typing), Esc closes a modal or goes back.
  Gallery 81-84; any `ModalShell` counts as a modal for the layout audit.
  Decks that are not available (#205, engine #4886: a card is refused until every printed line is
  proved in a real game): the screen lists every built-in deck with what the engine says is left of
  it (`BuiltInDecks.Availabilities` over `AllNames`, the engine's `AllArchetypes` and `BotDeckAvailability`;
  `BuiltInDecks.Names`, the engine's `Archetypes`, is only the decks a game is dealt, and the online host
  refuses any other; the client counts nothing
  and hides no deck by name). `Ui.Decks.DeckOffer` is the one place that says what is offered: a deck
  the engine marks not available is a disabled tile after the available ones (key cards dimmed, "Not
  available yet: 25 of 60 cards are playable", the cards it waits on in the tooltip, no Tab stop) in
  both pickers; a remembered choice that is not available falls back (`DeckOffer.Choice`); the random
  bot deck is one of the available ones; `DeckOffer.Start` deals only available decks. With one deck
  available both seats play it and the line above Start says so; with none Start is off and the line
  says why. `--autoplay --deck=X` / `--bot=X` naming a deck that is not available is exit 8 (no quiet
  swap); with neither, the screen's own choice plays. The gallery scripts availability per scene
  (`DeckSelect.ScriptedAvailability`: 81-84 every deck, 87 one holding refused cards, 88-88e some, one and none; the refused cards of #52 are scripted with it), so its pictures
  do not change as cards are proved. The client never sets `GameOptions.UnprovedCardsArePlayable`
  (`DeckAvailabilityTests`).
- Commander on the match screen (#187; `Ui.Board.CommanderReadout`, `match/CommandSlot`, `match/CommanderMark`):
  all of it is drawn per player from `PlayerView.Command` / `Commanders` / `CommanderDamage`, and every number
  and cost is the engine's (the client adds no tax and knows no 21: `MatchView.LethalCommanderDamage`).
  - **Command zone.** In a Commander game the plate's piles are command, grave, exile; the library count is a
    line beside the life ring. The commander is a `BoardView` node (`BoardZone.Command`) on the slot, so it is
    hovered, focused, clicked and animated like a hand card; the preview clears the whole left column. Under it
    "Tax N" ("Tax 2 / 0" for a pair) and, while the prompt offers the cast (`CastOption.Zone` "Command"), the
    option's total cost as pips.
  - **Mark.** `CardSnapshotDto.IsCommander`: a crown on the card in a hand, on the battlefield, the stack, a
    pile and the fan; the preview note says "Commander".
  - **Damage** (CR 903.10a). Under the plate's piles, per commander, the most first (two, then "N more"); a short
    plate shows only the highest. The log's loss line and the game-over screen (`EndingKind.CommanderDamage`,
    `CommanderLoss`) name the commander.
  - **The CR 903.9 question** is a yes / no; `OptionalChoice` answers it "To the command zone" or where the card
    goes instead (the engine's own labels win).
  - **Short plates** (#190) have no piles: the tax sits beside the hand count. With three or more other players
    the hover hint is dropped and the column's gaps close. The table layout is #191.
  - Gallery 74, 100-104. UI scenarios `CommanderScenarios`: a real game from `Session.Scripting.CommanderPosition`
    (cast, die, return, cast with the tax, win on 21) played by clicks; guard `CommanderGameTests`.
- Deck import (#185; `Session/Import`, `Ui.Decks.ImportReport`, `ui/ImportDeckModal`): `DeckListParser`
  reads the text (MTGO, Moxfield, Archidekt, Arena layouts; a blank line is the sideboard only in an
  unmarked list of two blocks), `CardNames` finds the pool's name (either face, `A/B`, accents), and
  `DeckImport.Check` asks the engine: `DeckCheck.Problems` (in the chosen format, #183) and
  `DeckSupport.Unsupported` for the plain words. Only a list nothing refuses, sideboard included,
  becomes a `PlayableDeck` (internal constructor): that type is the only way an imported list reaches
  `GameHost`, because a refused card put onto the battlefield by an effect is not checked again. Never
  add another way to build one, and judge no card in the client. Refused cards with the same reason are
  one group with a count. Against bots only; what the check keeps is saved (below). Gallery 89-89c.
  - "Open in the deck builder" is on for any checked list with a card read (`CanOpen`): refused,
    unknown and illegal cards included, saved as a new Commander deck (`ToSavedDeck`,
    `DeckLibrary.Save`; the builder makes no other kind). Lines that were not read and maybeboard or
    token cards do not go in: each is named first (`Ui.Decks.NotTaken`, `ui/NotTakenModal`).
    A list checked in another format says on the report that it opens as a Commander deck.
- Saved decks, "My decks" (`Session/Decks/DeckLibrary`, `SavedDeckChecks`, `Ui.Decks.SavedDeckOffer`):
  one JSON file per deck in `user://decks` (`<id>.json`), `version` 1: `name`, `format`,
  `commanders`, `main`, `sideboard` (`{count, name}`). The later deck builder edits these same files;
  nothing in them says a list was imported. **Version 1 is closed:** a new field raises `Version`
  (a version 1 reader ignores unknown fields and its next write drops them).
  - A file is written whole (temporary file of its own name, flush, rename) or not at all, and never
    one the next start would not read (256 KB). A file that cannot be read, or has a newer version, is
    named on the screen and never written over or removed. Two running clients may share the folder:
    rename and delete read the file again first, and commanders marked on cards another client has
    changed are refused (`DeckLibrary.Update`). A deck added by the other client shows after a restart.
  - A name goes through `DeckName.Clean`, from a list, a file or the rename box: one line, no control
    or text direction characters, at most 40, never cut inside a character. A name the client makes
    or shortens (a commander's, a pasted list's, "<name> copy", a numbered one) is cut at a word
    with an ellipsis (`DeckName.Shorten`); a deck made for a commander takes its front face's name.
  - A saved deck need not be playable or even have cards: an empty or unfinished one loads and is
    listed. Cards the engine refuses or no longer knows are kept.
  - A list reaches a game only as a `PlayableDeck` from `DeckImport.Check(SavedDeck, format, seats)`,
    the same check as a pasted list, run off the main thread, one after another, and memoised per deck,
    format and seat count (`SavedDeckChecks`; a check that fails is said on the tile and asked again
    the next time). An answer changes only its own tile, in an open bots' picker too. The number of players is the table's (cards may be unproved at three or more seats), and
    `GameHost.Start` refuses a list checked for fewer seats than the table has. A refused deck is a
    greyed tile with the engine's reason; it can be chosen for yourself to read why, not for a bot.
  - Deck select lists saved decks first, in both pickers; "View deck list" offers Rename, Delete,
    Duplicate and "Copy as text"; on a built-in Commander deck, "Change a copy" (the builder makes
    Commander decks only).
    Importing the same cards, format and commanders again is the same deck; a taken name is numbered.
  - A bot playing a saved deck is named after it and plays it with the default weights.
  - Not offered online. Automated runs (`--autoplay`, `--gallery`, `--scenario-host`,
    `--cue-benchmark`) keep decks in memory unless `--decks-dir=` names a folder, so they never
    touch the player's own. `--autoplay --import=a;b` imports each list, `--import-only` then exits.
  - Gallery 89t-89v; UI scenarios `MyDeckScenarios`; `DeckLibraryTests`, `OwnDeckBotTests`.
- Deck builder screen (`scenes/DeckBuilder`, `ui/builder/`, `Ui.Decks.DeckBuilderModel`,
  `BuilderCopy`). "New deck" on deck select ("New Commander deck" while another format is chosen;
  not online) and "Edit deck" on a saved Commander deck open it; "Done" and "‹ Decks" come back with
  that deck and its format chosen, or as it was when nothing was built.
  - Three columns: the cards (search box, one list), the deck by kind with the commander first, the
    card rested on over the verdict. A new deck asks for its commander first and is named after it;
    nothing is written before a commander is chosen. Clicking the commander changes it.
  - `DeckBuilderModel` (Godot-free, ticked each frame) holds no rule: search runs off the main thread
    and an older one is cancelled, a save waits 1 s after the last edit, the card under the pointer
    or highlight is shown after 200 ms (the only time a picture is asked for), the verdict is
    `DeckVerdict`'s with the engine's words.
  - The card list owns only the rows that fit (`CardResults`), so thousands of results are a
    handful of nodes.
  - A failed write is said under the header, with "Try again" in it; leaving or closing the window
    then asks first. Leaving, quitting and closing flush a waiting save.
  - Filters (`FilterBar`, `Ui.Decks.BuilderFilters`, `CardFilter`): card types of every face,
    colour identity within the colours chosen ("Colorless" alone: colourless only), mana value 0 to
    7+ (a land is 0, CR 202.3a) and legendary. Several of one kind mean any of them; kinds combine.
    "Clear filters" shows while one is on. Two switches, on by default: "Works in the game" and
    "Allowed in this deck"; off, the other cards are listed, grey, with the engine's reason in place
    of the type line.
  - A card that does not work is never added (nor made commander, nor counted up): the screen says
    why. A saved deck that already holds one keeps it, marked, until the player takes it out. A card
    the check has not reached waits for the engine's answer. Reasons are asked only for the rows in
    view and the deck's cards (`CardReasons`).
  - Under the preview: the curve of the nonland cards (0 to 7+, as the filter has them; deck select stops at 6+), lands,
    creatures and others, and the nonland cards of each colour. Deck select and the builder both take
    mana value from the card data (`CardInfo.ManaValue`), and count a card by its front face.
  - Keyboard: Tab goes back, chooser, search, the three filter groups (left and right move within
    one, Enter or Space turns it), cards, deck, reasons, Done. Down or Enter from the
    search enters the cards; Enter or "+" adds, "-" or Delete removes, arrows move, typing returns
    to the search. In the deck "+", "-" and Delete act on the highlighted row. Ctrl+F is the search.
    Escape gives up a count half typed, then clears the search, then leaves. A count typed and not
    entered is taken when the screen is left or the window closes.
  - Cards to fix (`Ui.Decks.DeckFixes`): those the engine refuses, does not allow in the deck or
    does not know come first in the deck, in groups of its reason with a count, sideboard cards too.
    "Remove these N cards" takes a group out in one undo step (and says so when the commander was in
    it); a click on a card's name (Enter on its unchanged count) searches its types and mana value
    among the cards that work and fit. Nothing is removed or replaced by itself, and a deck only
    looked at is not written.
  - "Import cards" (`ui/ImportCardsModal`) adds a pasted list to the open deck: counts add up, its
    sideboard to the sideboard, the commander stays, one undo step. Refused and unknown cards go in,
    to be fixed; lines not read, cards left out and cards past the 500 a deck holds are named first.
  - Two commanders (CR 702.124): under one commander "Add a second commander" shows when the engine
    takes a card that works beside it, and lists only those. Clicking one of a pair lists what goes
    with the other; the old one stays as a card. "−" on one leaves the other commander. A saved deck
    with two commanders is judged by both; a pair is marked in "View deck list".
  - The companion (CR 702.139, 903.11a) is the one card outside the deck: with an empty sideboard,
    "Add a companion" shows when the engine takes a card that works there and fits the commanders.
    A sideboard of more than one card (a pasted list) is never dropped. No card with companion works
    in a game yet, and no game offers the companion action (CR 116.2g), so today the slot is not
    offered.
  - Undo and redo (`Ui.Decks.DeckHistory`, 200 steps): buttons, Ctrl+Z, Ctrl+Y or Ctrl+Shift+Z.
    A typed count is one step, a rename is one. A name the file gave the deck (another window's, or
    a numbered one) stays through undo. An undone deck is saved like any other change;
    leaving or duplicating forgets the steps. A text box keeps Ctrl+Z and Ctrl+Y for its own typing,
    a count box only while it holds something not entered.
  - "Rename" (or F2) edits the title: Enter or leaving the box keeps it, Escape does not.
  - "Duplicate" writes "<name> copy" as a new file and goes on with that one. "Copy as text" puts
    `Commander`, `Deck` and `Sideboard` sections, plain card names, on the clipboard
    (`DeckListWriter`), which the import reads back to the same deck, refused and unfinished ones
    too. An automated run keeps the text instead (`ClipboardText.Taken`).
  - Gallery 89w-89zb, 89wa-89wc and 89yd (`debug/GalleryBuilder`, scripted answers); UI scenarios
    `DeckBuilderScenarios` (one names a card the engine refuses, `Illusionary Mask`: change it when
    that card is proved); `DeckBuilderModelTests`.
- Deck builder, its cards and deck logic (`Session/Decks`). Commander
  only. Nothing here judges a card or compares a colour: every answer and every word is the engine's.
  - `CardBrowser` (`Shared` is a task: built once, off the main thread): names, type lines and the
    rules text of every face, folded by `CardNames.Fold`. `Search(CardQuery)` reads only the index
    and is run off the main thread. Every word typed is in name, type or text, a quoted run is one
    phrase; a name that starts with what was typed comes first, then a word of it, then a name holding it or
    every word typed.
  - `PoolAnswers.Shared`, the engine's answers for the whole pool, on below-normal threads.
    `Playable(seats)` never waits: the cards no name-only rule refuses
    (`CardImplementation.RefusalOf`), then confirmed 200 at a time as a game builds them
    (`DeckSupport`, whose cache they fill). `NotAllowedWith(commander)` is one
    `DeckValidator.Check` with the whole pool as the deck; a card named by a colour identity, ban,
    legality or not-a-deck-card problem is not allowed, with that message. Kept for no commander and
    for the newest one only (7 to 9 MB each).
    `PartnersOf(commander)` is one `DeckValidator.Check` of the two marked cards for each legendary
    card (no `Commander`, `PartnerPair` or `InvalidEntry` problem), kept per commander;
    `Companions()` one of each card set outside (no `Sideboard` problem). Both stop when cancelled
    and are then asked again.
  - `DeckEdit`: each edit is a new `SavedDeck`; the commander is a line of the main deck
    (CR 903.5a), and removing the line removes the mark.
  - `DeckVerdict` runs `DeckImport.Check(SavedDeck, ...)` off the main thread: one running, one
    waiting (the newest), an answer for an older deck is dropped; the screen polls it.
  - `DeckLibrary.Save(deck, was)` writes any deck, unfinished or empty included. When the file no
    longer holds `was`, or is gone or unreadable, nothing is written over it and the edit is a new
    deck named "<name> 2": the returned deck is the `was` of the next save.
  - `MatchFormat.DeckSize` is the engine's `DeckRules().MinimumCards`.
  - Tests: `CardBrowserTests`, `PoolAnswersTests` (`TheNameOnlyRules_AgreeWithAGamesCheck` fails
    when the name-only short cut no longer holds), `DeckEditTests`, `DeckVerdictTests`,
    `DeckSaveTests`, `CardReasonsTests`.
- Commander decks (#186; `DeckImport.Check(text, format, commanders)`, `Ui.Decks.CommanderCopy`,
  `ui/CommanderPicker`, `ui/CommanderDeckModal`): a deck has a format (`DeckImportResult.Format`); a list
  with a commander section is a Commander deck whatever was chosen. Commanders come from the list's
  section, else (Magic Online) from one or two single legendary non-companion cards in the sideboard of a
  deck with room for them, else the player clicks them (at most two; a third replaces the oldest). A
  section of more than two cards marks none. The player's marks are dropped when the pasted text says
  something else of its commander (`DeckImport.MarksStand`). Every
  mark and every edit of the pasted text runs the engine's `DeckCheck.Problems` again, off the main
  thread; all its messages are shown, each naming its card. The client offers legendary cards (and
  whatever `DeckValidator.CanBeCommander` accepts) and judges none: the engine says what is legal. A
  Commander deck is kept legal or not (`CanKeep`) so it can be marked
  and read; it is not a `PlayableDeck` unless nothing refuses it. A `PlayableDeck` carries its
  commanders into the game (#188): choosing a saved deck of the other kind of format chooses its
  format. Against bots only: the online format
  list leaves Commander out and `OnlineHost` refuses it. Gallery 89k-89n; UI scenarios `DeckScenarios`.
- Formats (#183; `Session/MatchFormat`, `Session/DeckLegality`): `MatchFormat.All` is the engine's
  `GameFormat` list, Modern unless changed (`MatchFormat.Online`: the ones without a commander);
  screens never use the engine's enum. Legality and its words are the engine's (`DeckValidator`, the deck half of
  `DeckCheck`; `FormatTests` pins the two equal): `GameHost.Start` checks every seat's deck and
  sideboard and throws `IllegalDeckException` (all reasons) before the facade is built; cards
  the engine cannot play are not a matter of format and keep their own marks (#52). Every built-in list
  is legal in Modern (`FormatTests`), and no built-in or imported deck skips the check. Only the test
  seam `SessionTestHooks.DeckCards` (by seat index) deals an unchecked scripted list (e.g. 36
  copies of one card) in place of a seat's deck. Online: the host's format goes to the guest in `Welcome` (protocol 2), the
  guest's deck is checked with its `Hello` (`RefusalReason.IllegalDeck`) and the host's before a lobby
  opens. Deck select: "Format: X" opens the list; an illegal deck is marked with the reason
  (`DeckAvailability.Illegal`, `DeckOffer`), can be chosen to read every reason in "View deck list",
  and starts no game; the bot never gets one. Under `Tokens.DeckPanelShort` the panel's curve gives
  way to the line above Start; set it once per refresh (hiding it again after leaves the column stale). Where a card's text shows, the preview note adds "Banned
  / Restricted / Not legal in X" (`Ui.Board.PreviewNote`). Gallery 61f, 89d-89g. `--autoplay
  --format=<id>` chooses the format by clicks, `--seats=N` the number of players.
  Online (#219) deck select comes before host or join, so its choice is only the hosting format
  ("Hosting format: X", `OnlineCopy.FormatWhenHosting`) and blocks nothing there
  (`DeckOffer.StartOnline`, `CountOnline`): hosting checks your deck, the host checks a joiner's. A
  joined game names the host's format on the loading screen and as the log's first line
  (`SessionHost.IsJoinedGame`, `MatchViewModel.Note`). Gallery 89h-89j. The lobby does not carry the
  format (#217; `release/PRIVACY.txt` lists what a lobby holds).

## Precon decks

"Get precon decks" on deck select (against the bots) lists MTGJSON's Commander decks and adds the one
chosen to "My decks". Pieces: `Session/Precons/MtgjsonJson` (reads the files),
`Presentation/Precons/PreconSource` (download, checksum, cache under `user://cache/precon`),
`Ui/Decks/PreconList`, `PreconAdd`, `PreconCopy` (order, what "Add" does, words),
`game/ui/PreconDecksModal`.

- **Network.** Only on a click: the list when the box opens (at most one new copy a day), a deck when
  "Add" is pressed (30 days). Nothing about the player is sent. `--offline` serves only saved files;
  an old copy is shown with its date. Closing the box or pressing another "Add" cancels the request.
- **Downloaded words** are untrusted: they go to a plain `Label` or `Button` only.
- **Adding** saves through `DeckLibrary`, never over a saved deck. The same cards again write nothing.
  A deck added from this precon (`added.json` beside the cached files) or of its name as saved (40
  characters) is asked about before a second one. The added deck is checked like any saved deck, for
  the number of players chosen on deck select, which the message names (some cards are refused only
  at three or more seats); a bot can take it once every card of it can be played.
  "Choose this deck" is offered only when the check has nothing against the deck; else the main
  button is "Open in the deck builder".
- **Ready decks.** `src/Majik.Client.Ui/Decks/ReadyPrecons.tsv` marks the decks known to be ready and
  lists them first: name and set code as MTGJSON's index has them, **never card lists**. It only
  orders and marks; the check after "Add" is what counts. **Update it when a target deck is finished**
  (one deck at a time since 2026-12-26, per the work order in the umbrella `docs/process/models.md`).
  Add a line for that deck, then add the deck once in a client built against the pinned engine, with
  four players chosen. Keep the line only if the check says "All 100 cards can be played in a game of
  4 players". Do not download the whole catalog to work out which decks are ready.
- **Automated runs never reach the network.** `--autoplay`, `--gallery`, `--scenario-host` and
  `--cue-benchmark` are offline unless given `--precon-source=<folder>` (debug builds: the files of
  the folder stand for the site), and keep files in `--precon-cache=<folder>`.
  UI scenarios `PreconScenarios`, with invented lists.
- **Licence.** MTGJSON is MIT: the notice is in `NOTICE`, the release `README.txt` and the box, and
  `tools/release/Test-ReleaseZip.ps1` refuses a zip without it.
