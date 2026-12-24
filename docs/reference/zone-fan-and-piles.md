# Zone fan, graveyard and exile piles, picks in a pile

The fan over the library, graveyard and exile, and where a pick in a pile is clicked.

Moved from the client `CLAUDE.md`. A feature pull request edits this file, not `CLAUDE.md`.

- Zone fan (#166, design `../../../docs/superpowers/specs/2026-12-06-zone-fan-design.md`; steps 2 and 3: library, graveyard, exile):
  `PromptSurface.Fan` (a `LibraryPickPrompt`; `PickHomeKind.Fan`) is `match/FanView` + `FanController` (`match/prompts/ModalControllers.cs`):
  no window, the board dimmed and blurred behind, the whole library in true order along an arc with the large
  preview above. Geometry, magnifier and hit-testing are pure (`Ui.Layout.FanLayout`; groups ready for several
  zones); focus, stepping, selection, copy and "stays open" are `Ui.Interaction.FanPick`, `FanCopy`, `FanContinuity`.
  One answer per pointer position: `FanLayout.CardUnder` (of the cards that would cover the point once
  magnified, the one whose resting place is nearest its angle) is what the magnifier, the preview and a
  click all take. It looks at no card's current place, so it holds while cards move and cannot flicker.
  The magnifier is anchored and only grows a card from its foot, never lifts it, so that card is also the
  one drawn under the pointer once it has arrived. A click takes the card previewed (`FanPick.Taken`),
  which the keys may have moved under a resting pointer; a press the pointer did not travel to (a touch) is
  read where it landed first. Choosable cards rise and glow
  cyan, the rest dim (all choosable: none rise or dim); the selected one is gold. Click or Enter selects, "Take
  <name>" / Space confirms, "Find nothing" declines (only where `LibraryPickPrompt.CanDecline`: engine #5199), Esc does nothing (it cancels only a cast the engine lists),
  wheel and left / right step through every card. The screen owns the fan (`Match.OpenFan`): the next search of
  the same zone and owner (`CardSnapshotDto.Zone` / `OwnerId`) keeps it up, the taken card flying to where it
  went; with no next pick within `Tokens.FanHoldSeconds` it closes (the view model has no prompt between picks).
  Close it with `Close()`, never `QueueFree`. Fan cards are laid out once and their wrapper is moved (a card
  re-sized every frame would re-bake its face). The via-UI driver clicks a card by id (focus, then its current
  rect) or steps to it with the arrows. Gallery 35, 35b, 35d, 35e (60 cards), 35f.
- Graveyard and exile (#153): each is a `match/ZonePile` on its owner's plate (the top three cards fanned,
  painted frames or cached images, with the count); a click opens it in the fan. `FanMode` says how the fan
  stands: `Pick` (board dimmed, the fan has the buttons), `Beside` (`PromptReach.BoardStaysLive`: something
  outside the piles can be picked too; the board stays bright, a smaller fan at its foot, buttons in the
  action cluster, the large preview left of the board; the lit pile puts the fan away and brings it back, the
  way to a land under it) and `Browse` (no prompt answered: nothing dims; Esc, Space, "Close" or a click away
  closes; at priority the cards you can cast or use are gold and a click acts). `Ui.Interaction.ZoneFan` says
  which prompts open it (`TargetsPrompt`, and a PickOne / PickN `ChoicePrompt`, with a candidate whose `Zone`
  is Graveyard or Exile, engine #4398) and builds the groups (graveyards first, yours before the opponent's,
  labelled; a face-down exiled card gets a stand-in key). Several picks: a click toggles, the sub-line counts
  "2 of up to 2". Gallery 42l, 42m, 42p-42u.
- Picks in a pile (#92, class): `Ui.Interaction.PickHomes` is the one place that says where each
  legal candidate of a prompt is clicked: the board (battlefield, your hand, a revealed opponent hand
  card, the stack, a player), a pile (either player's graveyard or exile) or the prompt's modal. A
  targets prompt with a candidate in a pile lights that pile cyan (`V.ZoneTarget`, with the count) on
  either plate (`PromptController.Pile`) and opens it in the zone fan (above), where the candidates rise
  and glow cyan and a click toggles the pick exactly as a board click does; the hint names the lit pile
  (`PickHomes.TargetHint`) and the arrow ends at the pile. A candidate's pile is its snapshot's `Zone` and
  `OwnerId`. Priority keeps the gold pile through the same code. Guards:
  `PickHomesTests` (Ui) and `GraveyardTargetHomeTests` (Session: Agatha's Soul Cauldron with
  its target in the bot's graveyard) and `ExileCastHomeTests` (a card cast from exile with a Junk token's permission); `PickHomes.Unhomed` must stay empty. The layout audit's
  `answerable` counts a lit pile and the fan's choosable cards; the via-UI driver clicks the card in the fan
  (opening the lit pile first if it was put away). Anything it takes from a graveyard or exile is also counted in the exercised list (`Cast(graveyard)`,
  `Targets(graveyard)`, "..., several") and printed as `[via-ui] from a pile: ...`.
  The engine offers no cancel at an ability's targets yet (Majik-Gaming/majik#4343): only Clear. Gallery 42l.
