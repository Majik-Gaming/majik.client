# Cards: printed text, images and refused cards

Card names to printed text and pictures, the Scryfall image cache, and how a card the engine refuses shows. Card images are never committed (README "Card images").

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- Names to printed text and pictures (#176, `Cards/CardLookup`; look nothing up by `Get` alone for
  a name the engine gives): `Printed(name)` for a card object (either face's name of a double-faced
  card gives that face only, CR 712.6c / 712.6d, engine #4417; a split or adventure card stays whole),
  `PrintedSpell(name)` for a spell (a split half, fused card or adventure is on the stack as its face,
  engine #3813), `ImageName(info, name)` for the picture (a face of a one-sided card is on the card's
  one picture) and `WithBackFaces(deck)` for the prefetch. The pool's one power / toughness is the
  first face's; a back face never prints it, nor a mana cost. The pool has no cost or colours for a
  double-faced card (the snapshot supplies the front's cost and the colours). A multi-face card's rules
  text is in its faces only (`CardEntity.Faces`); `CardInfoService` joins them ("\n//\n") and gives a
  face its part. Guards: `CardInfoServiceTests`, `TransformedFaceInAGameTests` (real engine #4417).
- `Cards/CardInfoService` reads printed card text from the embedded pool.
- `Cards/ScryfallImageCache` (`ICardImageCache`) fetches card images. Scryfall's rules, which
  it enforces: a generic `User-Agent` (`MajikClient/0.1`) and an `Accept` header on every
  request; at most 10 requests a second (at least 100 ms apart); honour 429 / Retry-After;
  cache forever and never re-download. Only the card name is sent. Its
  collection lookup rejects the joined `A // B`, so a multi-face card is asked for by its first face's
  name; a back face is cached under its own name, from `card_faces[1]`. `RequestCount` and
  `Cached(names)` report what a run fetched and what is on disk. Tests use a fake
  `HttpMessageHandler`; automated tests never touch the network.
- Refused cards (#52; engine `CardSnapshotDto.IsPlayable` / `NotPlayableSummary`, Majik-Gaming/majik#4879): a card the
  engine does not implement in full is never offered. The verdict and the words are the engine's: `CardView.NotPlayable`
  is its summary ("Dash is not supported yet."), and the client judges no card and cuts nothing out of a reason string.
  `Ui.Board.RefusedCard` says where it shows. In your hand a refused card the prompt does not offer is grey
  (`CardLook.Refused`, `CardNode.SetRefused`, `Tokens.Refused*`: no colour left) with a slashed disc on its top-left
  corner (`match/RefusedMark`), with or without a prompt; a card that only can't be cast now is dimmed with its colour,
  has no mark and is plain when no prompt is up. The hand shows no words: a covered card shows only a strip and its foot
  is under the window's edge, so a word tag ran into the next card's. A refused card the prompt does offer keeps the
  offered look (CR 712.3: the engine judges a two-faced card's front face and may still offer its back). The preview's
  note says why (`CardFace.StateNote`: "Not playable: ..." / "Front face not playable: ..."), for cards in a hand, a
  pile or a modal, never for a permanent. Modal tiles built from the state (the opening hand) are grey and tagged
  "Not supported" / "Front not supported".
  Deck select: `Session.DeckSupport.Unsupported(names)` is the engine's deck check (`CardPlayability.RefusedIn`, kept
  per name), read off the main thread with the deck lists; `Ui.Decks.DeckRefusals` counts by copy (main deck and
  sideboard) and words it: the tile's "8 not supported", the same count beside the panel's "View deck list", and the deck list's first section with each
  card and its reason. It takes any name lists, for the deck import flow (#185). The gallery waits for
  `DeckSelect.Loaded` before a deck-select shot. Only decks that can be chosen are checked: a deck that is not available (#205) shows its own reason. Gallery 61-61e, 87. Guard: `RefusedCardsTests` (Session; real engine).
