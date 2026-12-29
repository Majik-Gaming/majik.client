using System.Collections.Concurrent;
using Godot;
using Majik.Client.Game.Autoload;
using Majik.Client.Presentation.Match;
using Majik.Client.Session;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using MatchScreen = Majik.Client.Game.Scenes.Match;

namespace Majik.Client.Game.Debug;

/// <summary>
/// Debug gallery: <c>-- --gallery --shots=dir [--only=name]</c>. Shows the real match screen
/// driven by <see cref="DemoSession"/>, a scripted <see cref="IGameSession"/> with hand-made
/// states and prompts, for the prompts a short bot game rarely reaches (scry, trigger order,
/// modes, X, damage division, piles, an unanswerable prompt) and a stress board (35 permanents,
/// 15 cards in hand). Each scene is staged mid-choice, captured, and the app quits with 0.
/// Nothing here is reachable from a normal launch.
/// <para>The visual check runs it on a fixed clock with no vsync (#250): the waits here are game
/// time, much shorter in wall time. Work off the main thread is waited for, never timed.</para>
/// </summary>
public partial class Gallery : Node
{
    private readonly DemoSession _session = new();
    private List<(string Name, GameStateDto State, PromptDto Prompt)> _scenes = [];
    private Screenshots? _shots;
    private int _index = -1;
    private double _wait;
    private string? CardNameQuery => _scenes[_index].Name switch
    {
        "40-name-2-results" => "lightning",
        "40-name-3-refused-land" => "Island",
        "40-name-4-no-hit" => "No such card xyz",
        _ => null,
    };
    private int _phase;
    private Task? _prefetch;

    public override void _Ready()
    {
        var host = SessionHost.Instance;
        var dir = host.Args.Get("shots") ?? ProjectSettings.GlobalizePath("user://gallery");
        _shots = new Screenshots(dir) { Settle = 0.6 };
        AddChild(_shots);
        // A scene whose prompt is for the bot leaves the viewer with no prompt, which only holds
        // before any viewer prompt has been shown (a later bot prompt would not clear it): first.
        _scenes = DemoBoards.Scenes(_session.ViewerId, _session.BotId)
            .OrderBy(s => s.Item3.PlayerId == _session.BotId ? 0 : 1).ToList();
        // --only=a,b: the scenes whose name contains any of the parts.
        if (host.Args.Get("only") is { } only) _scenes = _scenes.Where(s => Matches(s.Name, only)).ToList();
        GD.Print($"[gallery] {_scenes.Count} scenes -> {dir}");
    }

    public override void _Process(double delta)
    {
        var host = SessionHost.Instance;
        _wait += delta;
        switch (_phase)
        {
            case 0 when _wait > 0.5 && _prefetch == null:
                // Online: every image is on disk before the first shot, so no frame shows a
                // fallback that a real match would not (offline this completes at once).
                var names = _scenes.SelectMany(s => s.State.Players.SelectMany(p =>
                        p.Hand.Cards.Concat(p.Battlefield.Cards).Concat(p.Graveyard.Cards).Concat(p.Exile.Cards)))
                    .Select(c => c.Name).Concat(_scenes.SelectMany(s => s.State.Stack.Select(o => o.Description)))
                    .Where(n => !string.IsNullOrEmpty(n) && n != "(hidden)");
                _prefetch = CardImages.TextOnly || CardImages.Instance == null ? Task.CompletedTask : CardImages.Instance.Prefetch(names);
                break;
            case 0 when _prefetch is { IsCompleted: true } && _wait > 0.5:
                Next();
                break;
            case 1 when _wait > 0.5 && GetTree().CurrentScene is MatchScreen match && match.Vm == host.ViewModel:
                match.DebugStage();
                if (DemoBoards.Hovers.TryGetValue(_scenes[_index].Name, out var hover)) match.DebugHover(hover);
                if (DemoBoards.Clicks.TryGetValue(_scenes[_index].Name, out var click)) match.DebugClick(click);
                if (DemoBoards.Shows.TryGetValue(_scenes[_index].Name, out var show)) match.ShowPlayer(show);
                if (_scenes[_index].Name is "phased-out-fan" or "phased-out-whole-board-fan") match.YourPlate.PhasedOutButton.EmitSignal(BaseButton.SignalName.Pressed);
                if (DemoBoards.ModalHovers.TryGetValue(_scenes[_index].Name, out var tile)) match.DebugModalHover(tile);
                if (DemoBoards.Cues.TryGetValue(_scenes[_index].Name, out var cue))
                {
                    // An event arrives with the next state; the cue is captured mid-animation
                    // (with --freeze-cues it holds at its peak).
                    _session.Emit(cue.After, cue.Event, _scenes[_index].Prompt);
                    _wait = 0;
                    _phase = 4;
                    break;
                }
                if (DemoBoards.Refusals.TryGetValue(_scenes[_index].Name, out var refusal))
                {
                    // Answer with the scripted (refused) command, then capture the message.
                    _session.RejectWith = refusal.Reason;
                    _ = host.ViewModel!.Submit(refusal.Command);
                    _wait = 0;
                    _phase = 4;
                    break;
                }
                if (CardNameQuery is { } query)
                {
                    match.DebugCardNameQuery(query);
                    _phase = 8;
                    break;
                }
                if (!match.CardNameSettled) break;
                _shots!.Take(_scenes[_index].Name);
                _phase = 2;
                break;
            case 8 when GetTree().CurrentScene is MatchScreen { CardNameSettled: true }:
                _shots!.Take(_scenes[_index].Name);
                _phase = 2;
                break;
            case 4 when _wait > (DemoBoards.Cues.ContainsKey(_scenes[_index].Name) ? 0.08 : 0.4):
                _session.RejectWith = null;
                _shots!.Take(_scenes[_index].Name);
                _phase = 2;
                break;
            case 2 when !_shots!.Busy:
                // --frame-time=S: render this board uncapped (no vsync) for S seconds and print
                // the mean frame time (an anti-aliasing or paint cost check).
                if (SessionHost.Instance.Args.Get("frame-time") is { } ft && double.TryParse(ft, System.Globalization.CultureInfo.InvariantCulture, out var secs))
                {
                    DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
                    Engine.MaxFps = 0;
                    _timing = (secs, Time.GetTicksUsec(), 0);
                    _phase = 7;
                    break;
                }
                Next();
                break;
            case 7:
                _timing.Frames++;
                var elapsed = (Time.GetTicksUsec() - _timing.Start) / 1e6;
                if (elapsed < _timing.Seconds) break;
                GD.Print($"[frame-time] {_scenes[_index].Name}: {elapsed * 1000 / _timing.Frames:0.00} ms/frame over {_timing.Frames} frames (msaa_2d={GetViewport().Msaa2D}, {DisplayServer.WindowGetSize()}); faces: {Table.CardNode.Bakes} bakes, {Table.CardNode.BakeMs / Math.Max(1, Table.CardNode.Bakes):0.00} ms each, {Table.CardNode.BakedAlive} alive, {Table.CardNode.BakedBytes / 1048576.0:0.0} MB");
                Next();
                break;
            // Deck select reads its deck lists and the engine's deck check off the main thread (#52):
            // the step and the shot wait for them, so a tile never shows half its facts.
            case 5 when GetTree().CurrentScene is Scenes.DeckSelect { Loaded: false }:
                _wait = 0;
                break;
            // The deck builder's search runs off the main thread; its loading scene never ends.
            case 5 when GetTree().CurrentScene is Scenes.DeckBuilder { Settled: false } && !_ends[_end].Name.Contains("loading"):
                _wait = 0;
                break;
            // The import box's check runs off the main thread too (#185).
            case 5 when _thenDone && GetTree().CurrentScene is Scenes.DeckSelect { ImportBox: { Checked: false } }:
                _wait = 0;
                break;
            case 5 when !_thenDone && _wait > 0.3 && GetTree().CurrentScene != _sceneBefore && GetTree().CurrentScene?.SceneFilePath == _ends[_end].Scene:
                // A step on the screen once it is up (open a picker, press a filter chip).
                _thenDone = true;
                if (_ends[_end].Then is { } then) { then(GetTree().CurrentScene!); _wait = 0; }
                break;
            case 5 when _thenDone && _wait > 0.6 && GetTree().CurrentScene?.SceneFilePath == _ends[_end].Scene:
                _shots!.Take(_ends[_end].Name);
                _phase = 6;
                break;
            case 6 when !_shots!.Busy:
                NextEnd();
                break;
        }
    }

    // The screens after the board scenes: game over (the safety net's draw, a victory), the
    // main menu and deck select (the End and Decks mockups).
    private readonly List<(string Name, string Scene, Action Show, Action<Node>? Then)> _ends = [];
    private bool _thenDone;
    private Node? _sceneBefore;
    private int _end = -1;

    private void BuildEnds()
    {
        var host = SessionHost.Instance;
        var options = new LocalGameOptions("You", "Prowess", "Burn", 0);
        var me = _session.ViewerId;
        var bot = _session.BotId;
        // The game's events for the recap (#20): a fresh view model over them, so the final blow and
        // the counts come through the same code as a real game.
        // Each result stands over the same scripted board (the first), whatever ran before it.
        MatchResult? shown = null;
        void Finish(EndedMessage ended, string? safety, Func<MatchView, MatchView>? change = null,
            IEnumerable<EventDto>? events = null, bool concede = false)
        {
            var board = DemoBoards.Scenes(me, bot).First();
            var view = MatchViewBuilder.Build(board.Item2, me, null);
            var final = change?.Invoke(view) ?? view;
            var replay = new DemoSession(me, bot);
            var vm = new MatchViewModel(replay, Majik.Client.Presentation.Cards.CardInfoService.Shared);
            if (safety != null) replay.Seed([Ev("LoopSafetyNetTrippedEvent", new { message = safety })]);
            replay.Seed(events ?? []);
            if (concede) _ = vm.Concede();
            vm.Pump();
            shown = new MatchResult(ended, final, vm.Log.ToList(), options, safety, vm.Recap(ended, final, options.MaxTurns));
            var behind = new DemoSession(me, bot);
            host.Attach(behind, options);
            behind.Show(board.Item2, board.Item3);
        }
        void Over(Node match) => ((MatchScreen)match).OpenResult(shown!);
        _ends.Add(("70-gameover-safety-net", Screens.Match,
            () => Finish(new EndedMessage(GameOutcome.Draw, null, null), "Runaway loop: 5000 actions this step",
                v => v with { TurnNumber = 6 }), Over));
        _ends.Add(("71-gameover-victory", Screens.Match,
            () => Finish(new EndedMessage(GameOutcome.Won, me, null), null,
                v => Lives(v with { TurnNumber = 9 }, other: 0, you: 12),
                DemoGames.Victory(me, bot)), Over));
        _ends.Add(("72-gameover-defeat", Screens.Match,
            () => Finish(new EndedMessage(GameOutcome.Lost, bot, null), null,
                v => Lives(v with { TurnNumber = 6 }, other: 7, you: 0),
                DemoGames.Defeat(me, bot)), Over));
        _ends.Add(("73-gameover-conceded", Screens.Match,
            () => Finish(new EndedMessage(GameOutcome.Lost, bot, null), null,
                v => Lives(v with { TurnNumber = 4 }, other: 14, you: 9),
                DemoGames.Defeat(me, bot).Take(6), concede: true), Over));
        // A loss to 21 combat damage from one commander (CR 903.10a), with life still on the plate.
        var krenkoId = Guid.NewGuid();
        _ends.Add(("74-gameover-commander-damage", Screens.Match,
            () => Finish(new EndedMessage(GameOutcome.Lost, bot, null), null,
                v => Lives(v with { TurnNumber = 11, LethalCommanderDamage = 21 }, other: 28, you: 19)
                    .WithPlayer(v.ViewerId, p => p with { CommanderDamage = [new CommanderDamageView(krenkoId, "Krenko, Mob Boss", 21)] }),
                DemoGames.Commander(me)), Over));
        _ends.Add(("80-main-menu", Screens.MainMenu, () => host.GoTo(Screens.MainMenu), null));
        // Every button variant in every state (#28), over the main menu.
        _ends.Add(("85-buttons", Screens.MainMenu, () => host.GoTo(Screens.MainMenu), n => n.AddChild(new ButtonGallery())));
        _ends.Add(("85b-buttons-small", Screens.MainMenu, () => host.GoTo(Screens.MainMenu), n => n.AddChild(new ButtonGallery { Part = 1 })));
        // Settings in a build without Epic and in one with it (the extra button), whichever this build is.
        _ends.Add(("86-settings", Screens.MainMenu, () => host.GoTo(Screens.MainMenu), n => n.AddChild(new Majik.Client.Game.Ui.SettingsModal(epicBuild: false))));
        _ends.Add(("86b-settings-epic", Screens.MainMenu, () => host.GoTo(Screens.MainMenu), n => n.AddChild(new Majik.Client.Game.Ui.SettingsModal(epicBuild: true))));
        // Deck select is scripted like every board here: which decks are available is set per
        // scene, so the pictures do not change as the engine proves cards (#205). 81-84: every deck.
        void Decks(Func<string, int, DeckAvailability> of)
        {
            Scenes.DeckSelect.ScriptedAvailability = () => BuiltInDecks.AllNames.Select(of).ToList();
            // The mode and format first: the deck choices are kept per kind of list.
            host.DeckMode = DeckSelectMode.Bot;
            host.Format = MatchFormat.Modern;
            host.TableSize = 2;
            host.FirstSeat = null;
            host.ChosenDeck = "Prowess";
            host.SetBots("Burn");
            host.OpenLibrary(); // a gallery run holds its decks in memory: never the player's own
            host.ChosenSaved = null;
            host.LastImport = null;
            host.SavedChecks.Scripted = null;
            host.ImportText = "";
            Majik.Client.Game.Ui.ImportDeckModal.ScriptedCheck = null;
            host.GoTo(Screens.DeckSelect);
        }
        static DeckAvailability Whole(string deck, int i) => DeckAvailability.Whole(deck);
        // Not available, with a count that differs per deck (0 to 48 of 60) and two cards it waits on.
        static DeckAvailability Short(string deck, int i) => DeckAvailability.Short(deck, i * 7 % 49, 60,
            new RefusedDeckCard("Lightning Bolt", 4, "Lightning Bolt is not proved in a game yet: line 1 not proved.", true),
            new RefusedDeckCard("Mountain", 2, "Mountain is not proved in a game yet: line 0 not proved.", true));
        // Available, and holding cards a game refuses (#52): more than a Constructed deck needs, so
        // what is left still plays (CR 100.2a).
        static DeckAvailability Holding(string deck) => new(deck, 64, 60, true,
        [
            new RefusedDeckCard("Ragavan, Nimble Pilferer", 3, "Dash is not supported yet.", false),
            new RefusedDeckCard("Faithless Looting", 1, "Part of its text is not supported yet: \"then discard two cards.\"", false),
        ]);
        _ends.Add(("81-deck-select", Screens.DeckSelect, () => Decks(Whole), null));
        _ends.Add(("82-deck-select-combo-filter", Screens.DeckSelect, () => Decks(Whole),
            n => ((Scenes.DeckSelect)n).FilterBy(Majik.Client.Presentation.Decks.DeckArchetype.Combo)));
        _ends.Add(("83-deck-select-opponent", Screens.DeckSelect, () => Decks(Whole),
            n => ((Scenes.DeckSelect)n).OpenBotDeckPicker()));
        // Keyboard: Tab from the search box past the five chips to the third deck tile (the focus ring).
        _ends.Add(("84-deck-select-keyboard", Screens.DeckSelect, () => Decks(Whole),
            n => GD.Print("[gallery] deck-select tab ring: " + string.Join(" > ", ((Scenes.DeckSelect)n).WalkTabRing(8)))));
        // #205: decks the engine marks not available are greyed with the reason and the count, after
        // the available ones. The remembered choice (Prowess) is not available: the screen falls back.
        _ends.Add(("88-deck-select-unavailable", Screens.DeckSelect,
            () => Decks((d, i) => d is "Burn" or "Yawg" ? Whole(d, i) : Short(d, i)), null));
        // The bot's picker: the same greyed tiles; the Random tile stays (it picks an available deck).
        _ends.Add(("88b-deck-select-unavailable-bot", Screens.DeckSelect,
            () => Decks((d, i) => d is "Burn" or "Yawg" ? Whole(d, i) : Short(d, i)),
            n => ((Scenes.DeckSelect)n).OpenBotDeckPicker()));
        // One deck available: both seats play it, and the line above Start says so.
        _ends.Add(("88c-deck-select-one-deck", Screens.DeckSelect,
            () => Decks((d, i) => d == "Burn" ? Whole(d, i) : Short(d, i)), null));
        // No deck available: no game, Start is off and the line says why.
        _ends.Add(("88d-deck-select-no-deck", Screens.DeckSelect, () => Decks(Short), null));
        // Keyboard: Tab skips the greyed tiles (search, five chips, the two available tiles, the panel).
        _ends.Add(("88e-deck-select-unavailable-keyboard", Screens.DeckSelect,
            () => Decks((d, i) => d is "Burn" or "Yawg" ? Whole(d, i) : Short(d, i)),
            n => GD.Print("[gallery] deck-select tab ring (unavailable decks): " + string.Join(" > ", ((Scenes.DeckSelect)n).WalkTabRing(8)))));
        // #52: a deck that can be chosen and holds cards the engine refuses: its tile and the panel
        // show the count, and its list opens with them and their reasons.
        _ends.Add(("87-deck-list-refused-cards", Screens.DeckSelect,
            () => Decks((d, i) => d == "Prowess" ? Holding(d) : Whole(d, i)),
            n => GD.Print("[gallery] deck list with refused cards: " + ((Scenes.DeckSelect)n).OpenRefusedDeckList())));
        // #185: importing a list. The refusals are scripted, so the picture does not change as cards
        // are proved: most of the list waits on the same thing and is one group with a count.
        _ends.Add(("89-deck-import-refused", Screens.DeckSelect, () =>
        {
            Decks(Whole);
            host.ImportText = string.Join('\n',
                "4 Ragavan, Nimble Pilferer (MH2) 138", "4 Dragon's Rage Channeler (MH2) 121", "4 Mishra's Bauble (2XM) 271",
                "4 Lightning Bolt (2X2) 117", "4 Unholy Heat (MH2) 145", "2 Lightening Strike", "20 Mountain", "",
                "Sideboard", "2 Blood Moon (2XM) 118");
            Majik.Client.Game.Ui.ImportDeckModal.ScriptedCheck = _ => ScriptedImport();
        }, n => ((Scenes.DeckSelect)n).OpenImport().Check()));
        // A list nothing refuses (the engine's own check, on basic lands): "Use this deck" is on.
        var mountains = string.Join('\n', "About", "Name Sixty Mountains", "", "Deck", "60 Mountain");
        _ends.Add(("89b-deck-import-ready", Screens.DeckSelect, () => { Decks(Whole); host.ImportText = mountains; },
            n => ((Scenes.DeckSelect)n).OpenImport().Check()));
        // The imported deck, chosen: the first tile and the panel.
        _ends.Add(("89c-deck-select-imported", Screens.DeckSelect, () =>
        {
            Decks(Whole);
            host.ChosenSaved = host.Library.Add(DeckImport.Check(mountains)).Id;
        }, null));
        // #183: choosing a format, and decks the format refuses (scripted verdicts in the engine's
        // words): marked on their tiles, the chosen one starts no game, its list gives every reason,
        // and the bot's picker does not offer them.
        static DeckAvailability InLegacy(string deck, int i) => deck switch
        {
            "Prowess" => Whole(deck, i) with { Illegal = new IllegalInFormat("Legacy", ["Expressive Iteration: banned in Legacy"]) },
            "BorosEnergy" => Whole(deck, i) with
            {
                Illegal = new IllegalInFormat("Legacy", ["Ragavan, Nimble Pilferer: banned in Legacy", "main deck has 59 cards; minimum 60"]),
            },
            _ => Whole(deck, i),
        };
        void Legacy()
        {
            Decks(InLegacy);
            // Four decks only: the refused ones sort last and must be on screen.
            Scenes.DeckSelect.ScriptedAvailability = () => new[] { "Burn", "Prowess", "Yawg", "BorosEnergy" }.Select(InLegacy).ToList();
            host.Format = MatchFormat.Find("legacy")!;
        }
        _ends.Add(("89d-format-picker", Screens.DeckSelect, () => Decks(Whole), n => ((Scenes.DeckSelect)n).OpenFormats()));
        _ends.Add(("89e-deck-select-illegal", Screens.DeckSelect, Legacy, null));
        _ends.Add(("89f-deck-list-illegal", Screens.DeckSelect, Legacy, n => ((Scenes.DeckSelect)n).OpenChosenDeckList()));
        _ends.Add(("89g-deck-select-illegal-bot", Screens.DeckSelect, Legacy, n => ((Scenes.DeckSelect)n).OpenBotDeckPicker()));
        // #219: online the format is only the one you would host. The screen says so; a deck illegal
        // in it is marked, and Continue stays on for joining with it.
        _ends.Add(("89h-deck-select-online", Screens.DeckSelect, () => { Decks(Whole); host.DeckMode = DeckSelectMode.Online; }, null));
        _ends.Add(("89i-deck-select-online-illegal", Screens.DeckSelect, () => { Legacy(); host.DeckMode = DeckSelectMode.Online; }, null));
        _ends.Add(("89j-format-picker-online", Screens.DeckSelect, () => { Decks(Whole); host.DeckMode = DeckSelectMode.Online; },
            n => ((Scenes.DeckSelect)n).OpenFormats()));
        // #186: a Commander deck. Scripted verdicts in the engine's words: a list with no commander
        // section asks for one; a pair with a card outside its colour identity says which; the kept
        // deck is the first tile and its view puts the commander first.
        void CommanderFormat()
        {
            Decks(Whole);
            Scenes.DeckSelect.ScriptedAvailability = () => BuiltInDecks.AllCommanderNames.Select(d => DeckAvailability.Whole(d, 100)).ToList();
            host.Format = MatchFormat.Commander;
            host.BotSeats.Clear();
        }
        void Commander(DeckImportResult? held)
        {
            CommanderFormat();
            host.ImportText = string.Join('\n', "98 Mountain", "1 Rograkh, Son of Rohgahh", "1 Prava of the Steel Legion");
            if (held == null) return;
            host.SavedChecks.Scripted = _ => held;
            host.ChosenSaved = host.Library.Add(held).Id;
        }
        _ends.Add(("89k-deck-import-commander-asks", Screens.DeckSelect, () =>
        {
            Commander(null);
            Majik.Client.Game.Ui.ImportDeckModal.ScriptedCheck = _ => ScriptedCommander(marked: 0);
        }, n => ((Scenes.DeckSelect)n).OpenImport().Check()));
        _ends.Add(("89l-deck-import-commander-pair", Screens.DeckSelect, () =>
        {
            Commander(null);
            Majik.Client.Game.Ui.ImportDeckModal.ScriptedCheck = _ => ScriptedCommander(marked: 2);
        }, n => ((Scenes.DeckSelect)n).OpenImport().Check()));
        _ends.Add(("89m-deck-select-commander", Screens.DeckSelect, () => Commander(ScriptedCommander(marked: 1)), null));
        _ends.Add(("89n-deck-view-commander", Screens.DeckSelect, () => Commander(ScriptedCommander(marked: 2)),
            n => ((Scenes.DeckSelect)n).OpenHeldDeckList()));
        // #188: Commander against bots: the Commander lists, the number of players, and at a table
        // a mix of decks and each bot as a first player (five seats is the panel at its fullest).
        void Table(int seats, int? first = null)
        {
            CommanderFormat();
            host.ChosenDeck = "AureliaAggro";
            host.SetBots(seats > 2 ? null : "TasigurValue");
            host.TableSize = seats;
            host.FirstSeat = first;
        }
        _ends.Add(("89o-deck-select-commander-lists", Screens.DeckSelect, () => Table(2), null));
        _ends.Add(("89p-deck-select-commander-table", Screens.DeckSelect, () => Table(4), null));
        _ends.Add(("89q-deck-select-commander-five", Screens.DeckSelect, () => Table(5, first: 4), null));
        _ends.Add(("89r-deck-select-commander-bots", Screens.DeckSelect, () => Table(4), n => ((Scenes.DeckSelect)n).OpenBotDeckPicker()));
        // The panel at its fullest: five players and a held pair the format refuses.
        _ends.Add(("89s-deck-select-commander-refused", Screens.DeckSelect, () =>
        {
            Commander(ScriptedCommander(marked: 2));
            host.TableSize = 5;
            host.SetBots(null);
        }, null));
        // Your own decks: two the engine takes (its real check, on a legend and basic lands) and one
        // it refuses (scripted); at a table each bot seat has its own.
        void Saved()
        {
            Table(4);
            static string List(string name, string legend, string land) => $"About\nName {name}\n\nCommander\n1 {legend}\n\nDeck\n99 {land}";
            var plains = host.Library.Add(DeckImport.Check(List("White weenies", "Isamaru, Hound of Konda", "Plains")));
            var forests = host.Library.Add(DeckImport.Check(List("Green stompy, a deck with a very long name", "Yargle and Multani", "Swamp")));
            host.Library.Add(ScriptedCommander(marked: 2) with { Name = "Two partners" });
            host.SavedChecks.Scripted = deck => deck.Name == "Two partners" ? ScriptedCommander(marked: 2)
                : DeckImport.Check(deck, MatchFormat.Commander, 4);
            host.ChosenSaved = plains.Id;
            host.BotSeats[0] = Majik.Client.Ui.Decks.DeckKey.Saved(forests.Id);
            host.BotSeats[1] = Majik.Client.Ui.Decks.DeckKey.Saved(plains.Id);
            host.BotSeats[2] = null;
        }
        _ends.Add(("89t-deck-select-saved-table", Screens.DeckSelect, Saved, null));
        _ends.Add(("89u-deck-select-saved-bots", Screens.DeckSelect, Saved, n => ((Scenes.DeckSelect)n).OpenBotDeckPicker()));
        _ends.Add(("89v-deck-view-saved", Screens.DeckSelect, Saved, n => ((Scenes.DeckSelect)n).OpenHeldDeckList()));
        BuilderScenes(host, CommanderFormat);
        if (host.Args.Get("only") is { } only) _ends.RemoveAll(e => !Matches(e.Name, only));
    }

    private static DeckImportResult ScriptedImport() => new(
        [new(40, "Mountain"), new(2, "Lightening Strike")], [new(2, "Blood Moon")],
        Unreadable: [],
        Unknown: [new(2, "Lightening Strike")],
        Problems: ["main deck has 42 cards; minimum 60"],
        Refused:
        [
            new("Dragon's Rage Channeler", 4, "Not yet proved in a game"),
            new("Mishra's Bauble", 4, "Not yet proved in a game"),
            new("Unholy Heat", 4, "Not yet proved in a game"),
            new("Blood Moon", 2, "Not yet proved in a game"),
            new("Ragavan, Nimble Pilferer", 4, "Dash is not supported yet."),
        ],
        Notes: ["Maybeboard: 3 cards left out, not part of the deck."],
        Deck: null);

    // A Commander list of two partners and 98 cards, with none, one or both of them marked.
    private static DeckImportResult ScriptedCommander(int marked)
    {
        CommanderCard[] partners = [new("Rograkh, Son of Rohgahh", "R"), new("Prava of the Steel Legion", "W")];
        string[] problems = marked switch
        {
            0 => ["no commander is named; a Commander deck has one legendary creature, Vehicle or Spacecraft as its commander, or two that are partners (CR 903.3, 702.124a)"],
            1 => ["Prava of the Steel Legion: colour identity {W} is outside Rograkh, Son of Rohgahh's colour identity ({R}) (CR 903.5c)"],
            _ => ["Consider: colour identity {U} is outside the combined colour identity of Rograkh, Son of Rohgahh and Prava of the Steel Legion ({W}{R}) (CR 903.5c)"],
        };
        return new DeckImportResult(
            [new(97, "Mountain"), new(1, "Consider"), new(1, partners[0].Name), new(1, partners[1].Name)], [], [], [],
            problems, [new("Prava of the Steel Legion", 1, "Not yet proved in a game")], [], Deck: null)
        {
            Format = MatchFormat.Commander,
            Commanders = partners.Take(marked).ToList(),
            Candidates = partners,
        };
    }

    // A game-over board: your life and the life of every other player at the table.
    private static MatchView Lives(MatchView v, int other, int you) =>
        v with { Players = v.Players.Select(p => p with { Life = p.Id == v.ViewerId ? you : other }).ToList() };

    private static bool Matches(string name, string only) =>
        only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));


    private static EventDto Ev(string type, object payload) =>
        new(Guid.NewGuid(), type, DateTime.UtcNow, System.Text.Json.JsonSerializer.SerializeToElement(payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), 2000);
    private (double Seconds, ulong Start, int Frames) _timing;

    private void NextEnd()
    {
        _end++;
        _wait = 0;
        if (_end >= _ends.Count)
        {
            GD.Print("[gallery] done: exit 0");
            SessionHost.Instance.Quit(0);
            _phase = 3;
            return;
        }
        GD.Print($"[gallery] {_ends[_end].Name}");
        _thenDone = false;
        _sceneBefore = GetTree().CurrentScene;
        _ends[_end].Show();
        _phase = 5;
    }

    private void Next()
    {
        _index++;
        _wait = 0;
        if (_index >= _scenes.Count)
        {
            if (_ends.Count == 0) BuildEnds();
            NextEnd();
            return;
        }
        var (name, state, prompt) = _scenes[_index];
        GD.Print($"[gallery] {name}");
        // A fresh match per scene: no log line, cue, hover, focus or preview carries over from
        // the scene before (each scene's log is only its own DemoBoards.Logs lines).
        SessionHost.Instance.Attach(_session, new LocalGameOptions("You", "Prowess", "Burn", 0)
        {
            Format = DemoBoards.Formats.TryGetValue(name, out var format) ? MatchFormat.Find(format)! : MatchFormat.Modern,
        });
        if (DemoBoards.Logs.TryGetValue(name, out var log)) _session.Seed(log);
        _session.Show(state, prompt);
        _phase = 1;
    }
}

/// <summary>A scripted session: shows whatever state and prompt it is given; accepts every answer.</summary>
public sealed class DemoSession(Guid viewer, Guid bot) : IGameSession
{
    private readonly ConcurrentQueue<SessionMessage> _queue = new();
    private GameStateDto? _state;

    public DemoSession() : this(Guid.NewGuid(), Guid.NewGuid()) { }

    public Guid ViewerId { get; } = viewer;
    public Guid BotId { get; } = bot;

    private PromptDto? _shown;

    /// <summary>Follow the next library search with another, as an effect that searches twice does: the
    /// taken card goes to your hand and the rest are offered again (#166).</summary>
    public bool SearchAgain { get; set; }

    public void Show(GameStateDto state, PromptDto prompt)
    {
        _state = state;
        _shown = prompt;
        _queue.Enqueue(new PromptMessage(prompt));
    }

    public GameStateDto? GetState() => _state;

    /// <summary>Events that happened before the scene (its log lines).</summary>
    public void Seed(IEnumerable<EventDto> events)
    {
        foreach (var e in events) _queue.Enqueue(new EventMessage(e));
    }

    /// <summary>An event, then the state after it (the same prompt again, so the view refreshes).</summary>
    public void Emit(GameStateDto after, EventDto e, PromptDto prompt)
    {
        _state = after;
        _queue.Enqueue(new EventMessage(e));
        _queue.Enqueue(new PromptMessage(prompt));
    }

    public bool TryDequeue(out SessionMessage message) => _queue.TryDequeue(out message!);

    /// <summary>When set, every answer is refused with this reason (the prompt stays).</summary>
    public string? RejectWith { get; set; }

    /// <summary>Refuse only the next answer (then clear <see cref="RejectWith"/>).</summary>
    public bool RejectOnce { get; set; }

    public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default)
    {
        var reason = RejectWith;
        if (RejectOnce) RejectWith = null;
        if (reason == null && SearchAgain && command is ChooseLibraryPickCommand { SelectedInstanceId: Guid taken }
            && _shown is { LibraryView: { } library, Candidates: { } candidates } && _state is { } state)
        {
            SearchAgain = false;
            var card = library.First(c => c.InstanceId == taken);
            Show(state with { Players = state.Players.Select(p => p.Id == ViewerId ? p with { Hand = new ZoneDto([.. p.Hand.Cards, card]) } : p).ToList() },
                _shown with { LibraryView = library.Where(c => c.InstanceId != taken).ToList(), Candidates = candidates.Where(c => c.InstanceId != taken).ToList() });
        }
        return Task.FromResult(reason is { } r ? SubmitResult.Rejected(r) : SubmitResult.Ok);
    }

    public Task ConcedeAsync()
    {
        _queue.Enqueue(new EndedMessage(GameOutcome.Lost, BotId, null));
        return Task.CompletedTask;
    }

    public void End(EndedMessage result) => _queue.Enqueue(result);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Scripted event streams for the game-over scenes (#20): what a real game would have sent.</summary>
public static class DemoGames
{
    private static EventDto E(string type, object payload) =>
        new(Guid.NewGuid(), type, DateTime.UtcNow, System.Text.Json.JsonSerializer.SerializeToElement(payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), 2000);

    private static EventDto Hit(Guid target, int amount, string source, string type) =>
        E(type + "DamageDealtEvent", new { sourceInstanceId = Guid.NewGuid(), targetInstanceId = target, targetIsPlayer = true, amount, damageType = type, sourceName = source });

    private static EventDto Cast(Guid who, string card) =>
        E("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = who, kind = "Spell", description = card, cardId = Guid.NewGuid(), cardName = card });

    private static EventDto Draw(Guid who) => E("CardDrawnEvent", new { playerId = who, cardId = Guid.NewGuid(), cardName = "Mountain" });

    /// <summary>A commander's third attack makes 21 (#187).</summary>
    public static IEnumerable<EventDto> Commander(Guid me)
    {
        yield return E("TurnStartedEvent", new { playerId = me, turn = 1 });
        for (var i = 0; i < 9; i++) yield return Draw(me);
        yield return Cast(me, "Savannah Lions");
        yield return Hit(me, 7, "Krenko, Mob Boss", "Combat");
        yield return Hit(me, 7, "Krenko, Mob Boss", "Combat");
        yield return E("TurnStartedEvent", new { playerId = me, turn = 11 });
        yield return Hit(me, 7, "Krenko, Mob Boss", "Combat");
    }

    /// <summary>Prowess beats Burn on turn 9: Monastery Swiftspear attacks for the last 4.</summary>
    public static IEnumerable<EventDto> Victory(Guid me, Guid bot)
    {
        yield return E("TurnStartedEvent", new { playerId = me, turn = 1 });
        for (var i = 0; i < 8; i++) yield return Draw(me);
        foreach (var c in new[] { "Monastery Swiftspear", "Lightning Bolt", "Dragon's Rage Channeler", "Preordain", "Lava Dart",
                     "Mutagenic Growth", "Lightning Bolt", "Slickshot Show-Off", "Expressive Iteration", "Lava Dart",
                     "Mishra's Bauble", "Preordain", "Mutagenic Growth", "Faithless Looting" })
            yield return Cast(me, c);
        yield return Hit(me, 2, "Goblin Guide", "Combat");
        yield return Hit(bot, 3, "Lightning Bolt", "Spell");
        yield return Hit(bot, 2, "Monastery Swiftspear", "Combat");
        yield return Hit(me, 3, "Lava Spike", "Spell");
        yield return Hit(bot, 3, "Dragon's Rage Channeler", "Combat");
        yield return Hit(bot, 1, "Lava Dart", "Spell");
        yield return Hit(bot, 3, "Lightning Bolt", "Spell");
        yield return Hit(me, 3, "Lightning Bolt", "Spell");
        yield return Hit(bot, 4, "Slickshot Show-Off", "Combat");
        yield return E("TurnStartedEvent", new { playerId = me, turn = 9 });
        yield return Hit(bot, 4, "Monastery Swiftspear", "Combat");
        yield return E("LifeChangedEvent", new { playerId = bot, previous = 4, current = 0 });
    }

    /// <summary>Burn beats Prowess on turn 6: Goblin Guide attacks for the last 2.</summary>
    public static IEnumerable<EventDto> Defeat(Guid me, Guid bot)
    {
        yield return E("TurnStartedEvent", new { playerId = bot, turn = 1 });
        for (var i = 0; i < 5; i++) yield return Draw(me);
        foreach (var c in new[] { "Monastery Swiftspear", "Lightning Bolt", "Preordain", "Lava Dart", "Mishra's Bauble", "Dragon's Rage Channeler" })
            yield return Cast(me, c);
        yield return Hit(me, 2, "Goblin Guide", "Combat");
        yield return Hit(bot, 3, "Lightning Bolt", "Spell");
        yield return Hit(me, 3, "Lava Spike", "Spell");
        yield return Hit(me, 4, "Boros Charm", "Spell");
        yield return Hit(bot, 2, "Monastery Swiftspear", "Combat");
        yield return Hit(me, 3, "Skewer the Critics", "Spell");
        yield return Hit(me, 3, "Lightning Bolt", "Spell");
        yield return Hit(bot, 1, "Lava Dart", "Spell");
        yield return Hit(me, 3, "Eidolon of the Great Revel", "Ability");
        yield return E("TurnStartedEvent", new { playerId = bot, turn = 6 });
        yield return Hit(me, 2, "Goblin Guide", "Combat");
        yield return E("LifeChangedEvent", new { playerId = me, previous = 2, current = 0 });
    }
}

/// <summary>Hand-made boards and prompts for the gallery (real card names, so printed text shows).</summary>
public static class DemoBoards
{
    private static readonly Guid Game = Guid.NewGuid();

    private static CardSnapshotDto C(string name, string cost, string[] types, int? p = null, int? t = null, bool tapped = false,
        bool sick = false, string mana = "", Dictionary<string, int>? counters = null) =>
        new(Guid.NewGuid(), name, cost, types, p, t, tapped, sick, [], mana) { Counters = counters ?? new Dictionary<string, int>() };

    private static CardSnapshotDto Land(string name, string mana, bool tapped = false) => C(name, "", ["Land"], tapped: tapped, mana: mana);

    private static CardSnapshotDto Hidden() => new(Guid.Empty, "(hidden)", "", [], null, null, false, false, []);

    private static ZoneDto Z(IEnumerable<CardSnapshotDto> cards) => new(cards.ToList());

    private static ZoneDto Hiddens(int n) => Z(Enumerable.Range(0, n).Select(_ => Hidden()));

    private static PromptDto P(Guid me, string kind) => new(Game, me, [kind]);

    private static ManaUnitDto Unit(string key, string mana, int floating, bool treasure = false,
        string? restriction = null, string? lasts = null) =>
        new(key, mana, null, floating, restriction, null) { Treasure = treasure, Lasts = lasts };

    private static PromptDto Floating(Guid me, CardSnapshotDto spell, string total, IReadOnlyList<ManaUnitDto> units,
        IReadOnlyList<IReadOnlyList<string>> costs, (string Unit, string Pays)[] proposal) =>
        P(me, "ChooseManaCommand") with
        {
            ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"],
            ManaPayment = new ManaPaymentViewDto(null, spell.InstanceId, spell.Name, total, "{0}", AutoPayAvailable: true,
                Units: units, Proposal: new PaymentPlanDto([], proposal.Select(p => new UnitAssignmentDto(p.Unit, p.Pays)).ToList()))
            {
                FloatingChoice = new FloatingManaChoiceDto(units.Select(u => u.Key).ToList(), costs),
            },
        };

    /// <summary>Scenes captured after an answer the session refuses: scene name, the answer, the reason.</summary>
    public static Dictionary<string, (GameCommand Command, string Reason)> Refusals { get; } = new();

    /// <summary>Scenes captured just after an event arrives: the state after it and the event.</summary>
    public static Dictionary<string, (GameStateDto After, EventDto Event)> Cues { get; } = new();

    private static EventDto Event(string type, object payload) =>
        new(Guid.NewGuid(), type, DateTime.UtcNow, System.Text.Json.JsonSerializer.SerializeToElement(payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), 1000);

    /// <summary>Scenes captured after a click on a card (its key), e.g. to open the cast sheet.</summary>
    public static Dictionary<string, Guid> Clicks { get; } = new();

    /// <summary>Scenes captured after "Show board" on another player's short plate (the player's id, #190).</summary>
    public static Dictionary<string, Guid> Shows { get; } = new();

    /// <summary>Scenes captured with the pointer over a card or stack object (its key).</summary>
    public static Dictionary<string, Guid> Hovers { get; } = new();

    /// <summary>Scenes that hover the nth card of the open modal (#149): its large preview shows beside it.</summary>
    public static Dictionary<string, int> ModalHovers { get; } = new();

    /// <summary>Scenes played in a format other than Modern (#183), by its id.</summary>
    public static Dictionary<string, string> Formats { get; } = new();

    /// <summary>Events seeded before a scene's prompt (the log the mockup shows at that moment).</summary>
    public static Dictionary<string, IReadOnlyList<EventDto>> Logs { get; } = new();

    private static long _seq = 100;

    private static IReadOnlyList<EventDto> Events(params (string Type, object Payload)[] events) =>
        events.Select(e => new EventDto(Guid.NewGuid(), e.Type, DateTime.UtcNow, System.Text.Json.JsonSerializer.SerializeToElement(e.Payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), ++_seq)).ToList();

    public static IEnumerable<(string, GameStateDto, PromptDto)> Scenes(Guid me, Guid bot, bool forScenario = false) =>
        Boards(me, bot, forScenario).Select(s => Placed(s.Item1, s.Item2, s.Item3));

    // The engine says where every card is (#4398: Zone and OwnerId, on the state and on a prompt's
    // candidates), so the scripted boards do too.
    private static (string, GameStateDto, PromptDto) Placed(string name, GameStateDto state, PromptDto prompt)
    {
        static ZoneDto In(ZoneDto zone, string where, Guid owner) => Z(zone.Cards.Select(c => c with { Zone = where, OwnerId = owner }));
        var players = state.Players.Select(p => p with
        {
            Hand = In(p.Hand, "Hand", p.Id), Battlefield = In(p.Battlefield, "Battlefield", p.Id),
            Graveyard = In(p.Graveyard, "Graveyard", p.Id), Exile = In(p.Exile, "Exile", p.Id),
            Command = p.Command is { } command ? In(command, "Command", p.Id) : null,
        }).ToList();
        var placed = players.SelectMany(p => p.Hand.Cards.Concat(p.Battlefield.Cards).Concat(p.Graveyard.Cards).Concat(p.Exile.Cards)
                .Concat(p.Command?.Cards ?? []))
            .Where(c => c.InstanceId != Guid.Empty).DistinctBy(c => c.InstanceId).ToDictionary(c => c.InstanceId);
        var candidates = prompt.Candidates?.Select(c => placed.TryGetValue(c.InstanceId, out var at) ? c with { Zone = at.Zone, OwnerId = at.OwnerId } : c).ToList();
        return (name, state with { Players = players }, prompt with { Candidates = candidates });
    }

    private static IEnumerable<(string, GameStateDto, PromptDto)> Boards(Guid me, Guid bot, bool forScenario)
    {
        // A mid-game board: Prowess (you) against Burn (the bot).
        var swiftspear = C("Monastery Swiftspear", "{R}", ["Creature"], 1, 2);
        var drc = C("Dragon's Rage Channeler", "{R}", ["Creature"], 1, 1);
        var slickshot = C("Slickshot Show-Off", "{1}{R}", ["Creature"], 1, 2, counters: new() { ["+1/+1"] = 1 });
        var myLands = new[]
        {
            Land("Mountain", "R"), Land("Mountain", "R"), Land("Steam Vents", "UR", tapped: true), Land("Spirebluff Canal", "UR"),
        };
        var bolt = C("Lightning Bolt", "{R}", ["Instant"]);
        var hand = new[]
        {
            bolt, C("Expressive Iteration", "{U}{R}", ["Sorcery"]), C("Mishra's Bauble", "{0}", ["Artifact"]),
            C("Lava Dart", "{R}", ["Instant"]), Land("Mountain", "R"),
        };
        var guide = C("Goblin Guide", "{R}", ["Creature"], 2, 2);
        var eidolon = C("Eidolon of the Great Revel", "{R}{R}", ["Enchantment", "Creature"], 2, 2);
        var shownLands = new[] { Land("Mountain", "R", true), Land("Mountain", "R"), Land("Sacred Foundry", "RW"), Land("Inspiring Vantage", "RW", true) };
        var library = Hiddens(41);

        GameStateDto State(IEnumerable<CardSnapshotDto>? myHand = null, IEnumerable<CardSnapshotDto>? myField = null,
            IEnumerable<CardSnapshotDto>? shownField = null, IReadOnlyList<StackObjectDto>? stack = null, int shownHand = 4,
            IEnumerable<CardSnapshotDto>? myGrave = null, IEnumerable<CardSnapshotDto>? shownHandCards = null,
            IEnumerable<CardSnapshotDto>? shownGrave = null, IEnumerable<CardSnapshotDto>? myExile = null,
            IEnumerable<CardSnapshotDto>? shownExile = null) =>
            new(Game, 6, "PreCombatMain", me,
                [
                    new PlayerDto(bot, "Bot — Burn", 14, false, ManaPoolDto.Empty, shownHandCards != null ? Z(shownHandCards) : Hiddens(shownHand),
                        Z(shownField ?? [guide, eidolon, .. shownLands]), Z(shownGrave ?? [C("Lightning Bolt", "{R}", ["Instant"]), C("Rift Bolt", "{2}{R}", ["Sorcery"])]),
                        Hiddens(44), Z(shownExile ?? [])),
                    new PlayerDto(me, "You", 17, false, ManaPoolDto.Empty with { Red = 1 }, Z(myHand ?? hand),
                        Z(myField ?? [swiftspear, drc, slickshot, .. myLands]), Z(myGrave ?? [C("Consider", "{U}", ["Instant"])]), library,
                        Z(myExile ?? [])),
                ],
                stack ?? [], me, Seq: 100);

        var board = State();

        // Modal pattern 2: scry and surveil.
        yield return ("30-modal-piles-scry", board, P(me, "ChooseScryCommand") with
        {
            ScryView = [C("Lightning Bolt", "{R}", ["Instant"]), C("Mountain", "", ["Land"]), C("Fiery Impulse", "{R}", ["Instant"])],
        });
        yield return ("31-modal-piles-surveil", board, P(me, "ChooseSurveilCommand") with
        {
            SurveilView = [C("Manamorphose", "{1}{R/G}", ["Instant"]), C("Mountain", "", ["Land"])],
        });

        // Modal pattern 3: trigger order and modes.
        yield return ("32-modal-list-order-triggers", board, P(me, "OrderTriggersCommand") with
        {
            TriggerOptions =
            [
                new TriggerOptionDto(Guid.NewGuid(), swiftspear.InstanceId, "Monastery Swiftspear", "Prowess: gets +1/+1 until end of turn."),
                new TriggerOptionDto(Guid.NewGuid(), drc.InstanceId, "Dragon's Rage Channeler", "Surveil 1."),
                new TriggerOptionDto(Guid.NewGuid(), slickshot.InstanceId, "Slickshot Show-Off", "Gets +2/+0 until end of turn."),
            ],
        });
        yield return ("33-modal-list-modes", board, P(me, "ChooseModeCommand") with
        {
            ModeOptions =
            [
                new ModeOptionDto(0, "Return target creature card from your graveyard to your hand."),
                new ModeOptionDto(1, "Target player discards a card."),
                new ModeOptionDto(2, "Destroy target artifact."),
                new ModeOptionDto(3, "Kolaghan's Command deals 2 damage to any target."),
            ],
        });
        // A mode with no legal target (CR 700.2): shown disabled, with the engine's reason.
        yield return ("33d-modal-list-mode-unavailable", board, P(me, "ChooseModeCommand") with
        {
            ModeOptions =
            [
                new ModeOptionDto(0, "Counter target spell with mana value less than or equal to the number of cards in its controller's graveyard.", false, "No legal target: target spell."),
                new ModeOptionDto(1, "Destroy target creature with mana value less than or equal to the number of cards in its controller's graveyard."),
                new ModeOptionDto(2, "Add {C}{C}, then {R} more."),
            ],
        });
        // Several modes (CR 700.2): one ChoiceCommand prompt whose options are the modes.
        PromptDto Modes(string[] texts, int min, int max)
        {
            var opts = texts.Select(t => new ChoiceOptionDto(Guid.NewGuid(), "Mode", t)).ToList();
            return P(me, "ChoiceCommand") with
            {
                Label = "Choose modes",
                ChoiceView = new ChoiceViewDto("PickN", min, max),
                ChoiceOptions = opts,
                ModeOptions = texts.Select((t, i) => new ModeOptionDto(i, t)).ToList(),
                MinModes = min,
                MaxModes = max,
            };
        }
        yield return ("33b-modal-list-choose-two", board, Modes(
        [
            "Prevent all damage target instant or sorcery spell would deal this turn.",
            "Target player sacrifices an enchantment of their choice.",
            "Put a +1/+1 counter on target creature.",
            "Target creature you control fights target creature you don't control.",
        ], 2, 2));
        yield return ("33c-modal-list-one-or-both", board, Modes(
            ["Tap target creature.", "Target creature gets -2/-4 until end of turn."], 1, 2));
        var options = new[] { "Bot", "You" }.Select(n => new ChoiceOptionDto(Guid.NewGuid(), "Player", n)).ToList();
        yield return ("34-modal-list-choice", board, P(me, "ChoiceCommand") with
        {
            Label = "Choose a player",
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = options,
        });

        // The zone fan (#166): library search with no window, in true library order. A 44-card
        // library with a few choosable cards (they rise and glow, the rest dim), the same library with
        // every card choosable (nothing rises or dims), and a search that finds nothing.
        var searchNames = new[] { "Lightning Bolt", "Lava Dart", "Consider", "Expressive Iteration", "Mishra's Bauble", "Fiery Impulse", "Manamorphose", "Opt",
            "Shock", "Burst Lightning", "Chain Lightning", "Rift Bolt", "Skewer the Critics", "Light Up the Stage", "Unholy Heat", "Fireblast", "Sleight of Hand" };
        List<CardSnapshotDto> Deck(int cards) => Enumerable.Range(0, cards).Select(i => i % 9 == 1 ? Land("Mountain", "R")
            : i % 9 == 5 ? Land("Steam Vents", "UR")
            : i % 7 == 3 ? C("Monastery Swiftspear", "{R}", ["Creature"], 1, 2)
            : C(searchNames[i % searchNames.Length], "{R}", ["Instant"])).ToList();
        PromptDto Search(string label, List<CardSnapshotDto> library, Func<CardSnapshotDto, bool> eligible) => P(me, "ChooseLibraryPickCommand") with
        {
            Label = label,
            Candidates = library.Where(eligible).ToList(),
            SearchedLibraryOf = me,
            LibraryView = library,
        };
        bool IsIslandOrMountain(CardSnapshotDto c) => c.Name is "Mountain" or "Steam Vents";
        // Searched while a fetch land's ability resolves (#115): the header says so, the usual way in.
        Logs["35-fan-search-narrow"] = Events(
            ("StackObjectAddedEvent", new
            {
                stackId = Guid.NewGuid(), controllerId = me, kind = "ActivatedAbility",
                description = "Scalding Tarn: Search your library for an Island or Mountain card, put it onto the battlefield, then shuffle.",
            }),
            ("AllPlayersPassedEvent", new { }));
        ModalHovers["35-fan-search-narrow"] = 19;
        yield return ("35-fan-search-narrow", board, Search("Search for a Mountain or Island card", Deck(44), IsIslandOrMountain));
        ModalHovers["35b-fan-search-any-card"] = 22;
        // The first card (selected when staged) has a long name: the Take button grows with it.
        yield return ("35b-fan-search-any-card", board, Search("Search for a card", [C("Agatha's Soul Cauldron", "{2}", ["Artifact"]), .. Deck(43)], _ => true));
        ModalHovers["35d-fan-search-nothing"] = 12;
        yield return ("35d-fan-search-nothing", board, Search("Search for a creature card with mana value 6 or greater", Deck(44), _ => false));
        // 60 cards with the magnifier at the arc's end, and a library of three.
        ModalHovers["35e-fan-search-sixty-cards-end"] = 59;
        yield return ("35e-fan-search-sixty-cards-end", board, Search("Search for a Mountain or Island card", Deck(60), IsIslandOrMountain));
        // A creature spell still on the stack behind the fan (#30): nothing of it floats over the fan.
        var mycospawn = new StackObjectDto(Guid.NewGuid(), "Spell", me, "Sowing Mycospawn");
        yield return ("35f-fan-search-three-cards", State(stack: [mycospawn]) with { PriorityPlayerId = null },
            Search("Search for a land card", Deck(3), c => c.Types.Contains("Land")));
        var botsMycospawn = new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Sowing Mycospawn");
        yield return ("35c-creature-spell-on-stack", State(stack: [botsMycospawn]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [hand[3].InstanceId], []),
        });
        var revealed = new[] { C("Lightning Bolt", "{R}", ["Instant"]), Land("Mountain", "R"), C("Monastery Swiftspear", "{R}", ["Creature"], 1, 2) };
        // Revealed hand cards (CR 701.20, #33): the engine sends a card the viewer may see in full,
        // in its hand position (Majik-Gaming-LLC/majik#3637); the rest stay backs. Only the state decides.
        var shownKnown = new[] { C("Searing Blaze", "{R}{R}", ["Instant"]), C("Skewer the Critics", "{2}{R}", ["Sorcery"]),
            C("Boros Charm", "{R}{W}", ["Instant"]), C("Lightning Helix", "{R}{W}", ["Instant"]), Land("Sacred Foundry", "RW") };
        yield return ("36b-opp-hand-one-revealed", State(shownHandCards: [Hidden(), Hidden(), shownKnown[0], Hidden(), Hidden()]), P(me, "PassPriorityCommand"));
        yield return ("36c-opp-hand-all-revealed", State(shownHandCards: shownKnown), P(me, "PassPriorityCommand"));
        // #164: a reveal or look waits on screen for OK (Enter, Space, Esc); it never closes on a timer.
        // The hand reveal is one event per card (CR 701.20); the look is yours alone (Mishra's Bauble).
        Logs["36g-reveal-hand-notice"] = Events(shownKnown.Select(c =>
            ("CardRevealedEvent", (object)new { cardId = c.InstanceId, cardName = c.Name, playerId = bot, from = "Hand", reason = "Thoughtseize" })).ToArray());
        yield return ("36g-reveal-hand-notice", State(shownHand: 5), P(me, "PassPriorityCommand"));
        Logs["36h-look-library-notice"] = Events(
            ("CardRevealedEvent", new { cardId = Guid.NewGuid(), cardName = "Lightning Bolt", playerId = me, from = "Library", reason = "Mishra's Bauble", viewerIds = new[] { me } }));
        yield return ("36h-look-library-notice", board, P(me, "PassPriorityCommand"));
        yield return ("36d-opp-hand-reveal-ended", State(shownHand: 5), P(me, "PassPriorityCommand"));
        yield return ("36-modal-row-reveal", board, P(me, "ChooseFromRevealedCommand") with
        {
            RevealView = new RevealView(revealed, new HashSet<Guid> { revealed[0].InstanceId, revealed[2].InstanceId }, true, "Put a revealed card into your hand"),
        });
        yield return ("37-modal-row-bottom", board, P(me, "ChooseCardsToBottomCommand") with { BottomCount = 2 });

        // Modal pattern 2 again: split into piles (Fact or Fiction style).
        var pile = new[] { C("Lightning Bolt", "{R}", ["Instant"]), Land("Mountain", "R"), C("Consider", "{U}", ["Instant"]), C("Lava Dart", "{R}", ["Instant"]), Land("Steam Vents", "UR") };
        yield return ("38-modal-piles-split", board, P(me, "ChoiceCommand") with
        {
            Label = "Separate these cards into two piles",
            ChoiceView = new ChoiceViewDto("SplitIntoPiles", 0, pile.Length),
            ChoiceOptions = pile.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToList(),
            Candidates = pile,
        });

        // #149: the large preview beside the hovered card in every card-picking modal.
        ModalHovers["30b-modal-piles-scry-preview"] = 1;
        yield return ("30b-modal-piles-scry-preview", board, P(me, "ChooseScryCommand") with
        {
            ScryView = [C("Lightning Bolt", "{R}", ["Instant"]), C("Mountain", "", ["Land"]), C("Fiery Impulse", "{R}", ["Instant"])],
        });
        ModalHovers["31b-modal-piles-surveil-preview"] = 0;
        yield return ("31b-modal-piles-surveil-preview", board, P(me, "ChooseSurveilCommand") with
        {
            SurveilView = [C("Manamorphose", "{1}{R/G}", ["Instant"]), C("Mountain", "", ["Land"])],
        });
        ModalHovers["36e-modal-row-reveal-preview"] = 2;
        yield return ("36e-modal-row-reveal-preview", board, P(me, "ChooseFromRevealedCommand") with
        {
            RevealView = new RevealView(revealed, new HashSet<Guid> { revealed[0].InstanceId, revealed[2].InstanceId }, true, "Put a revealed card into your hand"),
        });
        ModalHovers["38b-modal-piles-split-preview"] = 3;
        yield return ("38b-modal-piles-split-preview", board, P(me, "ChoiceCommand") with
        {
            Label = "Separate these cards into two piles",
            ChoiceView = new ChoiceViewDto("SplitIntoPiles", 0, pile.Length),
            ChoiceOptions = pile.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToList(),
            Candidates = pile,
        });

        // Number entry.
        yield return ("39-number-x", board, P(me, "ChooseXCommand") with { MinX = 0, MaxX = 3 });
        // X paid in life (Toxic Deluge, CR 119.4): the engine gives no bound; the words say life.
        var deluge = new StackObjectDto(Guid.NewGuid(), "Spell", me, "Toxic Deluge") { Targets = [], IsBeingCast = true };
        yield return ("39b-number-x-life", State(stack: [deluge]) with { PriorityPlayerId = null },
            P(me, "ChooseXCommand") with { MinX = 0, ExpectedKinds = ["ChooseXCommand", "CancelCastCommand"] });
        var chooseName = P(me, nameof(ChooseCardNameCommand)) with
        {
            CardNameView = new CardNameViewDto("Meddling Mage: choose a nonland card name",
                ["Eidolon of the Great Revel", "Goblin Guide", "Lightning Bolt"], true, "Meddling Mage"),
        };
        yield return ("40-name-1-seen", board, chooseName);
        // The names on the permanents afterwards, long ones side by side: the audit keeps them apart.
        CardSnapshotDto Choosing(CardSnapshotDto card, string chosen) => card with { ChosenCardName = chosen };
        yield return ("40-name-5-chosen", State(myField:
        [
            Choosing(swiftspear, "Asmoranomardicadaistinaculdacar"), Choosing(drc, "Eidolon of the Great Revel"),
            Choosing(slickshot, "Sorcerous Spyglass"), Choosing(C("Pithing Needle", "{1}", ["Artifact"]), "Lightning Bolt"),
            Choosing(C("Sorcerous Spyglass", "{2}", ["Artifact"]), "Expressive Iteration"), .. myLands,
        ]), P(me, "PassPriorityCommand"));
        if (forScenario)
            yield return ("card-name-unseen", board, chooseName with
            {
                CardNameView = chooseName.CardNameView! with { Suggested = [] },
            });
        else
        {
            yield return ("40-name-2-results", board, chooseName);
            yield return ("40-name-3-refused-land", board, chooseName);
            yield return ("40-name-4-no-hit", board, chooseName);
        }

        yield return ("40-number-damage-division", board, P(me, "ChooseDamageDivisionCommand") with
        {
            DamageDivisionView = new DamageDivisionViewDto("Arc Lightning", 3,
                [new DamageDivisionTargetDto(guide.InstanceId, "Goblin Guide"), new DamageDivisionTargetDto(eidolon.InstanceId, "Eidolon of the Great Revel"), new DamageDivisionTargetDto(bot, "Bot")]),
        });
        if (forScenario)
            yield return ("combat-damage-many-recipients", board, P(me, "ChooseDamageDivisionCommand") with
            {
                Label = "Revise Craw Wurm's 120000 combat damage. The previous division assigned too little to a blocker.",
                DamageDivisionView = new DamageDivisionViewDto("Craw Wurm", 120000, Enumerable.Range(1, 12)
                    .Select(i => new DamageDivisionTargetDto(Guid.NewGuid(), $"Blocker {i}", SuggestedAmount: i == 1 ? 120000 : 0))
                    .ToArray(), Combat: true, MinimumPerTarget: 0),
            });

        // Question from a choice prompt.
        yield return ("41-question-choice", board, P(me, "ChoiceCommand") with
        {
            Label = "Pay {2} for Eidolon of the Great Revel?",
            ChoiceView = new ChoiceViewDto("YesNo", 0, 0),
        });
        // A back-face land that asks for life (CR 614.1c, engine #3643): a plain yes/no.
        yield return ("41b-question-pay-life-land", board, P(me, "ChooseYesNoCommand") with
        {
            YesNoView = new YesNoViewDto("Pay 3 life for Soporific Springs to enter untapped?", "Pay 3 life", "Enter tapped", "Sink into Stupor"),
        });
        // #115: a "you may" while your ability resolves (Grist's −2, the owner's game): its own
        // answers, and the modal says the ability is resolving, so "no" never reads as Cancel.
        Logs["41c-question-resolving"] = Events(
            ("StackObjectAddedEvent", new
            {
                stackId = Guid.NewGuid(), controllerId = me, kind = "ActivatedAbility",
                description = "Grist, the Hunger Tide: You may sacrifice a creature. When you do, destroy target creature or planeswalker.",
            }),
            ("AllPlayersPassedEvent", new { }));
        // As the engine asks it: a yes / no choice with no card name.
        yield return ("41c-question-resolving", board, P(me, "ChoiceCommand") with
        {
            Label = "Sacrifice a creature? When you do, destroy target creature or planeswalker (Grist, the Hunger Tide)",
            ChoiceView = new ChoiceViewDto("YesNo", 0, 0),
        });

        // Targets while your spell is being cast (CR 601.2a): it is the top stack entry, marked
        // "Casting...", and the arrow runs from it to the hovered target.
        var onStack = new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lightning Bolt") { Targets = [], IsBeingCast = true };
        var targeting = State(myHand: hand.Skip(1), stack: [onStack]) with { PriorityPlayerId = null };
        yield return ("42-choose-target-with-stack", targeting, P(me, "ChooseTargetsCommand") with
        {
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear, drc, slickshot],
            PlayerCandidates = [new PlayerCandidateDto(bot, "Bot", 14), new PlayerCandidateDto(me, "You", 17)],
        });

        // The same, with the cast cancellable (CR 601.2): Esc takes it back.
        yield return ("42c-choose-target-cancel", targeting, P(me, "ChooseTargetsCommand") with
        {
            ExpectedKinds = ["ChooseTargetsCommand", "CancelCastCommand"],
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear, drc, slickshot],
            PlayerCandidates = [new PlayerCandidateDto(bot, "Bot", 14), new PlayerCandidateDto(me, "You", 17)],
        });
        // A cast the engine took back (CR 734.1): the same priority prompt again, with the reason.
        yield return ("42d-cast-taken-back", board, P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [hand[0].InstanceId], []),
            Notice = $"Cannot cast {bolt.InstanceId}: target request 'any target' needs 1 legal target(s); there are 0 (CR 601.2c).",
        });

        // A modal double-faced card (CR 712, engine #3643): its front face as a spell, or its back
        // face as a land (option kind BackFace); the sheet lists both with the engine's labels.
        var sink = C("Sink into Stupor", "{1}{U}{U}", ["Instant"]);
        yield return ("42i-cast-options-back-face", State(myHand: [sink, .. hand.Skip(1)]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [sink.InstanceId], [],
            [
                new CastOptionDto("normal", sink.InstanceId, "Hand", "Normal", "{1}{U}{U}", "Cast Sink into Stupor"),
                new CastOptionDto("back-face", sink.InstanceId, "Hand", "BackFace", "", "Play Soporific Springs (land)"),
            ]),
        });

        // Cast options (CR 601.2b, engine 66cabd6f): the engine lists every way to cast a card now.
        // Force of Negation: its printed cost or exiling a blue card from hand (clicking it asks which).
        var force = C("Force of Negation", "{1}{U}{U}", ["Instant"]);
        var opt = C("Opt", "{U}", ["Instant"]);
        yield return ("42e-cast-options-pitch", State(myHand: [force, opt, .. hand.Skip(1)]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [force.InstanceId, opt.InstanceId], [],
            [
                new CastOptionDto("normal", force.InstanceId, "Hand", "Normal", "{1}{U}{U}", "Cast Force of Negation"),
                new CastOptionDto("pitch:" + opt.InstanceId, force.InstanceId, "Hand", "Pitch", "{0}", "Exile Opt from your hand rather than pay Force of Negation's mana cost"),
                new CastOptionDto("normal", opt.InstanceId, "Hand", "Normal", "{U}", "Cast Opt"),
            ]),
        });
        // Flashback (CR 702.34): Lava Dart in your graveyard; the pile glows with a count.
        var dart = C("Lava Dart", "{R}", ["Instant"]);
        var flashbackGrave = new[] { C("Consider", "{U}", ["Instant"]), dart };
        yield return ("42f-flashback-from-graveyard", State(myHand: hand.Skip(1).Take(2), myGrave: flashbackGrave), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [dart.InstanceId], [],
                [new CastOptionDto("flashback", dart.InstanceId, "Graveyard", "Flashback", "{0}", "Flashback — Sacrifice a Mountain", SpendsOtherPermanents: true)]),
        });
        // The flashback cast at its target: Lava Dart is on the stack (from the graveyard); Esc takes it back.
        var dartCast = new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lava Dart") { Targets = [], IsBeingCast = true, SourceCardId = dart.InstanceId };
        yield return ("42g-flashback-cancel", State(myHand: hand.Skip(1).Take(2), myGrave: flashbackGrave.Take(1), stack: [dartCast]) with { PriorityPlayerId = null },
            P(me, "ChooseTargetsCommand") with
            {
                ExpectedKinds = ["ChooseTargetsCommand", "CancelCastCommand"],
                Label = "any target",
                Candidates = [guide, eidolon, swiftspear, drc, slickshot],
                PlayerCandidates = [new PlayerCandidateDto(bot, "Bot", 14), new PlayerCandidateDto(me, "You", 17)],
            });
        // Priority comes back to you after you cast (CR 117.3c): with something castable the
        // client stops on "Resolve" (respond to your own spell, or let it resolve).
        var yourBolt = new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lightning Bolt", [new TargetRefDto(guide.InstanceId, "Card")]) { SourceCardId = bolt.InstanceId };
        yield return ("42h-own-spell-on-stack", State(myHand: hand.Skip(1), stack: [yourBolt]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [hand[3].InstanceId], []),
        });

        // A refused target answer: the engine's reason shows by the action, the pick stays.
        var outOfPool = Guid.NewGuid();
        Refusals["44-choose-target-refused"] = (Majik.Client.Presentation.Match.Intents.Targets([outOfPool]),
            $"ChooseTargetsCommand selected instance {outOfPool}, which is not in the offered candidate pool (CR 601.2c).");
        yield return ("44-choose-target-refused", targeting, P(me, "ChooseTargetsCommand") with
        {
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear, drc, slickshot],
            PlayerCandidates = [new PlayerCandidateDto(bot, "Bot", 14), new PlayerCandidateDto(me, "You", 17)],
        });

        // Objects on the stack with chosen targets, while the bot holds priority: the top
        // object's arrow always shows (CR 601.2c); a hidden target gets none.
        var targetedStack = State(stack:
        [
            new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", bot, "Goblin Guide trigger", [new TargetRefDto(Guid.Empty, "Card")]),
            new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lava Dart", [new TargetRefDto(bot, "Player")]),
            new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(swiftspear.InstanceId, "Card")]),
        ]) with { PriorityPlayerId = bot };
        yield return ("45-stack-targets-bot-deciding", targetedStack, new PromptDto(Game, bot, ["PassPriorityCommand"]));
        // The bot's Lightning Bolt aimed at you: the arrow stops at your life sphere, clear of your name.
        var boltAtYou = State(stack: [new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(me, "Player")])]);
        yield return ("45b-stack-targets-you", boltAtYou, P(me, "PassPriorityCommand"));
        // #148: one scene per kind of target a stack entry can point at. Each arrow starts at its stack
        // entry and ends on the exact target (audit rule arrow-on-target).
        yield return ("45c-stack-target-opponent-player", State(stack: [new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lava Dart", [new TargetRefDto(bot, "Player")])]), P(me, "PassPriorityCommand"));
        yield return ("45d-stack-target-opponent-creature", State(stack: [new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lightning Bolt", [new TargetRefDto(guide.InstanceId, "Card")])]), P(me, "PassPriorityCommand"));
        yield return ("45e-stack-target-opponent-land", State(stack: [new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lightning Bolt", [new TargetRefDto(shownLands[0].InstanceId, "Card")])]), P(me, "PassPriorityCommand"));
        yield return ("45f-stack-target-your-land", State(stack: [new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(myLands[3].InstanceId, "Card")])]), P(me, "PassPriorityCommand"));
        var pileCard = C("Lightning Bolt", "{R}", ["Instant"]);
        yield return ("45g-stack-target-card-in-pile", State(stack: [new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(pileCard.InstanceId, "Card")])],
            myGrave: [pileCard]), P(me, "PassPriorityCommand"));
        var counterTarget = new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(me, "Player")]);
        yield return ("45h-stack-target-stack-entry", State(stack:
            [counterTarget, new StackObjectDto(Guid.NewGuid(), "Spell", me, "Counterspell", [new TargetRefDto(counterTarget.Id, "StackObject")])]), P(me, "PassPriorityCommand"));
        var shownHeld = C("Searing Blaze", "{R}{R}", ["Instant"]);
        yield return ("45i-stack-target-card-in-opponent-hand", State(shownHandCards: [Hidden(), Hidden(), shownHeld, Hidden(), Hidden()],
            stack: [new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lightning Bolt", [new TargetRefDto(shownHeld.InstanceId, "Card")])]), P(me, "PassPriorityCommand"));
        yield return ("45j-stack-target-hand-edge", State(stack: [new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(slickshot.InstanceId, "Card")])]), P(me, "PassPriorityCommand"));

        // The bot mid-cast: its spell is the top entry with the target chosen so far; nobody
        // holds priority (the engine waits on the bot's target choice).
        var botCasting = State(stack:
        [
            new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(drc.InstanceId, "Card")], IsBeingCast: true),
        ]) with { PriorityPlayerId = null };
        yield return ("47-bot-casting", botCasting, new PromptDto(Game, bot, ["ChooseManaCommand"]));

        // Two firings of the same trigger: two entries with their own ids (engine e3be9ba0).
        var secondFiring = new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", me, "Monastery Swiftspear trigger", []) { SourceCardId = swiftspear.InstanceId };
        var twoTriggers = State(stack:
        [
            new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", me, "Monastery Swiftspear trigger", []) { SourceCardId = swiftspear.InstanceId },
            secondFiring,
            new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lava Dart", [new TargetRefDto(guide.InstanceId, "Card")]),
        ]) with { PriorityPlayerId = me };
        // Hovering the second firing rings its source, Monastery Swiftspear.
        Hovers["48-two-firings-same-trigger"] = secondFiring.Id;
        yield return ("48-two-firings-same-trigger", twoTriggers, P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [hand[0].InstanceId], []),
        });

        // #77: the floating preview of the longest rules text in the owner's decks (Grist, a
        // planeswalker), beside the hovered card, whole and never cut.
        var grist = C("Grist, the Hunger Tide", "{1}{B}{G}", ["Legendary", "Planeswalker"], counters: new() { ["Loyalty"] = 3 });
        Hovers["48b-preview-longest-rules-text"] = grist.InstanceId;
        yield return ("48b-preview-longest-rules-text", State(myField: [swiftspear, drc, grist, .. myLands]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [hand[0].InstanceId], []),
        });

        // A sacrifice cost (Arcbound Ravager, "Sacrifice an artifact": CR 602.2b, 118.3): which artifact.
        var artifacts = new[] { C("Mishra's Bauble", "{0}", ["Artifact"]), C("Frogmite", "{4}", ["Artifact", "Creature"], 2, 2), C("Springleaf Drum", "{1}", ["Artifact"]) };
        yield return ("46b-modal-row-sacrifice-cost", board, P(me, "ChoiceCommand") with
        {
            Label = "Sacrifice an artifact",
            ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
            ChoiceOptions = artifacts.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToList(),
            Candidates = artifacts,
        });

        // A choice among cards (ChoiceCommand over card ids) shows as a card row.
        var pickTwo = new[] { C("Lightning Bolt", "{R}", ["Instant"]), C("Lava Dart", "{R}", ["Instant"]), C("Consider", "{U}", ["Instant"]), Land("Mountain", "R") };
        yield return ("46-modal-row-card-choice", board, P(me, "ChoiceCommand") with
        {
            Label = "Choose up to two cards to exile",
            ChoiceView = new ChoiceViewDto("PickN", 0, 2),
            ChoiceOptions = pickTwo.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToList(),
            Candidates = pickTwo,
        });

        if (forScenario)
        {
            var islands = new[] { Land("Island", "U"), Land("Island", "U") };
            foreach (var kind in new[] { "Order", "OrderedPickN", "ScryPartition", "SurveilPartition" })
                yield return ($"driver-choice-{kind}", board, P(me, "ChoiceCommand") with
                {
                    ChoiceView = new ChoiceViewDto(kind, islands.Length, islands.Length),
                    ChoiceOptions = islands.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToArray(),
                    Candidates = islands,
                });
            yield return ("driver-choice-number", board, P(me, "ChoiceCommand") with
            {
                Label = "Choose a number",
                ChoiceView = new ChoiceViewDto("PickOne", 1, 1),
                ChoiceOptions = new[] { "1", "2" }.Select(n => new ChoiceOptionDto(Guid.NewGuid(), "Value", n)).ToArray(),
            });
        }

        // Face-down permanents (CR 708): the bot's is a masked 2/2; yours carries the real card (CR 708.6).
        var theirFaceDown = C("Face-down permanent", "", ["Creature"], 2, 2) with { IsFaceDown = true };
        var yourFaceDown = C("Face-down permanent", "", ["Creature"], 2, 2) with
        {
            IsFaceDown = true,
            FaceDownCard = C("Gurmag Angler", "{6}{B}", ["Creature"], 5, 5),
        };
        var faceDown = State(myField: [swiftspear, yourFaceDown, .. myLands], shownField: [guide, theirFaceDown, .. shownLands]);
        var castable = new LegalActionsDto([], [hand[0].InstanceId], []);
        if (forScenario)
            yield return ("turn-face-up", faceDown, P(me, "PassPriorityCommand") with
            {
                LegalActions = new LegalActionsDto([], [], [], TurnFaceUpOptions:
                    [new TurnFaceUpOptionDto("a/1/f0", yourFaceDown.InstanceId, "Turn face up", "{6}{B}")]),
            });
        yield return ("49a-face-down-yours", faceDown, P(me, "PassPriorityCommand") with { LegalActions = castable });
        Hovers["49a-face-down-yours"] = yourFaceDown.InstanceId;
        yield return ("49b-face-down-theirs", faceDown, P(me, "PassPriorityCommand") with { LegalActions = castable });
        Hovers["49b-face-down-theirs"] = theirFaceDown.InstanceId;

        // Event cues (shoot with --freeze-cues to hold each at its peak).
        var counteredBolt = new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(swiftspear.InstanceId, "Card")]);
        var beforeCounter = State(stack: [counteredBolt]) with { PriorityPlayerId = me };
        var castOne = new LegalActionsDto([], [hand[0].InstanceId], []);
        yield return ("51-cue-countered-flash", beforeCounter, P(me, "PassPriorityCommand") with { LegalActions = castOne });
        Cues["51-cue-countered-flash"] = (State() with { PriorityPlayerId = me }, Event("SpellCounteredEvent",
            new { stackId = counteredBolt.Id, cardName = "Lightning Bolt", controllerId = bot, reason = "AllTargetsIllegal" }));
        yield return ("52-cue-trigger-pulse", board, P(me, "PassPriorityCommand") with { LegalActions = castOne });
        Cues["52-cue-trigger-pulse"] = (board, Event("TriggeredAbilityTriggeredEvent",
            new { sourceId = swiftspear.InstanceId, sourceName = "Monastery Swiftspear", controllerId = me }));
        yield return ("53-cue-casting-glow", targeting, P(me, "ChooseTargetsCommand") with
        {
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear],
            PlayerCandidates = [new PlayerCandidateDto(bot, "Bot", 14), new PlayerCandidateDto(me, "You", 17)],
        });

        // Manual mana payment (auto-pay off) with cancel.
        yield return ("43-pay-mana", targeting, P(me, "ChooseManaCommand") with { ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"] });
        // With the engine's payment view (CR 601.2g-h): what it pays for, the cost left, the entry lit.
        yield return ("43b-pay-mana-context", targeting, P(me, "ChooseManaCommand") with
        {
            ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"],
            ManaPayment = new ManaPaymentViewDto(onStack.Id, Guid.NewGuid(), "Lightning Bolt", "{1}{R}", "{R}", AutoPayAvailable: true),
        });

        // Stress: 35 permanents in play, 15 cards in hand, three objects on the stack.
        var names = new[] { "Monastery Swiftspear", "Dragon's Rage Channeler", "Slickshot Show-Off", "Goblin Guide", "Eidolon of the Great Revel", "Mishra's Bauble" };
        var myBig = Enumerable.Range(0, 12).Select(i => C(names[i % 3], "{R}", ["Creature"], 1 + i % 3, 2, tapped: i % 4 == 1))
            .Concat(Enumerable.Range(0, 9).Select(i => Land(i % 3 == 0 ? "Steam Vents" : "Mountain", "R", tapped: i % 2 == 0))).ToList();
        var shownBig = Enumerable.Range(0, 8).Select(i => C(names[3 + i % 2], "{R}", ["Creature"], 2, 2, tapped: i % 3 == 0))
            .Concat(Enumerable.Range(0, 6).Select(i => Land(i % 2 == 0 ? "Sacred Foundry" : "Mountain", "RW", tapped: i < 3))).ToList();
        var bigHand = Enumerable.Range(0, 15).Select(i => i % 5 == 4 ? Land("Mountain", "R") : C(new[] { "Lightning Bolt", "Lava Dart", "Consider", "Expressive Iteration" }[i % 4], "{R}", ["Instant"])).ToList();
        var stress = State(myHand: bigHand, myField: myBig, shownField: shownBig, shownHand: 7, stack:
        [
            new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt"),
            new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", me, "Monastery Swiftspear trigger"),
            new StackObjectDto(Guid.NewGuid(), "Spell", me, "Lava Dart"),
        ]);
        yield return ("50-stress-35-permanents-15-hand", stress, P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([bigHand[4].InstanceId], bigHand.Where((_, i) => i % 5 != 4).Take(6).Select(c => c.InstanceId).ToList(), []),
        });

        // Real-game regressions (round 3): ten different opponent lands and a full hidden hand (the
        // land row must stop before the card backs and their count); and the bot attacking when
        // nothing can block, with a card previewed (no line across the preview; the hint says
        // what happens next).
        var tenLands = new[] { "Sacred Foundry", "Mountain", "Arid Mesa", "Inspiring Vantage", "Plains", "Sunbaked Canyon",
            "Battlefield Forge", "Rugged Prairie", "Clifftop Retreat", "Sundown Pass" }.Select(n => Land(n, "RW")).ToList();
        yield return ("50b-stress-opp-lands-hidden-hand", State(shownField: tenLands, shownHand: 7), P(me, "PassPriorityCommand"));
        // #34: permanents that are neither creatures nor lands sit in a half row of compact tiles
        // between the land and creature ranks (placement from current types only); identical
        // tokens pile up with a count. Both sides; a tapped tile stays upright, slightly dimmed, with
        // the tap mark (owner decision).
        CardSnapshotDto Clue(bool tapped = false) => C("Clue", "", ["Artifact"], tapped: tapped);
        CardSnapshotDto Treasure(bool tapped = false) => C("Treasure", "", ["Artifact"], tapped: tapped);
        // #324: the same-name original and copies show the token label on upright, turned and compact cards.
        CardSnapshotDto Ornithopter(bool token = false, bool tapped = false) =>
            C("Ornithopter", "{0}", ["Artifact", "Creature"], 0, 2, tapped: tapped) with { IsToken = token };
        CardSnapshotDto TokenClue(bool tapped = false) => Clue(tapped) with { IsToken = true };
        yield return ("55-others-clues", State(
            myField: [Ornithopter(), Ornithopter(token: true), Ornithopter(token: true, tapped: true),
                .. myLands, TokenClue(), TokenClue(), TokenClue(tapped: true), TokenClue(tapped: true)],
            shownField: [guide, eidolon, .. shownLands, TokenClue(), TokenClue()]), P(me, "PassPriorityCommand"));
        var karn = C("Karn, the Great Creator", "{4}", ["Legendary", "Planeswalker"], counters: new() { ["Loyalty"] = 6 });
        // CR 111.4: tokens whose makers state no name, by the engine's names. The name says "Token", so no label does;
        // a named token beside them keeps it.
        CardSnapshotDto Named(string name, string type, bool tapped = false) =>
            C(name, "", type == "Artifact" ? [type] : ["Artifact", type], type == "Artifact" ? null : 3, type == "Artifact" ? null : 3, tapped: tapped) with { IsToken = true };
        var golem = Named("Phyrexian Golem Token", "Creature");
        Hovers["55i-token-names"] = golem.InstanceId;
        yield return ("55i-token-names", State(
            myField: [guide, Named("Ragavan", "Creature"), golem, Named("Phyrexian Golem Token", "Creature", tapped: true), .. myLands,
                Named("Treasure Token", "Artifact"), Named("Treasure Token", "Artifact"), Named("Treasure Token", "Artifact", tapped: true), Named("Treasure Token", "Artifact", tapped: true)],
            shownField: [guide with { InstanceId = Guid.NewGuid() }, .. shownLands, Named("Clue Token", "Artifact"), Named("Food Token", "Artifact")]), P(me, "PassPriorityCommand"));
        var chandra = C("Chandra, Torch of Defiance", "{2}{R}{R}", ["Legendary", "Planeswalker"], counters: new() { ["Loyalty"] = 4 });
        yield return ("55b-others-treasures-enchantment-planeswalker", State(
            myField: [swiftspear, .. myLands, Treasure(), Treasure(), Treasure(tapped: true), C("Leyline of the Void", "{2}{B}{B}", ["Enchantment"]), karn],
            shownField: [guide, .. shownLands, chandra, C("Ensnaring Bridge", "{3}", ["Artifact"], tapped: true), Treasure()]), P(me, "PassPriorityCommand"));
        CardSnapshotDto[] Crowd(bool tapped, CardSnapshotDto walker) =>
        [
            .. tenLands.Select((l, i) => l with { InstanceId = Guid.NewGuid(), Tapped = tapped && i % 3 == 0 }),
            C("Monastery Swiftspear", "{R}", ["Creature"], 1, 2), C("Dragon's Rage Channeler", "{R}", ["Creature"], 1, 1),
            C("Goblin Guide", "{R}", ["Creature"], 2, 2, tapped: tapped), C("Eidolon of the Great Revel", "{R}{R}", ["Enchantment", "Creature"], 2, 2),
            C("Ornithopter", "{0}", ["Artifact", "Creature"], 0, 2), C("Mutavault", "", ["Land", "Creature"], 2, 2),
            walker, Clue(), Clue(), Clue(tapped), C("Leyline of the Void", "{2}{B}{B}", ["Enchantment"]),
            C("Ensnaring Bridge", "{3}", ["Artifact"], tapped: tapped),
        ];
        yield return ("55c-others-crowded", State(myField: Crowd(false, karn), shownField: Crowd(false, chandra), shownHand: 5), P(me, "PassPriorityCommand"));
        yield return ("55d-others-crowded-tapped", State(myField: Crowd(true, karn with { InstanceId = Guid.NewGuid() }),
            shownField: Crowd(true, chandra with { InstanceId = Guid.NewGuid() }), shownHand: 5), P(me, "PassPriorityCommand"));
        // #35: a creature planeswalker (Kaito, Bane of Nightmares, engine #3645) is in the creature
        // rank on his controller's turn with his P/T plaque and loyalty shield, and in the
        // planeswalker spot otherwise (placement from the state's current types only).
        var kaitoId = Guid.NewGuid();
        var kaitoCreature = C("Kaito, Bane of Nightmares", "{2}{U}{B}", ["Legendary", "Planeswalker", "Creature"], 3, 4, counters: new() { ["Loyalty"] = 4 }) with { InstanceId = kaitoId };
        var kaitoWalker = C("Kaito, Bane of Nightmares", "{2}{U}{B}", ["Legendary", "Planeswalker"], counters: new() { ["Loyalty"] = 4 }) with { InstanceId = kaitoId };
        yield return ("55e-creature-planeswalker-your-turn", State(myField: [swiftspear, kaitoCreature, .. myLands, Clue()],
            shownField: [guide, .. shownLands, chandra with { InstanceId = Guid.NewGuid() }]), P(me, "PassPriorityCommand"));
        yield return ("55f-creature-planeswalker-bots-turn", State(myField: [swiftspear, kaitoWalker, .. myLands, Clue()],
            shownField: [guide, .. shownLands, chandra with { InstanceId = Guid.NewGuid() }]) with { ActivePlayerId = bot }, P(me, "PassPriorityCommand"));
        // Via-UI audit (round 8): with no creatures, a land row takes the empty creature row only
        // when no half row or planeswalker sits between or in it (Eldrazi v Affinity, turn 2).
        yield return ("55g-no-creatures-half-row-and-walker", State(myField: [.. myLands, karn with { InstanceId = Guid.NewGuid() }],
            shownField: [.. shownLands, C("Mishra's Bauble", "{0}", ["Artifact"]), C("Tormod's Crypt", "{0}", ["Artifact"], tapped: true)]), P(me, "PassPriorityCommand"));
        // #41: a tagged creature ("Came in this turn") above your half row; the row steps down so the
        // tag never covers a tile's name.
        var fresh = C("Dragon's Rage Channeler", "{R}", ["Creature"], 1, 1, sick: true);
        yield return ("55h-tagged-creature-over-half-row", State(myField: [swiftspear, fresh, .. myLands, C("Mishra's Bauble", "{0}", ["Artifact"]), Clue()])
            with { Phase = "DeclareAttackers" }, P(me, "DeclareAttackersCommand") with { EligibleAttackerIds = [swiftspear.InstanceId] });
        var loneAttacker = guide with { Tapped = true };
        var noBlocks = State(myField: [.. myLands], shownField: [loneAttacker, .. shownLands]) with { ActivePlayerId = bot, Phase = "DeclareBlockers" };
        Hovers["54-no-blockers-bot-attacks"] = myLands[0].InstanceId;
        yield return ("54-no-blockers-bot-attacks", noBlocks, P(me, "DeclareBlockersCommand") with
        {
            AttackerIds = [loneAttacker.InstanceId],
            EligibleBlockerIds = [],
        });

        // Declare blockers on the bot's turn: Goblin Guide and Eidolon attack.
        var attackingGuide = guide with { Tapped = true };
        var attackingEidolon = eidolon with { Tapped = true };
        var blocking = State(shownField: [attackingGuide, attackingEidolon, .. shownLands]) with { ActivePlayerId = bot, Phase = "DeclareBlockers" };
        yield return ("05-declare-blockers", blocking, P(me, "DeclareBlockersCommand") with
        {
            AttackerIds = [attackingGuide.InstanceId, attackingEidolon.InstanceId],
            EligibleBlockerIds = [swiftspear.InstanceId, drc.InstanceId, slickshot.InstanceId],
        });

        // ── Engine 7e1d2709 (#42) ──────────────────────────────────────────
        // Attack a planeswalker (CR 508.1b, engine #3702 DefenderIds): Swiftspear is sent in and waits
        // for its defender; the bot's Chandra glows as a target, the plate too.
        var bigChandra = chandra with { InstanceId = Guid.NewGuid() };
        var walkerAttack = State(shownField: [guide, bigChandra, .. shownLands]) with { Phase = "DeclareAttackers" };
        yield return ("56-attack-planeswalker", walkerAttack, P(me, "DeclareAttackersCommand") with
        {
            EligibleAttackerIds = [swiftspear.InstanceId, slickshot.InstanceId],
            AttackOptions =
            [
                new AttackOptionDto(swiftspear.InstanceId, [bot, bigChandra.InstanceId], false, false),
                new AttackOptionDto(slickshot.InstanceId, [bot, bigChandra.InstanceId], false, false),
            ],
            RequirementsToObey = 0,
        });
        // Requirements and restrictions (CR 508.1d, 506.5): Juggernaut must attack, Mogg Flunkies can't
        // attack alone; Flunkies alone is staged, so the button is disabled with the reason.
        var flunkies = C("Mogg Flunkies", "{1}{R}", ["Creature"], 3, 3);
        var juggernaut = C("Juggernaut", "{4}", ["Artifact", "Creature"], 5, 3);
        var mustAttack = State(myField: [flunkies, juggernaut, .. myLands]) with { Phase = "DeclareAttackers" };
        yield return ("56b-attack-requirements", mustAttack, P(me, "DeclareAttackersCommand") with
        {
            EligibleAttackerIds = [flunkies.InstanceId, juggernaut.InstanceId],
            AttackOptions =
            [
                new AttackOptionDto(flunkies.InstanceId, [bot], false, true),
                new AttackOptionDto(juggernaut.InstanceId, [bot], true, false),
            ],
            RequirementsToObey = 1,
        });
        // Blocks only from BlockOptions (CR 509.1b): Serra Angel flies (nothing can block it) and
        // Insolent Neonate has menace; one blocker on the Neonate is staged: disabled, with the reason.
        var neonate = C("Insolent Neonate", "{R}", ["Creature"], 1, 1, tapped: true);
        var angel = C("Serra Angel", "{3}{W}{W}", ["Creature"], 4, 4, tapped: true);
        var bears = C("Grizzly Bears", "{1}{G}", ["Creature"], 2, 2);
        var menace = State(myField: [bears, swiftspear, .. myLands], shownField: [neonate, angel, .. shownLands]) with { ActivePlayerId = bot, Phase = "DeclareBlockers" };
        yield return ("57-block-options-menace", menace, P(me, "DeclareBlockersCommand") with
        {
            AttackerIds = [neonate.InstanceId, angel.InstanceId],
            EligibleBlockerIds = [bears.InstanceId, swiftspear.InstanceId],
            BlockOptions = [new BlockOptionDto(bears.InstanceId, [neonate.InstanceId], false), new BlockOptionDto(swiftspear.InstanceId, [neonate.InstanceId], false)],
            AttackerBlockRules = [new AttackerBlockRuleDto(neonate.InstanceId, 2, false), new AttackerBlockRuleDto(angel.InstanceId, 1, false)],
            RequirementsToObey = 0,
        });
        // "All creatures able to block it do so" (CR 509.1c): Breaker of Armies; both must block it.
        var breaker = C("Breaker of Armies", "{8}", ["Creature"], 10, 8, tapped: true);
        var lure = State(myField: [bears, swiftspear, .. myLands], shownField: [breaker, .. shownLands]) with { ActivePlayerId = bot, Phase = "DeclareBlockers" };
        yield return ("57b-block-must-be-blocked", lure, P(me, "DeclareBlockersCommand") with
        {
            AttackerIds = [breaker.InstanceId],
            EligibleBlockerIds = [bears.InstanceId, swiftspear.InstanceId],
            BlockOptions = [new BlockOptionDto(bears.InstanceId, [breaker.InstanceId], false), new BlockOptionDto(swiftspear.InstanceId, [breaker.InstanceId], false)],
            AttackerBlockRules = [new AttackerBlockRuleDto(breaker.InstanceId, 1, true)],
            RequirementsToObey = 2,
        });
        if (forScenario)
        {
            var troll = C("Challenger Troll", "{4}{G}", ["Creature"], 6, 5, tapped: true);
            var capped = State(myField: [bears, swiftspear, .. myLands], shownField: [troll, .. shownLands]) with
                { ActivePlayerId = bot, Phase = "DeclareBlockers" };
            yield return ("blocker-maximum", capped, P(me, "DeclareBlockersCommand") with
            {
                AttackerIds = [troll.InstanceId],
                EligibleBlockerIds = [bears.InstanceId, swiftspear.InstanceId],
                BlockOptions = [new(bears.InstanceId, [troll.InstanceId], false), new(swiftspear.InstanceId, [troll.InstanceId], false)],
                AttackerBlockRules = [new AttackerBlockRuleDto(troll.InstanceId, 1, false) { MaxBlockers = 1 }],
                RequirementsToObey = 0,
            });
        }

        // Abilities from the hand and the graveyard (engine #3716). Censor: cast it or cycle it (the
        // sheet is open); Street Wraith: only cycling (one click cycles); Seasoned Pyromancer in the
        // graveyard (the pile counts it).
        var censorCycle = Guid.NewGuid();
        var wraithCycle = Guid.NewGuid();
        var pyroExile = Guid.NewGuid();
        AbilityDto Act(Guid id) => new("Activated", "ActivatedAbility", id);
        var censor = C("Censor", "{1}{U}", ["Instant"]) with { Abilities = [Act(censorCycle)] };
        var wraith = C("Street Wraith", "{3}{B}{B}", ["Creature"], 3, 4) with { Abilities = [Act(wraithCycle)] };
        var pyromancer = C("Seasoned Pyromancer", "{1}{R}{R}", ["Creature"], 2, 2) with { Abilities = [Act(pyroExile)] };
        var abilityHand = new[] { censor, wraith, bolt, C("Lava Dart", "{R}", ["Instant"]), Land("Mountain", "R") };
        var handAbilities = new LegalActionsDto([], [censor.InstanceId, bolt.InstanceId],
            [new AbilityRefDto(censor.InstanceId, censorCycle, "Activated"), new AbilityRefDto(wraith.InstanceId, wraithCycle, "Activated"),
             new AbilityRefDto(pyromancer.InstanceId, pyroExile, "Activated")],
            [new CastOptionDto("normal", censor.InstanceId, "Hand", "Normal", "{1}{U}", "Cast Censor"),
             new CastOptionDto("normal", bolt.InstanceId, "Hand", "Normal", "{R}", "Cast Lightning Bolt")]);
        var abilityBoard = State(myHand: abilityHand, myGrave: [C("Consider", "{U}", ["Instant"]), pyromancer]);
        Clicks["58-hand-ability-cast-or-cycle"] = censor.InstanceId;
        yield return ("58-hand-ability-cast-or-cycle", abilityBoard, P(me, "PassPriorityCommand") with { LegalActions = handAbilities });
        yield return ("58b-graveyard-ability-pile", abilityBoard, P(me, "PassPriorityCommand") with { LegalActions = handAbilities });
        // #114: a permanent's ability menu, beside the card, every ability with its cost and text,
        // lent ones with their source, unavailable ones greyed with the engine's reason.
        // Lent: an earthbended Forest (a 0/0 creature land with +1/+1 counters) that has the four
        // abilities Agatha's Soul Cauldron lends from Yawgmoth and Walking Ballista (CR 613.1f).
        var cauldronLends = C("Agatha's Soul Cauldron", "{2}", ["Legendary", "Artifact"], tapped: true);
        var cub = C("Badgermole Cub", "{1}{G}", ["Creature"], 2, 2);
        Guid lentSac = Guid.NewGuid(), lentPro = Guid.NewGuid(), lentPump = Guid.NewGuid(), lentPing = Guid.NewGuid();
        AbilityDto Lent(Guid id, string text, string from) =>
            new("Activated", $"{text} (from {from})", id, text, text[..text.IndexOf(':', StringComparison.Ordinal)], from, Guid.NewGuid(), cauldronLends.InstanceId,
                Added: true, AddedByCardId: cauldronLends.InstanceId, AddedByCardName: cauldronLends.Name);
        var forest = C("Forest", "", ["Land", "Creature"], 2, 2, mana: "G", counters: new() { ["+1/+1"] = 2 }) with
        {
            Abilities =
            [
                Lent(lentSac, "Pay 1 life, Sacrifice another creature: Put a -1/-1 counter on up to one target creature and draw a card.", "Yawgmoth, Thran Physician"),
                Lent(lentPro, "{B}{B}, Discard a card: Proliferate.", "Yawgmoth, Thran Physician"),
                Lent(lentPump, "{4}: Put a +1/+1 counter on Forest.", "Walking Ballista"),
                Lent(lentPing, "Remove a +1/+1 counter from Forest: It deals 1 damage to any target.", "Walking Ballista"),
            ],
        };
        var swampsTapped = new[] { Land("Swamp", "B", tapped: true), Land("Swamp", "B", tapped: true), Land("Overgrown Tomb", "BG", tapped: true) };
        Clicks["58c-ability-menu-lent"] = forest.InstanceId;
        yield return ("58c-ability-menu-lent", State(myField: [cub, forest, cauldronLends, .. swampsTapped]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [], [
                    new AbilityRefDto(forest.InstanceId, Guid.Empty, "Mana"),
                    new AbilityRefDto(forest.InstanceId, lentSac, "Activated"),
                    new AbilityRefDto(forest.InstanceId, lentPing, "Activated")],
                [],
                [
                    new UnavailableAbilityDto(forest.InstanceId, lentPro, "Activated", "Not enough mana"),
                    new UnavailableAbilityDto(forest.InstanceId, lentPump, "Activated", "Not enough mana"),
                ]),
        });
        // Loyalty: Grist at 3 loyalty, its −5 greyed (CR 606.5). Grist stands at the left end of the front rank.
        Guid gristPlus = Guid.NewGuid(), gristMinus2 = Guid.NewGuid(), gristMinus5 = Guid.NewGuid();
        var gristMenu = C("Grist, the Hunger Tide", "{1}{B}{G}", ["Legendary", "Planeswalker"], counters: new() { ["Loyalty"] = 3 }) with
        {
            Abilities = [new AbilityDto("Loyalty", "+1", gristPlus), new AbilityDto("Loyalty", "-2", gristMinus2), new AbilityDto("Loyalty", "-5", gristMinus5)],
        };
        Clicks["58d-ability-menu-loyalty"] = gristMenu.InstanceId;
        yield return ("58d-ability-menu-loyalty", State(myField: [gristMenu, cub, .. myLands]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [], [
                    new AbilityRefDto(gristMenu.InstanceId, gristPlus, "Loyalty"),
                    new AbilityRefDto(gristMenu.InstanceId, gristMinus2, "Loyalty")],
                [],
                [new UnavailableAbilityDto(gristMenu.InstanceId, gristMinus5, "Loyalty", "Not enough loyalty")]),
        });
        // Near the edge: Walking Ballista at the right end of a full creature row; the menu flips or
        // moves to stay on screen.
        Guid ballistaPump = Guid.NewGuid(), ballistaPing = Guid.NewGuid();
        var ballista = C("Walking Ballista", "{X}{X}", ["Artifact", "Creature"], 2, 2, counters: new() { ["+1/+1"] = 2 }) with
        {
            Abilities = [new AbilityDto("Activated", "ActivatedAbility", ballistaPump), new AbilityDto("Activated", "ActivatedAbility", ballistaPing)],
        };
        Clicks["58e-ability-menu-edge"] = ballista.InstanceId;
        yield return ("58e-ability-menu-edge", State(myField: [swiftspear, drc, slickshot, cub, C("Young Wolf", "{G}", ["Creature"], 1, 1), ballista, .. myLands]),
            P(me, "PassPriorityCommand") with
            {
                LegalActions = new LegalActionsDto([], [], [new AbilityRefDto(ballista.InstanceId, ballistaPing, "Activated")], [],
                    [new UnavailableAbilityDto(ballista.InstanceId, ballistaPump, "Activated", "Not enough mana")]),
            });
        // #344: Command Tower with no commander colours makes no mana (CR 106.5): a click opens the menu,
        // whose one row says so.
        var emptyTower = C("Command Tower", "", ["Land"]) with
        {
            Abilities = [.. Enumerable.Range(0, 6).Select(_ => new AbilityDto("ManaAbility", "ManaAbility"))],
        };
        // The land to play keeps the window: one with mana abilities only is passed for you.
        var toPlay = Land("Mountain", "R");
        Clicks["58g-ability-menu-no-mana"] = emptyTower.InstanceId;
        yield return ("58g-ability-menu-no-mana", State(myHand: [toPlay], myField: [swiftspear, emptyTower, .. myLands]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([toPlay.InstanceId], [], [new AbilityRefDto(emptyTower.InstanceId, Guid.Empty, "Mana")], []),
        });
        // #267: what an effect added is blue, with a plus and the granting card's name. Hovering the Angel lists
        // its added lines under the card; the Bears, which also has some, shows the plus mark on the board.
        var boots = C("Swiftfoot Boots", "{2}", ["Artifact", "Equipment"]);
        var kataki = C("Kataki, War's Wage", "{W}", ["Legendary", "Creature"], 1, 1);
        var addedAngel = C("Serra Angel", "{3}{W}{W}", ["Creature"], 4, 4) with
        {
            Keywords = ["Flying", "Vigilance", "Haste", "Hexproof"],
            KeywordDetails =
            [
                new KeywordDto("Flying"), new KeywordDto("Vigilance"),
                new KeywordDto("Haste", true, boots.InstanceId, boots.Name), new KeywordDto("Hexproof", true, boots.InstanceId, boots.Name),
            ],
            Abilities = [new AbilityDto("Triggered", "triggered ability", Added: true, AddedByCardId: kataki.InstanceId, AddedByCardName: kataki.Name)],
        };
        var addedBears = C("Grizzly Bears", "{1}{G}", ["Creature"], 2, 2) with
        {
            Keywords = ["Trample"], KeywordDetails = [new KeywordDto("Trample", true, null, null)],
        };
        Hovers["58f-added-in-blue"] = addedAngel.InstanceId;
        yield return ("58f-added-in-blue", State(myField: [addedAngel, addedBears, boots, kataki, .. myLands]), P(me, "PassPriorityCommand"));
        // A split card (engine #3732): no Normal option, the halves and fuse with the engine's labels.
        var wearTear = C("Wear // Tear", "{1}{R} // {W}", ["Instant"]);
        Clicks["42j-cast-options-split"] = wearTear.InstanceId;
        yield return ("42j-cast-options-split", State(myHand: [wearTear, .. hand.Skip(1)]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [wearTear.InstanceId], [],
            [
                new CastOptionDto("split-left", wearTear.InstanceId, "Hand", "SplitHalf", "{1}{R}", "Cast Wear"),
                new CastOptionDto("split-right", wearTear.InstanceId, "Hand", "SplitHalf", "{W}", "Cast Tear"),
                new CastOptionDto("fuse", wearTear.InstanceId, "Hand", "Fuse", "{1}{R}{W}", "Cast both halves (fuse)"),
            ]),
        });
        // An activated ability's mana (engine #3701): no stack entry yet; its source is lit.
        var lavamancer = C("Grim Lavamancer", "{R}", ["Creature"], 1, 1);
        yield return ("43c-pay-mana-ability", State(myField: [lavamancer, swiftspear, .. myLands]) with { PriorityPlayerId = null },
            P(me, "ChooseManaCommand") with
            {
                ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"],
                ManaPayment = new ManaPaymentViewDto(null, lavamancer.InstanceId, "Grim Lavamancer", "{R}", "{R}", AutoPayAvailable: true),
            });
        // A cost the engine cannot pay automatically (a Treasure-only cost, an attack tax; engine
        // AutoPayAvailable false): no one-click pay; your untapped mana sources are lit to pick.
        var treasure = C("Treasure", "", ["Artifact"], mana: "WUBRG");
        yield return ("43d-pay-mana-pick-sources", State(myField: [lavamancer, swiftspear, treasure, .. myLands]) with { PriorityPlayerId = null },
            P(me, "ChooseManaCommand") with
            {
                ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"],
                ManaPayment = new ManaPaymentViewDto(null, lavamancer.InstanceId, "Grim Lavamancer", "{R}", "{R}", AutoPayAvailable: false),
            });
        // The same, with the Treasure picked: what it can make against the cost.
        Clicks["43e-pay-mana-picked"] = treasure.InstanceId;
        yield return ("43e-pay-mana-picked", State(myField: [lavamancer, swiftspear, treasure, .. myLands]) with { PriorityPlayerId = null },
            P(me, "ChooseManaCommand") with
            {
                ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"],
                ManaPayment = new ManaPaymentViewDto(null, lavamancer.InstanceId, "Grim Lavamancer", "{R}", "{R}", AutoPayAvailable: false),
            });
        // Phyrexian mana (CR 107.4f, engine #4042): one toggle per pip, mana or 2 life, with the
        // life total. Dismember's {B/P}{B/P} from a deck without black: the pips start on life.
        var dismember = C("Dismember", "{1}{B/P}{B/P}", ["Instant"]);
        yield return ("43f-pay-phyrexian", State(myField: [lavamancer, swiftspear, .. myLands]) with { PriorityPlayerId = null },
            P(me, "ChooseManaCommand") with
            {
                ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"],
                ManaPayment = new ManaPaymentViewDto(null, dismember.InstanceId, "Dismember", "{1}{B/P}{B/P}", "{1}{B/P}{B/P}", AutoPayAvailable: false,
                    PhyrexianPips: ["{B/P}", "{B/P}"], LifeTotal: 17),
            });
        // Which floating mana pays (CR 601.2h): Treasure mana and other mana, and a surplus. The
        // engine's proposal is filled in.
        var bearCub = C("Grizzly Bears", "{1}{G}", ["Creature"], 2, 2);
        yield return ("43g-pay-floating-treasure", State(myField: [swiftspear, .. myLands]) with { PriorityPlayerId = null },
            Floating(me, bearCub, "{1}{G}",
                [Unit("u0", "{G}", 2), Unit("u1", "{G}", 1, treasure: true)],
                [["{G}", "{1}"]], [("u0", "{G}"), ("u0", "{1}")]));
        // Every colour, Treasure and ordinary, and one restricted: the rows scroll. {5}: any mana.
        var colours = new[] { "{W}", "{U}", "{B}", "{R}", "{G}", "{C}" };
        var many = colours.SelectMany((c, i) => new[] { Unit($"o{i}", c, 1), Unit($"t{i}", c, 1, treasure: true) })
            .Prepend(Unit("res", "{W}", 1, restriction: "Can be spent only to cast creature spells", lasts: "Turn")).ToList();
        yield return ("43h-pay-floating-many", State(myField: [swiftspear, .. myLands]) with { PriorityPlayerId = null },
            Floating(me, bearCub, "{5}", many, [["{1}", "{1}", "{1}", "{1}", "{1}"]],
                [("o0", "{1}"), ("o1", "{1}"), ("o2", "{1}"), ("o3", "{1}"), ("o4", "{1}")]));

        // Counts from the engine's proposal (CR 601.2h), including a threshold and mana symbols.
        var truths = C("Painful Truths", "{2}{B}", ["Sorcery"]);
        var paladin = C("Embereth Paladin", "{3}{R}", ["Creature"], 4, 1);
        var exemplar = C("Steel Exemplar", "{5}", ["Artifact", "Creature"], 4, 4);
        var paymentCounts = new (string Scene, CardSnapshotDto Spell, PaymentPreferenceDto Preference)[]
        {
            ("colors", truths, new("Colors", null, null, null, 3, 3)),
            ("minimum", paladin, new("OfColor", "Red", 3, null, 2, null)),
            ("maximum", exemplar, new("Colors", null, null, 1, 2, 2)),
        };
        foreach (var (scene, spell, preference) in paymentCounts)
            yield return ($"43i-payment-counts-{scene}", State(myField: [swiftspear, .. myLands]) with { PriorityPlayerId = null },
                P(me, "ChooseManaCommand") with
                {
                    ExpectedKinds = ["ChooseManaCommand", "CancelCastCommand"],
                    ManaPayment = new ManaPaymentViewDto(null, spell.InstanceId, spell.Name, spell.ManaCost, spell.ManaCost, AutoPayAvailable: true)
                    {
                        Preference = preference,
                    },
                });
        var floatingCounts = Floating(me, truths, "{2}{B}",
            [Unit("b", "{B}", 1), Unit("g", "{G}", 1, treasure: true), Unit("r", "{R}", 2)],
            [["{B}", "{1}", "{1}"]], [("b", "{B}"), ("g", "{1}"), ("r", "{1}")]);
        yield return ("43i-payment-counts-floating", State(myField: [swiftspear, .. myLands]) with { PriorityPlayerId = null },
            floatingCounts with
            {
                ManaPayment = floatingCounts.ManaPayment! with { Preference = new("Colors", null, null, null, 3, null) },
            });

        // #92, #153: an ability's only legal target is a card in the bot's graveyard (Agatha's Soul
        // Cauldron, "exile target card from a graveyard"). The pile is lit cyan with the count and
        // opens in the zone fan by itself; the legal card rises. No cancel: the engine offers none at
        // an activation's targets (Majik-Gaming-LLC/majik#4343).
        var cauldron = C("Agatha's Soul Cauldron", "{2}", ["Legendary", "Artifact"], tapped: true);
        var theirBolt = C("Lightning Bolt", "{R}", ["Instant"]);
        var theirGraveyard = new[]
        {
            C("Mountain", "", ["Land"]), C("Rift Bolt", "{2}{R}", ["Sorcery"]), theirBolt, C("Lava Spike", "{R}", ["Sorcery"]), C("Searing Blaze", "{R}{R}", ["Instant"]),
        };
        var cauldronBoard = State(myField: [swiftspear, drc, cauldron, .. myLands], myGrave: [], shownGrave: theirGraveyard) with { PriorityPlayerId = null };
        var cauldronTargets = P(me, "ChooseTargetsCommand") with { Label = "target card from a graveyard", Candidates = [theirBolt] };
        yield return ("42l-target-in-their-graveyard", cauldronBoard, cauldronTargets);
        // A click on a pile opens it to look through: the board stays bright, nothing is choosable.
        Clicks["42m-browse-their-graveyard"] = theirBolt.InstanceId;
        ModalHovers["42m-browse-their-graveyard"] = 2;
        yield return ("42m-browse-their-graveyard", State(shownGrave: theirGraveyard), P(me, "PassPriorityCommand"));
        // "Up to two target cards in graveyards" (Faerie Macabre): both graveyards, labelled, two chosen.
        var consider = C("Consider", "{U}", ["Instant"]);
        var myGraveyard = new[] { C("Expressive Iteration", "{U}{R}", ["Sorcery"]), consider, C("Mishra's Bauble", "{0}", ["Artifact"]) };
        yield return ("42p-target-two-graveyards", State(myGrave: myGraveyard, shownGrave: theirGraveyard) with { PriorityPlayerId = null },
            P(me, "ChooseTargetsCommand") with
            {
                Label = "up to two target cards in graveyards",
                Candidates = [.. myGraveyard, .. theirGraveyard],
                TargetsView = new TargetsViewDto(0, 2, 0, 1),
            });
        // A card choice from your graveyard, several at once.
        var manyGrave = new[]
        {
            C("Lava Dart", "{R}", ["Instant"]), C("Mountain", "", ["Land"]), C("Expressive Iteration", "{U}{R}", ["Sorcery"]),
            C("Island", "", ["Land"]), C("Consider", "{U}", ["Instant"]), C("Lightning Bolt", "{R}", ["Instant"]),
        };
        var spells = manyGrave.Where(x => !x.Types.Contains("Land")).ToList();
        yield return ("42q-choose-two-from-graveyard", State(myGrave: manyGrave) with { PriorityPlayerId = null }, P(me, "ChoiceCommand") with
        {
            Label = "Return up to two instant or sorcery cards",
            ChoiceView = new ChoiceViewDto("PickN", 0, 2),
            ChoiceOptions = spells.Select(x => new ChoiceOptionDto(x.InstanceId, "Card", x.Name)).ToList(),
            Candidates = spells,
        });
        // A target on the table or in a graveyard: the board stays bright, the fan stands at its foot.
        yield return ("42r-target-board-or-graveyard", State(shownGrave: theirGraveyard) with { PriorityPlayerId = null },
            P(me, "ChooseTargetsCommand") with
            {
                ExpectedKinds = ["ChooseTargetsCommand", "CancelCastCommand"],
                Label = "target creature or card in a graveyard",
                Candidates = [guide, eidolon, theirBolt],
                TargetsView = new TargetsViewDto(1, 1, 0, 1),
            });
        // A card castable from exile: its pile is gold; opened, the card is lit and a click casts it.
        var inExile = C("Reckless Impulse", "{1}{R}", ["Sorcery"]);
        var exileBoard = State(myExile: [C("Rift Bolt", "{2}{R}", ["Sorcery"]), inExile, C("Mountain", "", ["Land"])]);
        var castFromExile = P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [inExile.InstanceId], [],
                [new CastOptionDto("exile", inExile.InstanceId, "Exile", "Normal", "{1}{R}", "Cast Reckless Impulse")]),
        };
        yield return ("42s-cast-from-exile-pile", exileBoard, castFromExile);
        Clicks["42t-cast-from-exile-fan"] = inExile.InstanceId;
        yield return ("42t-cast-from-exile-fan", exileBoard, castFromExile);
        // A target in your land row or in a graveyard: the fan lies over the lands, and the lit pile
        // puts it away.
        yield return ("42u-target-land-or-graveyard", State(shownGrave: theirGraveyard) with { PriorityPlayerId = null },
            P(me, "ChooseTargetsCommand") with
            {
                Label = "target land or card in a graveyard",
                Candidates = [myLands[3], theirBolt],
                TargetsView = new TargetsViewDto(1, 1, 0, 1),
            });
        // A target that is an ability on the stack (engine #3680, StackCandidateDto.Kind).
        var guideTrigger = new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", bot, "Goblin Guide trigger") { SourceCardId = guide.InstanceId };
        var consign = new StackObjectDto(Guid.NewGuid(), "Spell", me, "Consign to Memory") { Targets = [], IsBeingCast = true };
        yield return ("42k-target-ability-on-stack", State(stack: [guideTrigger, consign]) with { PriorityPlayerId = null }, P(me, "ChooseTargetsCommand") with
        {
            ExpectedKinds = ["ChooseTargetsCommand", "CancelCastCommand"],
            Label = "target triggered ability or colorless spell",
            StackCandidates = [new StackCandidateDto(guideTrigger.Id, "Goblin Guide trigger", bot, "TriggeredAbility")],
        });
        // #116, engine #4356: Yawgmoth's "-1/-1 counter on up to one target creature and draw a card"
        // takes 0 or 1 target (CR 115.1b): with nothing chosen the primary reads "No target".
        var yawgmoth = C("Yawgmoth, Thran Physician", "{2}{B}{B}", ["Legendary", "Creature"], 2, 4);
        yield return ("42n-up-to-one-target", State(myField: [yawgmoth, swiftspear, .. myLands]) with { PriorityPlayerId = null }, P(me, "ChooseTargetsCommand") with
        {
            Label = "up to one target creature",
            Candidates = [guide, eidolon, yawgmoth, swiftspear],
            TargetsView = new TargetsViewDto(0, 1, 0, 1),
        });
        // A spell with two target requirements, asked one at a time (CR 601.2c): "Target 1 of 2".
        var arcTrail = new StackObjectDto(Guid.NewGuid(), "Spell", me, "Arc Trail") { Targets = [], IsBeingCast = true };
        yield return ("42o-target-1-of-2", State(stack: [arcTrail]) with { PriorityPlayerId = null }, P(me, "ChooseTargetsCommand") with
        {
            ExpectedKinds = ["ChooseTargetsCommand", "CancelCastCommand"],
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear, drc],
            PlayerCandidates = [new PlayerCandidateDto(bot, "Bot", 14), new PlayerCandidateDto(me, "You", 17)],
            TargetsView = new TargetsViewDto(1, 1, 0, 2),
        });
        // The cleanup discard (CR 514.1, engine #3714): nine cards, discard two, picked in the hand.
        var nine = new[]
        {
            bolt, C("Expressive Iteration", "{U}{R}", ["Sorcery"]), C("Mishra's Bauble", "{0}", ["Artifact"]), C("Lava Dart", "{R}", ["Instant"]),
            Land("Mountain", "R"), C("Consider", "{U}", ["Instant"]), C("Preordain", "{U}", ["Sorcery"]), Land("Steam Vents", "UR"),
            C("Monastery Swiftspear", "{R}", ["Creature"], 1, 2),
        };
        yield return ("59-cleanup-discard", State(myHand: nine) with { Phase = "Cleanup", PriorityPlayerId = null }, P(me, "ChoiceCommand") with
        {
            Label = "Discard 2 cards (maximum hand size 7)",
            ChoiceView = new ChoiceViewDto("PickN", 2, 2),
            ChoiceOptions = nine.Select(c => new ChoiceOptionDto(c.InstanceId, "Card", c.Name)).ToList(),
            Candidates = nine,
        });

        // Unanswerable: a prompt kind this client does not know.
        yield return ("60-unknown-prompt", board, P(me, "ChooseSomethingNewCommand") with { Label = "A future engine prompt" });

        // #52: cards the engine refuses (the snapshot's IsPlayable / NotPlayableSummary). In hand a
        // refused card is grey and tagged whatever the prompt; a card that only can't be cast now
        // (Boros Charm with no white mana) is dimmed with its colour and no tag; what the prompt
        // offers is gold. Painted frames only.
        static CardSnapshotDto Refused(CardSnapshotDto card, string summary) => card with
        {
            IsPlayable = false, NotPlayableSummary = summary, NotPlayableReason = card.Name + " is not implemented in full.",
        };
        var ragavan = Refused(C("Ragavan, Nimble Pilferer", "{R}", ["Creature"], 2, 1), "Dash is not supported yet.");
        var looting = Refused(C("Faithless Looting", "{R}", ["Sorcery"]), "Part of its text is not supported yet: \"then discard two cards.\"");
        // CR 712.3: an Aura front (refused) with a land back, which the engine still offers as a land play.
        var chapel = Refused(C("Glasswing Grace // Age-Graced Chapel", "{W}", ["Enchantment"]), "Auras are not supported yet.");
        var refusedBolt = C("Lightning Bolt", "{R}", ["Instant"]);
        var refusedMountain = Land("Mountain", "R");
        var refusedHand = new[] { refusedBolt, C("Boros Charm", "{R}{W}", ["Instant"]), ragavan, looting, chapel, refusedMountain };
        var refusedPriority = P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([refusedMountain.InstanceId, chapel.InstanceId], [refusedBolt.InstanceId], []),
        };
        yield return ("61-refused-in-hand", State(myHand: refusedHand), refusedPriority);
        // Hover: the preview's note says why, in the engine's plain words.
        Hovers["61b-refused-in-hand-reason"] = ragavan.InstanceId;
        yield return ("61b-refused-in-hand-reason", State(myHand: refusedHand), refusedPriority);
        Hovers["61c-refused-in-hand-long-reason"] = looting.InstanceId;
        yield return ("61c-refused-in-hand-long-reason", State(myHand: refusedHand), refusedPriority);
        // The land for the turn is played: the two-faced card's back face is no longer offered, so
        // it is grey too, tagged for its front face. Bot's turn, no prompt for the hand: refused
        // cards stay grey while the rest of the hand is plain.
        Hovers["61d-refused-front-face"] = chapel.InstanceId;
        yield return ("61d-refused-front-face", State(myHand: refusedHand), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [refusedBolt.InstanceId], []),
        });
        // The opening hand marks them too: a hand is kept or not with them in mind.
        yield return ("61e-refused-opening-hand", State(myHand: [Land("Mountain", "R"), Land("Sacred Foundry", "RW"), ragavan,
                ragavan with { InstanceId = Guid.NewGuid() }, C("Lightning Bolt", "{R}", ["Instant"]), looting, chapel],
            myField: [], shownField: [], myGrave: [], shownGrave: []) with { TurnNumber = 1, Phase = "Untap", PriorityPlayerId = null },
            P(me, "MulliganCommand"));

        // #183: a card the game's format restricts says so under its preview.
        var recall = C("Ancestral Recall", "{U}", ["Instant"]);
        Hovers["61f-restricted-in-vintage"] = recall.InstanceId;
        Formats["61f-restricted-in-vintage"] = "vintage";
        yield return ("61f-restricted-in-vintage", State(myHand: [recall, Land("Island", "U")]), P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [recall.InstanceId], []),
        });

        foreach (var scene in MockupScenes(me, bot)) yield return scene;
    }

    /// <summary>The moments of the Nightglass mockups (docs/superpowers/specs/nightglass-mockups),
    /// for side-by-side fidelity checks: RealCards / board E, Attack, Block, Target, Modal.</summary>
    private static IEnumerable<(string, GameStateDto, PromptDto)> MockupScenes(Guid me, Guid bot)
    {
        var swiftspear = C("Monastery Swiftspear", "{R}", ["Creature"], 1, 2);
        var soulScar = C("Soul-Scar Mage", "{R}", ["Creature"], 1, 2);
        var drc = C("Dragon's Rage Channeler", "{R}", ["Creature"], 1, 1);
        var guide = C("Goblin Guide", "{R}", ["Creature"], 2, 2);
        var eidolon = C("Eidolon of the Great Revel", "{R}{R}", ["Enchantment", "Creature"], 2, 2);
        var lavaDart = C("Lava Dart", "{R}", ["Instant"]);
        var growth = C("Mutagenic Growth", "{G/P}", ["Instant"]);
        var iteration = C("Expressive Iteration", "{U}{R}", ["Sorcery"]);
        var myLands = new[] { Land("Steam Vents", "UR"), Land("Fiery Islet", "UR"), Land("Mountain", "R"), Land("Mountain", "R", tapped: true) };
        var shownLands = new[] { Land("Mountain", "R"), Land("Mountain", "R"), Land("Sacred Foundry", "RW") };

        GameStateDto Board(int turn, string phase, Guid active, int shownLife, int myLife, IEnumerable<CardSnapshotDto> myHand,
            IEnumerable<CardSnapshotDto> myField, IEnumerable<CardSnapshotDto> shownField, IReadOnlyList<StackObjectDto>? stack = null,
            int shownHand = 4, int shownLibrary = 48, int myLibrary = 47, int shownGrave = 3, int myGrave = 2, ManaPoolDto? pool = null) =>
            new(Game, turn, phase, active,
                [
                    new PlayerDto(bot, "Bot — Burn", shownLife, false, ManaPoolDto.Empty, Hiddens(shownHand), Z(shownField),
                        Z(Enumerable.Range(0, shownGrave).Select(_ => C("Lightning Bolt", "{R}", ["Instant"]))), Hiddens(shownLibrary), Z([])),
                    new PlayerDto(me, "You", myLife, false, pool ?? ManaPoolDto.Empty, Z(myHand), Z(myField),
                        Z(Enumerable.Range(0, myGrave).Select(_ => C("Consider", "{U}", ["Instant"]))), Hiddens(myLibrary),
                        Z([C("Lava Dart", "{R}", ["Instant"])])),
                ],
                stack ?? [], me, Seq: 200);

        // RealCards / board E: the bot's Lightning Bolt at Swiftspear; you may respond, Lava Dart enlarged.
        var bolt = new StackObjectDto(Guid.NewGuid(), "Spell", bot, "Lightning Bolt", [new TargetRefDto(swiftspear.InstanceId, "Card")]);
        var respondHand = new[] { lavaDart, growth, iteration, drc with { InstanceId = Guid.NewGuid() }, Land("Mountain", "R") };
        var respond = Board(4, "PreCombatMain", me, 17, 20, respondHand, [swiftspear, soulScar, .. myLands], [guide, eidolon, .. shownLands],
            [bolt], pool: ManaPoolDto.Empty with { Blue = 1, Red = 2 });
        Hovers["90-mock-respond-to-bolt"] = lavaDart.InstanceId;
        var growthCast = Guid.NewGuid();
        Logs["90-mock-respond-to-bolt"] = Events(
            ("TurnStartedEvent", new { turn = 4, playerId = me }),
            ("CardDrawnEvent", new { playerId = me, cardId = lavaDart.InstanceId, cardName = "Lava Dart" }),
            ("SpellCastEvent", new { stackId = growthCast, controllerId = me, kind = "Spell", description = "Mutagenic Growth", cardName = "Mutagenic Growth" }),
            ("TargetsChosenEvent", new { stackId = growthCast, targets = new[] { new { id = swiftspear.InstanceId, kind = "Card" } } }),
            ("StackObjectResolvedEvent", new { kind = "Spell", description = "Mutagenic Growth" }),
            // A cast with its payment: "Bot casts Lightning Bolt for {R}" (an inline mana pip in the log).
            ("PermanentTappedEvent", new { permanentId = shownLands[0].InstanceId, permanentName = "Mountain", controllerId = bot, causedById = bot }),
            ("ManaAbilityActivatedEvent", new { playerId = bot, sourceId = shownLands[0].InstanceId, sourceName = "Mountain", mana = "{R}" }),
            ("SpellCastEvent", new { stackId = bolt.Id, controllerId = bot, kind = "Spell", description = "Lightning Bolt", cardName = "Lightning Bolt" }),
            ("TargetsChosenEvent", new { stackId = bolt.Id, targets = new[] { new { id = swiftspear.InstanceId, kind = "Card" } } }));
        yield return ("90-mock-respond-to-bolt", respond, P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [lavaDart.InstanceId, growth.InstanceId], []),
        });

        // Attack: Swiftspear sent in, Soul-Scar Mage can attack, Dragon's Rage Channeler came in this turn.
        var attack = Board(6, "DeclareAttackers", me, 14, 20, [lavaDart, growth, iteration],
            [swiftspear with { Power = 2, Toughness = 3 }, soulScar, drc with { SummoningSickness = true }, .. myLands.Take(3)],
            [guide, eidolon with { Tapped = true }, .. shownLands], shownLibrary: 46, shownGrave: 5, myLibrary: 45, myGrave: 4);
        Logs["91-mock-attack"] = Events(
            ("TurnStartedEvent", new { turn = 5, playerId = bot }),
            ("CreatureAttacksEvent", new { attackerId = eidolon.InstanceId, attackerName = eidolon.Name, defendingPlayerId = me }),
            ("DamageDealtEvent", new { sourceInstanceId = eidolon.InstanceId, sourceName = eidolon.Name, amount = 2, targetInstanceId = me, targetIsPlayer = true }),
            ("TurnStartedEvent", new { turn = 6, playerId = me }),
            ("CardMovedEvent", new { cardId = myLands[2].InstanceId, cardName = "Mountain", from = "Hand", to = "Battlefield", ownerId = me }),
            ("SpellCastEvent", new { stackId = Guid.NewGuid(), controllerId = me, kind = "Spell", description = drc.Name, cardName = drc.Name }),
            ("CombatStartedEvent", new { }));
        yield return ("91-mock-attack", attack, P(me, "DeclareAttackersCommand") with
        {
            EligibleAttackerIds = [swiftspear.InstanceId, soulScar.InstanceId],
        });

        // Block: Goblin Guide and Eidolon attack; Soul-Scar Mage blocks Goblin Guide.
        var blockers = Board(7, "DeclareBlockers", bot, 14, 20, [lavaDart, growth, iteration],
            [soulScar, swiftspear, .. myLands.Take(3)], [guide with { Tapped = true }, eidolon with { Tapped = true }, .. shownLands],
            shownLibrary: 45, shownGrave: 5, myLibrary: 45, myGrave: 4);
        Logs["92-mock-block"] = Events(
            ("TurnStartedEvent", new { turn = 7, playerId = bot }),
            ("CardMovedEvent", new { cardId = shownLands[1].InstanceId, cardName = "Mountain", from = "Hand", to = "Battlefield", ownerId = bot }),
            ("CombatStartedEvent", new { }),
            ("CreatureAttacksEvent", new { attackerId = guide.InstanceId, attackerName = guide.Name, defendingPlayerId = me }),
            ("CreatureAttacksEvent", new { attackerId = eidolon.InstanceId, attackerName = eidolon.Name, defendingPlayerId = me }));
        yield return ("92-mock-block", blockers, P(me, "DeclareBlockersCommand") with
        {
            AttackerIds = [guide.InstanceId, eidolon.InstanceId],
            EligibleBlockerIds = [soulScar.InstanceId, swiftspear.InstanceId],
        });

        // Target: Lava Dart being cast, Goblin Guide under the pointer.
        var casting = new StackObjectDto(lavaDart.InstanceId, "Spell", me, "Lava Dart") { Targets = [], IsBeingCast = true, SourceCardId = lavaDart.InstanceId };
        var target = Board(5, "PreCombatMain", me, 17, 20, [growth, iteration, drc with { InstanceId = Guid.NewGuid() }, Land("Mountain", "R")],
            [swiftspear, soulScar, .. myLands.Take(2)], [guide, eidolon, .. shownLands], [casting], shownGrave: 4, myGrave: 2) with { PriorityPlayerId = null };
        Logs["93-mock-target"] = Events(
            ("TurnStartedEvent", new { turn = 5, playerId = me }),
            ("CardDrawnEvent", new { playerId = me, cardId = growth.InstanceId, cardName = growth.Name }),
            ("CardMovedEvent", new { cardId = myLands[1].InstanceId, cardName = "Fiery Islet", from = "Hand", to = "Battlefield", ownerId = me }));
        Hovers["93-mock-target"] = guide.InstanceId;
        yield return ("93-mock-target", target, P(me, "ChooseTargetsCommand") with
        {
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear, soulScar],
            PlayerCandidates = [new PlayerCandidateDto(bot, "Bot", 17), new PlayerCandidateDto(me, "You", 20)],
        });

        // Modal: the opening hand.
        var opening = new[]
        {
            Land("Mountain", "R"), Land("Steam Vents", "UR"), swiftspear with { InstanceId = Guid.NewGuid() }, soulScar with { InstanceId = Guid.NewGuid() },
            C("Lightning Bolt", "{R}", ["Instant"]), C("Lava Dart", "{R}", ["Instant"]), C("Expressive Iteration", "{U}{R}", ["Sorcery"]),
        };
        var mulligan = Board(1, "Untap", me, 20, 20, opening, [], [], shownHand: 7, shownLibrary: 53, myLibrary: 53, shownGrave: 0, myGrave: 0);
        yield return ("94-mock-mulligan", mulligan, P(me, "MulliganCommand"));

        // Turn 1, nothing on the battlefield yet (the arena's empty ranks, #27).
        var firstMountain = Land("Mountain", "R");
        var turnOne = Board(1, "PreCombatMain", me, 20, 20, [opening[0], opening[1], firstMountain, opening[3], opening[4], opening[5]], [], [],
            shownHand: 7, shownLibrary: 53, myLibrary: 53, shownGrave: 0, myGrave: 0);
        var turnOneScene = ("95-turn-one", turnOne, P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([firstMountain.InstanceId], [], []),
        });

        // A table of more than two (#190): the view is a list of players. Every other player has
        // a plate in turn order; one of them is shown (their battlefield and hand across from
        // yours), the rest are short plates with "Show board". Three seats, then four.
        var ann = new PlayerDto(TableAnn, "Ann", 31, false, ManaPoolDto.Empty, Hiddens(5),
            Z([C("Llanowar Elves", "{G}", ["Creature"], 1, 1), Land("Forest", "G"), Land("Forest", "G", true)]),
            Z([C("Giant Growth", "{G}", ["Instant"])]), Hiddens(47), Z([]));
        var cy = new PlayerDto(TableCy, "Cy", 9, false, ManaPoolDto.Empty, Hiddens(2),
            Z([C("Delver of Secrets", "{U}", ["Creature"], 1, 1), Land("Island", "U")]), Z([]), Hiddens(50), Z([]));
        GameStateDto Seated(params PlayerDto[] more) => target with
        {
            // Seat order: you, the bot, then the others; you look round the table in that order.
            Players = [target.Players.Single(p => p.Id == me), target.Players.Single(p => p.Id == bot), .. more],
        };
        var priority = P(me, "PassPriorityCommand") with { LegalActions = new LegalActionsDto([], [growth.InstanceId], []) };
        yield return ("96-table-three-seats", Seated(ann), priority);
        yield return ("97-table-four-seats", Seated(ann, cy), priority);
        // "Any target" (CR 115.4) at four seats: every player's life ring lights, on every plate.
        yield return ("98-table-four-seats-target", Seated(ann, cy), P(me, "ChooseTargetsCommand") with
        {
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear, soulScar],
            PlayerCandidates =
            [
                new PlayerCandidateDto(bot, "Bot", 17), new PlayerCandidateDto(TableAnn, "Ann", 31),
                new PlayerCandidateDto(TableCy, "Cy", 9), new PlayerCandidateDto(me, "You", 20),
            ],
        });

        // Five seats, the most the engine seats (#4777): three short plates under the shown player's,
        // every life ring lit by "any target". Then "Show board" on the last plate: Dee's side is
        // drawn across from yours and the bot's plate goes short.
        var dee = new PlayerDto(TableDee, "Dee", 40, false, ManaPoolDto.Empty, Hiddens(6),
            Z([C("Serra Angel", "{3}{W}{W}", ["Creature"], 4, 4), C("Savannah Lions", "{W}", ["Creature"], 2, 1), Land("Plains", "W"), Land("Plains", "W"), Land("Plains", "W", true)]),
            Z([C("Swords to Plowshares", "{W}", ["Instant"])]), Hiddens(45), Z([]));
        var everyone = P(me, "ChooseTargetsCommand") with
        {
            Label = "any target",
            Candidates = [guide, eidolon, swiftspear, soulScar],
            PlayerCandidates =
            [
                new PlayerCandidateDto(bot, "Bot", 17), new PlayerCandidateDto(TableAnn, "Ann", 31), new PlayerCandidateDto(TableCy, "Cy", 9),
                new PlayerCandidateDto(TableDee, "Dee", 40), new PlayerCandidateDto(me, "You", 20),
            ],
        };
        yield return ("99-table-five-seats-target", Seated(ann, cy, dee), everyone);
        Shows["99b-table-five-seats-show-board"] = TableDee;
        yield return ("99b-table-five-seats-show-board", Seated(ann, cy, dee), priority);

        foreach (var scene in CommanderScenes(me, bot)) yield return scene;
        foreach (var scene in PhasingScenes(me, bot, Seated() with { Stack = [] }, priority)) yield return scene;

        // Last, as before the table scenes: the game-over scenes stand on the last board shown.
        yield return turnOneScene;
    }

    private static IEnumerable<(string, GameStateDto, PromptDto)> PhasingScenes(
        Guid me, Guid bot, GameStateDto board, PromptDto priority)
    {
        var mine = board.Players.Single(p => p.Id == me);
        var theirs = board.Players.Single(p => p.Id == bot);
        var root = new PhasedPermanentDto(Guid.NewGuid(), "Hill Giant", false, me, false);
        var aura = new PhasedPermanentDto(Guid.NewGuid(), "Rancor", false, me, true, root.Id);
        var gear = new PhasedPermanentDto(Guid.NewGuid(), "Bonesplitter", false, me, true, root.Id);
        yield return ("phased-out-duel", board with { Players = [theirs, mine with { PhasedOut = [root, aura, gear] }] }, priority);

        var ann = theirs with { Id = TableAnn, Name = "Ann" };
        var cy = theirs with { Id = TableCy, Name = "Cy", HasLost = true, Battlefield = Z([]), Hand = Z([]) };
        var ship = new PhasedPermanentDto(Guid.NewGuid(), "U.S.S. Defiant, Mirror Migrant", false, ann.Id, false);
        var deferred = new PhasedPermanentDto(Guid.NewGuid(), "Sapphire Drake", false, cy.Id, false);
        yield return ("phased-out-short-plate", board with { Players = [theirs, ann with { PhasedOut = [ship] }, cy, mine] }, priority);
        yield return ("phased-out-fan", board with
        {
            Players = [theirs, ann with { PhasedOut = [gear] }, cy, mine with { PhasedOut = [root, aura, ship, deferred] }],
        }, priority);

        var full = Enumerable.Range(0, 30).Select(_ =>
            new PhasedPermanentDto(Guid.NewGuid(), "Mountain", false, me, false)).ToList();
        yield return ("phased-out-whole-board", board with { Players = [theirs, mine with { Battlefield = Z([]), PhasedOut = full }] }, priority);
        // Thirty with one return line are one run of the fan, the attachments beside their host.
        yield return ("phased-out-whole-board-fan", board with
        {
            Players = [theirs, mine with { Battlefield = Z([]), PhasedOut = [.. full.Take(27), root, aura, gear] }],
        }, priority);
    }

    // Commander on the match screen (#187): the command zones on the plates, the tax, the mark on a
    // commander in every zone, commander damage, 40 life and the command-zone question (CR 903.9).
    private static IEnumerable<(string, GameStateDto, PromptDto)> CommanderScenes(Guid me, Guid bot)
    {
        static CardSnapshotDto Leader(CardSnapshotDto card) => card with { IsCommander = true };
        static CommanderDto Entry(CardSnapshotDto card, int casts) =>
            new(card.InstanceId, card.Name, [], casts, "{" + (2 * casts) + "}");

        var isamaru = Leader(C("Isamaru, Hound of Konda", "{W}", ["Creature"], 2, 2));
        var krenko = Leader(C("Krenko, Mob Boss", "{2}{R}{R}", ["Creature"], 3, 3));
        var akroma = Leader(C("Akroma, Angel of Wrath", "{5}{W}{W}{W}", ["Creature"], 6, 6));
        var thrun = Leader(C("Thrun, the Last Troll", "{2}{G}{G}", ["Creature"], 4, 4));
        var path = C("Path to Exile", "{W}", ["Instant"]);
        var myLands = new[] { Land("Plains", "W"), Land("Plains", "W"), Land("Plains", "W"), Land("Plains", "W") };
        var botLands = new[] { Land("Mountain", "R"), Land("Mountain", "R"), Land("Mountain", "R", true) };
        var lions = C("Savannah Lions", "{W}", ["Creature"], 2, 1);

        GameStateDto Table(PlayerDto mine, PlayerDto theirs, IReadOnlyList<StackObjectDto>? stack = null, params PlayerDto[] more) =>
            new(Game, 9, "PreCombatMain", me, [mine, theirs, .. more], stack ?? [], me, Seq: 300)
            { Format = "commander", LethalCommanderDamage = 21 };
        PlayerDto Seat(Guid id, string name, int life, IEnumerable<CardSnapshotDto> hand, IEnumerable<CardSnapshotDto> field,
            IEnumerable<CardSnapshotDto> command, IReadOnlyList<CommanderDto> commanders, IEnumerable<CardSnapshotDto>? grave = null,
            IReadOnlyList<CommanderDamageDto>? damage = null, int library = 86) =>
            new(id, name, life, false, ManaPoolDto.Empty, Z(hand), Z(field), Z(grave ?? []), Hiddens(library), Z([]))
            { Command = Z(command), Commanders = commanders, CommanderDamage = damage ?? [] };

        // Your commander waits in the command zone with its tax; theirs is on the battlefield.
        var mine = Seat(me, "You", 40, [path, lions, Land("Plains", "W")], myLands, [isamaru], [Entry(isamaru, 1)],
            damage: [new CommanderDamageDto(krenko.InstanceId, 6)]);
        var theirs = Seat(bot, "Bot — Goblins", 34, Enumerable.Range(0, 4).Select(_ => Hidden()), [krenko, .. botLands], [],
            [Entry(krenko, 1)], damage: [new CommanderDamageDto(isamaru.InstanceId, 4)]);
        var cast = P(me, "PassPriorityCommand") with
        {
            LegalActions = new LegalActionsDto([], [isamaru.InstanceId, lions.InstanceId, path.InstanceId], [])
            {
                CastOptions =
                [
                    new CastOptionDto("command", isamaru.InstanceId, "Command", "Normal", "{2}{W}", "Cast Isamaru, Hound of Konda"),
                    new CastOptionDto("normal", lions.InstanceId, "Hand", "Normal", "{W}", "Cast Savannah Lions"),
                    new CastOptionDto("normal", path.InstanceId, "Hand", "Normal", "{W}", "Cast Path to Exile"),
                ],
            },
        };
        foreach (var name in new[] { "100-commander-cast", "100b-commander-preview", "101-commander-marks", "102-commander-damage",
                     "103-commander-return-graveyard", "103b-commander-return-hand", "104-commander-five-seats",
                     "phased-out-five-commander" })
            Formats[name] = "commander";
        yield return ("100-commander-cast", Table(mine, theirs), cast);
        Hovers["100b-commander-preview"] = isamaru.InstanceId;
        yield return ("100b-commander-preview", Table(mine, theirs), cast);

        // The mark in a hand, on the stack, in a graveyard, on the battlefield; partners in one command zone.
        // You are the red and green seat here, so the stack's words lie over a dark half of the table.
        var akromaSpell = new StackObjectDto(Guid.NewGuid(), "Spell", bot, akroma.Name, []) { SourceCardId = akroma.InstanceId, Card = akroma };
        var shock = C("Shock", "{R}", ["Instant"]);
        yield return ("101-commander-marks",
            Table(Seat(me, "You", 40, [thrun, shock], [krenko, .. botLands.Select(l => l with { InstanceId = Guid.NewGuid() })], [],
                    [Entry(krenko, 2), Entry(thrun, 0)]),
                Seat(bot, "Bot — Angels", 40, [Hidden(), Hidden()], myLands, [], [Entry(isamaru, 2), Entry(akroma, 1)], grave: [isamaru]),
                [akromaSpell]),
            P(me, "PassPriorityCommand") with { LegalActions = new LegalActionsDto([], [shock.InstanceId], []) });

        // A partner pair side by side in one command zone, one offered. The other is hovered: its
        // note has its own tax and no cost.
        Formats["101b-commander-partners"] = "commander";
        Hovers["101b-commander-partners"] = thrun.InstanceId;
        yield return ("101b-commander-partners",
            Table(Seat(me, "You", 40, [lions], myLands, [isamaru, thrun], [Entry(isamaru, 1), Entry(thrun, 2)]), theirs),
            P(me, "PassPriorityCommand") with
            {
                LegalActions = new LegalActionsDto([], [isamaru.InstanceId], [])
                {
                    CastOptions = [new CastOptionDto("command", isamaru.InstanceId, "Command", "Normal", "{2}{W}", "Cast Isamaru, Hound of Konda")],
                },
            });

        // Commander damage near the line, from two commanders; low life against 40.
        yield return ("102-commander-damage",
            Table(Seat(me, "You", 12, [lions], [akroma, .. myLands], [isamaru], [Entry(isamaru, 3), Entry(akroma, 1)],
                    damage: [new CommanderDamageDto(krenko.InstanceId, 20), new CommanderDamageDto(thrun.InstanceId, 8)]),
                Seat(bot, "Bot — Goblins", 3, [Hidden()], [krenko, thrun, .. botLands], [], [Entry(krenko, 1), Entry(thrun, 1)],
                    damage: [new CommanderDamageDto(akroma.InstanceId, 18)])),
            P(me, "PassPriorityCommand") with { LegalActions = new LegalActionsDto([], [], []) });

        // CR 903.9a (from a graveyard) and 903.9b (instead of a hand), in the engine's words.
        var returning = Table(Seat(me, "You", 40, [lions], myLands, [], [Entry(isamaru, 1)], grave: [isamaru]), theirs);
        yield return ("103-commander-return-graveyard", returning, P(me, "ChooseYesNoCommand") with
        {
            YesNoView = new YesNoViewDto("Put Isamaru, Hound of Konda into the command zone from your graveyard?", SourceCardName: "Isamaru, Hound of Konda"),
        });
        yield return ("103b-commander-return-hand", returning, P(me, "ChooseYesNoCommand") with
        {
            YesNoView = new YesNoViewDto("Put Isamaru, Hound of Konda into the command zone instead of your hand?", SourceCardName: "Isamaru, Hound of Konda"),
        });

        // A larger table (#190): every plate has its own command zone line and damage.
        PlayerDto Far(Guid id, string name, CardSnapshotDto leader, int casts, int damage) =>
            Seat(id, name, 40, [Hidden(), Hidden()], [Land("Forest", "G")], [leader], [Entry(leader, casts)],
                damage: damage == 0 ? [] : [new CommanderDamageDto(isamaru.InstanceId, damage)]);
        // The tallest the left column gets: both full plates hurt by four commanders, the short
        // plates each by one.
        var ezuri = Leader(C("Ezuri, Renegade Leader", "{1}{G}{G}", ["Creature"], 2, 2));
        var talrand = Leader(C("Talrand, Sky Summoner", "{2}{U}{U}", ["Creature"], 2, 2));
        var odric = Leader(C("Odric, Lunarch Marshal", "{3}{W}", ["Creature"], 3, 3));
        PlayerDto Hurt(PlayerDto p) => p with
        {
            CommanderDamage =
            [
                new CommanderDamageDto(krenko.InstanceId, 6), new CommanderDamageDto(ezuri.InstanceId, 3),
                new CommanderDamageDto(talrand.InstanceId, 12), new CommanderDamageDto(odric.InstanceId, 8),
            ],
        };
        yield return ("104-commander-five-seats",
            Table(Hurt(mine), Hurt(theirs), null,
                Far(TableAnn, "Ann", ezuri, 1, 5),
                Far(TableCy, "Cy", talrand, 0, 7),
                Far(TableDee, "Dee", odric, 2, 11)),
            cast);
        // The same table with permanents phased out: no room for chips, so the counts hang on the spheres.
        PlayerDto Away(PlayerDto p) => p with
        {
            PhasedOut = [new PhasedPermanentDto(Guid.NewGuid(), "Hill Giant", false, p.Id, false)],
        };
        yield return ("phased-out-five-commander",
            Table(Away(Hurt(mine)), Away(Hurt(theirs)), null,
                Away(Far(TableAnn, "Ann", ezuri, 1, 5)),
                Away(Far(TableCy, "Cy", talrand, 0, 7)),
                Far(TableDee, "Dee", odric, 2, 11)),
            cast);
    }

    // The extra seats of the table scenes (96 to 99b).
    private static readonly Guid TableAnn = Guid.NewGuid(), TableCy = Guid.NewGuid(), TableDee = Guid.NewGuid();
}
