using Godot;
using Majik.Client.Game.Autoload;
using Majik.Client.Game.Table;
using Majik.Client.Game.Theme;
using Majik.Client.Game.Ui;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Decks;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Decks;
using Majik.Client.Ui.Layout;
using Majik.Client.Ui.Online;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Scenes;

/// <summary>
/// Deck select (Decks.dc.html, #19): your deck from tiles (three key cards, colour pips, archetype,
/// a line on how it plays, card count and mana curve) with a search box and archetype chips; the
/// bot's deck from the same tiles or a random opponent; who goes first; an optional seed; Start.
/// In Commander (#188) the lists are the Commander ones and the number of players is chosen (2 to 5):
/// one deck for every bot, or a mix.
/// Counts, colours and curve come from the deck lists; archetype, description and key cards from
/// <see cref="DeckProfiles"/>. A deck the engine marks not available (#205, engine #4886) is
/// listed greyed with the reason and can't be chosen for either seat (<see cref="DeckOffer"/>).
/// Against the bots a deck list can also be imported (#185, <see cref="ImportDeckModal"/>); it is
/// kept on this computer (<see cref="DeckLibrary"/>) and listed before the built-in decks, for you
/// and for every bot seat, checked again by the engine for this table (<see cref="SavedDeckOffer"/>).
/// The game's format (#183) is chosen from the button beside it; a deck illegal in it is marked with
/// the engine's reason and starts no game. Online (#219) the player has not yet said whether they
/// host or join, so the button is the hosting format, a line says a joined game uses the host's, an
/// illegal deck can still be taken to join with, and no saved deck is offered. A deck with a
/// commander (#186) is kept legal or not, is checked in its own format and opens
/// <see cref="CommanderDeckModal"/>; choosing it chooses that format (#188).
/// </summary>
public partial class DeckSelect : Control
{
    private readonly List<DeckTile> _tiles = new();
    private readonly Dictionary<string, DeckSummary> _summaries = new();
    private readonly List<Button> _chips = new();
    private DeckArchetype? _chip;
    private LineEdit _search = null!;
    private Label _showing = null!;
    private Label _yourDeck = null!;
    private DeckFacts _yourFacts = null!;
    private Label _yourCounts = null!;
    private CurveStrip _yourCurve = null!;
    private Label _botDeck = null!;
    private DeckFacts _botFacts = null!;
    private readonly List<Button> _firstChips = new();
    private HFlowContainer _first = null!;
    private readonly List<Button> _seatChips = new();
    private HBoxContainer _seatRow = null!;
    private Label _eyebrow = null!, _panelTitle = null!, _botHeading = null!;
    private LineEdit _seed = null!;
    private Button _start = null!;
    private Button _viewList = null!, _change = null!, _random = null!, _back = null!;
    private readonly Dictionary<string, DeckRefusals> _refusals = new();
    private Label _yourRefused = null!;
    private Task<(Dictionary<string, DeckSummary> Summaries, Dictionary<string, DeckRefusals> Refusals)>? _loading;
    private readonly Dictionary<string, Task<DeckImportResult>> _checks = new();
    private readonly HashSet<string> _checked = new();
    private Action<SavedDeck>? _botPickerAnswer; // the open bots' picker takes a check's answer
    private Label _fileProblems = null!;
    private VBoxContainer _botLines = null!;
    private IReadOnlyList<DeckAvailability> _decks = [];
    private Label _notice = null!;
    private VBoxContainer _panelRows = null!;
    private Control _youDivider = null!, _botDivider = null!, _seedRow = null!;
    private Button _import = null!;
    private Button _new = null!, _edit = null!;
    private Button _getPrecons = null!;
    private Button _format = null!;
    private GridContainer _grid = null!;

    private static bool ForOnline => Host.DeckMode == DeckSelectMode.Online;

    private static string FormatText => ForOnline ? $"Hosting format: {Host.Format.Name}" : $"Format: {Host.Format.Name}";

    /// <summary>The number of players is chosen: against bots, in a format that seats more than two.</summary>
    private static bool ChoosesSeats => !ForOnline && Host.Format.SeatCounts.Count > 1;

    private static int Bots => Host.TableSize - 1;

    /// <summary>Your choice when it is a saved deck: against the bots only.</summary>
    private static SavedDeck? Mine => ForOnline ? null : Host.Library.Find(Host.ChosenSaved);

    private static string? MineKey => Mine is { } deck ? DeckKey.Saved(deck.Id) : null;

    private string Preferred => Host.Format.HasCommander ? "TasigurValue" : "Burn";

    /// <summary>A deck's name for people: a saved deck's own.</summary>
    private static string NameOf(string key) =>
        DeckKey.IdOf(key) is { } id ? Host.Library.Find(id)?.Name ?? "A deck that is gone" : BuiltInDecks.Label(key);

    /// <summary>The saved decks a bot of this game may be given: those of its kind.</summary>
    private static IEnumerable<SavedDeck> BotSaved() => ForOnline ? []
        : Host.Library.Decks.Where(d => SavedDeckOffer.OtherKind(d, Host.Format) == null);

    private Task<DeckImportResult> CheckOf(SavedDeck deck)
    {
        var format = SavedDeckOffer.CheckFormat(deck, Host.Format);
        return Host.SavedChecks.Of(deck, format, SavedDeckOffer.Seats(format, Host.TableSize));
    }

    private DeckImportResult? Answer(SavedDeck deck) =>
        _checks.GetValueOrDefault(DeckKey.Saved(deck.Id)) is { IsCompletedSuccessfully: true } done ? done.Result : null;

    private bool CheckFailed(SavedDeck deck) => _checks.GetValueOrDefault(DeckKey.Saved(deck.Id)) is { IsFaulted: true };

    private DeckAvailability Offered(SavedDeck deck) => SavedDeckOffer.Of(deck, Answer(deck), Host.Format, CheckFailed(deck));

    // Every deck a seat of this game may have: the built-in ones, the player's of this kind, and
    // yours when it is of the other kind (so that Start says why).
    private IReadOnlyList<DeckAvailability> AllDecks()
    {
        var all = _decks.Concat(BotSaved().Select(Offered)).ToList();
        if (Mine is { } mine && SavedDeckOffer.OtherKind(mine, Host.Format) is { } other) all.Add(other);
        return all;
    }

    // What the bot of seat i plays: its choice, or the default (a mix at a table of more than two).
    private string? BotSeat(int i)
    {
        if (Host.BotSeats.TryGetValue(i, out var chosen)
            && (chosen == null || DeckOffer.CanDeal(_decks, chosen) || BotSaved().Any(d => DeckKey.Saved(d.Id) == chosen)))
            return chosen;
        return Host.TableSize > 2 ? null : DeckOffer.BotChoice(_decks, null, Preferred);
    }

    private IReadOnlyList<string?> Seats() => Enumerable.Range(0, Bots).Select(BotSeat).ToList();

    // Ask for the checks not asked for at this format and table; the answers come in _Process.
    private void CheckSaved()
    {
        _checks.Clear();
        _checked.Clear();
        if (ForOnline) return;
        // The chosen ones first: Start waits for them.
        var chosen = Host.BotSeats.Values.Append(MineKey).ToHashSet();
        foreach (var deck in Host.Library.Decks.OrderBy(d => chosen.Contains(DeckKey.Saved(d.Id)) ? 0 : 1))
            _checks[DeckKey.Saved(deck.Id)] = CheckOf(deck);
    }

    /// <summary>Debug (gallery, scenarios): the availability the screen shows instead of the
    /// engine's, so a scripted screen does not change as cards are proved. Null = the engine's.</summary>
    public static Func<IReadOnlyList<DeckAvailability>>? ScriptedAvailability { get; set; }

    private static SessionHost Host => SessionHost.Instance;

    public override void _Ready()
    {
        ReadDecks();

        AddChild(new TableBackground(Tokens.TableCentre, 0.5f, 0.4f).Full());

        // ── Left: your deck ─────────────────────────────────────────────
        _search = new LineEdit { PlaceholderText = SearchText, ClearButtonEnabled = true }.MinSize(0, 44).Expand();
        _search.TextChanged += _ => Filter();
        var filters = HBox(8, _search);
        foreach (var chip in new DeckArchetype?[] { null, DeckArchetype.Aggro, DeckArchetype.Midrange, DeckArchetype.Control, DeckArchetype.Combo })
        {
            var b = Button(chip?.ToString() ?? "All", V.Chip, () => SetChip(chip), 44);
            b.ToggleMode = true;
            b.ButtonPressed = chip == null;
            b.SetMeta("chip", chip?.ToString() ?? "All");
            _chips.Add(b);
            filters.AddChild(b);
        }

        CheckSaved();
        var grid = _grid = new GridContainer { Columns = 2 }.Expand();
        grid.AddThemeConstantOverride("h_separation", Tokens.DeckGridGap);
        grid.AddThemeConstantOverride("v_separation", Tokens.DeckGridGap);
        BuildTiles();
        _format = Button(FormatText, null, () => OpenFormats(), 44);
        _format.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _import = Button("Import a deck list", null, () => OpenImport(), 44);
        _import.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _import.Visible = Host.DeckMode == DeckSelectMode.Bot;
        _getPrecons = Button(PreconCopy.Button, null, () => OpenPrecons(), 44);
        _getPrecons.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _getPrecons.Visible = Host.DeckMode == DeckSelectMode.Bot;
        _new = Button(BuilderCopy.NewDeck, null, () => OpenBuilder(null), 44);
        _new.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }.Expand(true, true);
        // Room for the selected tile's glow, which the scroll container would otherwise clip.
        var pad = Margin(grid, 20, 16, 20, 16).Expand();
        scroll.AddChild(pad);
        _showing = Label("", V.Muted);
        _fileProblems = Label("", V.Warning, wrap: true);
        _fileProblems.SetMeta("deck_file_problems", true);
        _fileProblems.MouseFilter = MouseFilterEnum.Stop;
        _eyebrow = Label(ForOnline ? "Play online" : "Play against the bot", V.Eyebrow);
        var heading = VBox(6, _eyebrow, Label("Choose your deck", V.Title));
        if (ForOnline) heading.AddChild(Label(OnlineCopy.FormatWhenHosting, V.Sub));
        // The buttons take what the title leaves, on the right, and wrap in a narrow window.
        var actions = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.End, SizeFlagsVertical = SizeFlags.ShrinkEnd }.Expand();
        actions.AddThemeConstantOverride("h_separation", 12);
        actions.AddThemeConstantOverride("v_separation", 8);
        foreach (var action in new[] { _format, _new, _import, _getPrecons }) actions.AddChild(action);
        var left = VBox(18,
            HBox(12, heading, actions),
            filters, scroll, VBox(2, _showing, _fileProblems)).Expand(true, true);

        // ── Right: your match ───────────────────────────────────────────
        _yourDeck = Label("", V.ModalTitle, wrap: true);
        _yourFacts = new DeckFacts();
        _yourCounts = Label("Reading the deck list...", V.Sub, wrap: true);
        _yourCurve = new CurveStrip(panel: true);
        // #52: how many cards of the chosen deck the engine refuses, beside the button that lists
        // them with their reasons (a line of its own would push the panel's foot off a 720p window).
        _yourRefused = Label("", V.Warning);
        _yourRefused.Visible = false;
        _yourRefused.MouseFilter = MouseFilterEnum.Stop; // a label shows its tooltip only when it takes the pointer
        _viewList = Button("View deck list", null, ViewList, 44);
        _viewList.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _edit = Button(BuilderCopy.Edit, null, () => OpenBuilder(Mine?.Id), 44);
        _edit.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _botDeck = Label("", V.ModalTitle);
        _botFacts = new DeckFacts();
        // A saved deck's name can be longer than the panel is wide.
        _botDeck.ClipText = true;
        _botDeck.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _change = Button("Change", null, ChangeBotDeck, 44);
        _random = Button("Random", null, SetRandomBot, 44).Tip("A random deck, picked when the game starts");
        foreach (var b in new Control[] { _change, _random }) b.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;

        _first = new HFlowContainer();
        _first.AddThemeConstantOverride("h_separation", 8);
        _first.AddThemeConstantOverride("v_separation", 8);
        // #188: the number of players, on the panel's title row (the panel has no height to spare).
        _seatRow = HBox(6);
        foreach (var seats in MatchFormat.All.SelectMany(f => f.SeatCounts).Distinct().Order())
        {
            var b = Button(seats.ToString(System.Globalization.CultureInfo.InvariantCulture), V.Chip, () => SetTableSize(seats), 44)
                .Tip(seats == 2 ? "You and 1 bot" : $"You and {seats - 1} bots");
            b.ToggleMode = true;
            b.CustomMinimumSize = new Vector2(44, 44);
            b.SetMeta("seats", seats);
            _seatChips.Add(b);
            _seatRow.AddChild(b);
        }
        _panelTitle = Label("Your match", V.Eyebrow).Expand();
        _seed = new LineEdit { PlaceholderText = "Random", MaxLength = 9 }.MinSize(0, 44).Expand()
            .Tip("The same seed and decks replay the same shuffle");
        _start = Button("Start game", V.Primary, StartGame, Tokens.PrimaryHeight);
        _notice = Label("", V.Sub, wrap: true);
        _notice.SetMeta("deck_notice", true);
        _back = Button("Back to menu", null, () => { Host.DeckMode = DeckSelectMode.Bot; Host.GoTo(Screens.MainMenu); }, 44);
        _botHeading = Label("The bot plays", V.Muted);
        _botLines = VBox(2);
        var botBox = VBox(4, _botHeading, _botDeck, _botFacts, _botLines, Margin(HBox(8, _change, _random), 0, 4, 0, 0));
        var botDivider = Divider();
        var firstBox = VBox(8, Label("Who goes first", V.Muted), _first);
        var seedBox = _seedRow = HBox(10, Label("Seed", V.Muted), _seed);
        _youDivider = Divider();
        _botDivider = botDivider;
        _panelRows = VBox(Tokens.DeckPanelGap,
            HBox(8, _panelTitle, _seatRow),
            VBox(4, Label("You play", V.Muted), _yourDeck, _yourFacts, _yourCounts, _yourCurve, Margin(HBox(12, _viewList, _edit, _yourRefused), 0, 4, 0, 0)),
            _youDivider,
            botBox,
            botDivider,
            firstBox,
            seedBox,
            Spacer(),
            VBox(10, _notice, _start, _back));
        var panel = Panel(V.Log, Margin(_panelRows, 12, 12, 12, 12)).MinSize(Tokens.DeckPanelWidth, 0);

        var columns = HBox(Tokens.DeckColumnGap, left, panel);
        AddChild(Margin(columns, Tokens.DeckMarginX, Tokens.DeckMarginY, Tokens.DeckMarginX, Tokens.DeckMarginY).Full());

        if (Host.DeckMode != DeckSelectMode.Bot)
        {
            // Online: the friend picks their own deck; a coin flip decides who goes first.
            foreach (var c in new Control[] { botBox, botDivider, firstBox, seedBox }) c.Visible = false;
            _start.Text = "Continue with this deck";
        }
        BuildFirstChips();
        Refresh();
        Resized += Refresh; // the panel closes up or opens with the window's height
        Filter();
        LoadDecks();
        (_start.Disabled ? (Control)_search : _start).CallDeferred(Control.MethodName.GrabFocus);
    }

    private string SearchText => $"Search {_decks.Count + (ForOnline ? 0 : Host.Library.Decks.Count)} decks";

    // Reads the lists not read yet, off the main thread: the format decides which kind is listed.
    private void LoadDecks()
    {
        var decks = _decks;
        var names = decks.Select(d => d.Deck).Where(n => !_summaries.ContainsKey(n)).ToList();
        var saved = (ForOnline ? [] : Host.Library.Decks).Where(d => !_summaries.ContainsKey(DeckKey.Saved(d.Id))).ToList();
        if (names.Count + saved.Count == 0) return;
        var scripted = ScriptedAvailability != null;
        _loading = Task.Run(() => (
            names.Select(n => (Key: n, Cards: BuiltInDecks.GetCardNames(n)))
                .Concat(saved.Select(d => (Key: DeckKey.Saved(d.Id),
                    Cards: (IReadOnlyList<string>)d.Main.SelectMany(l => Enumerable.Repeat(l.Name, l.Count)).ToList())))
                .ToDictionary(d => d.Key, d => DeckSummary.From(d.Key, d.Cards, CardInfoService.Shared)),
            // Whatever the format: a deck's unsupported cards do not change with it.
            scripted ? ScriptedRefusals(decks) : ReadRefusals(decks.Where(d => d.IsAvailable && names.Contains(d.Deck)).Select(d => d.Deck).ToList())));
    }

    // Every deck the engine lists, with what it says is left of each and whether it is legal in the
    // format. A remembered choice that is not available any more falls back to one that is.
    private void ReadDecks()
    {
        _decks = ScriptedAvailability?.Invoke() ?? BuiltInDecks.Availabilities(Host.Format);
        var commander = Host.Format.HasCommander;
        Host.ChosenDeck = DeckOffer.Choice(_decks, Host.ChosenDeck, commander ? "AureliaAggro" : "Prowess");
        if (Host.Library.Find(Host.ChosenSaved) == null) Host.ChosenSaved = null;
    }

    // The tiles: the player's own decks first, then the built-in ones.
    private void BuildTiles()
    {
        foreach (var old in _tiles)
        {
            _grid.RemoveChild(old);
            old.QueueFree();
        }
        _tiles.Clear();
        if (!ForOnline)
        {
            foreach (var deck in Host.Library.Decks) AddTile(SavedTile(deck, () => ChooseSaved(deck.Id)), MineKey == DeckKey.Saved(deck.Id));
        }
        foreach (var deck in Listed(_decks))
        {
            var name = deck.Deck;
            AddTile(new DeckTile(name, () => Choose(name), deck), Mine == null && name == Host.ChosenDeck);
        }

        void AddTile(DeckTile tile, bool chosen)
        {
            tile.ButtonPressed = chosen;
            _tiles.Add(tile);
            _grid.AddChild(tile);
            Summarise(tile);
        }
    }

    private void Summarise(DeckTile tile)
    {
        if (_summaries.TryGetValue(tile.Deck, out var s)) tile.SetSummary(s, Refusals(tile.Deck));
    }

    // Another tile of the same deck in the place of one, for an answer that has come in: the rest of
    // the list, the scroll position and the focus stay as they are.
    private void Swap(DeckTile old, DeckTile tile)
    {
        var (grid, at, focused) = (old.GetParent(), old.GetIndex(), old.HasFocus());
        tile.ButtonPressed = old.ButtonPressed;
        tile.Visible = old.Visible;
        grid.RemoveChild(old);
        old.QueueFree();
        grid.AddChild(tile);
        grid.MoveChild(tile, at);
        Summarise(tile);
        if (focused) tile.GrabFocus();
    }

    // A saved deck's tile. Yours is judged in the format choosing it would give the game (#188).
    private DeckTile SavedTile(SavedDeck deck, Action onPressed, bool bot = false)
    {
        var answer = Answer(deck);
        var availability = Offered(deck);
        var commanders = deck.Commanders;
        var cards = commanders.Concat(deck.Main.Where(l => !commanders.Contains(l.Name))
            .OrderByDescending(l => l.Count).Select(l => l.Name)).Take(3).ToList();
        var description = answer is { Format.HasCommander: true } ? CommanderCopy.Names(answer)
            : commanders.Count > 0 ? string.Join(" + ", commanders) : "Your saved deck.";
        var tile = new DeckTile(DeckKey.Saved(deck.Id), onPressed, availability.Illegal == null ? null : availability,
            imported: (deck.Name, cards, description), bot: bot);
        tile.Tag(answer?.Format.HasCommander == true ? answer.CommanderColours : null,
            deck.Format.HasCommander ? deck.Format.Name : "Your deck");
        return tile;
    }

    private DeckRefusals? Refusals(string key)
    {
        if (DeckKey.IdOf(key) is not { } id) return _refusals.GetValueOrDefault(key);
        return Host.Library.Find(id) is { } deck && Answer(deck) is { Refused.Count: > 0 } answer
            ? new DeckRefusals(answer.Refused.Select(r => new RefusedEntry(r.Copies, r.Name, r.Why)).ToList())
            : null;
    }

    /// <summary>The decks in the order the tiles show them: the engine's order, the ones a game can
    /// start with first, then those illegal in the format, then those not available. None is left out.</summary>
    private static IEnumerable<DeckAvailability> Listed(IReadOnlyList<DeckAvailability> decks) =>
        decks.OrderBy(d => !d.IsAvailable ? 2 : d.Illegal != null ? 1 : 0);

    /// <summary>The game's format (#183): the decks are checked again in it.</summary>
    public void SetFormat(MatchFormat format)
    {
        Host.Format = format;
        _format.Text = FormatText;
        ReadDecks();
        CheckSaved();
        _search.PlaceholderText = SearchText;
        BuildTiles();
        BuildFirstChips();
        Refresh();
        Filter();
        LoadDecks();
    }

    /// <summary>The number of players (#188), when the format offers it.</summary>
    public void SetTableSize(int seats)
    {
        Host.TableSize = seats;
        // #4817: a saved deck is checked for the table it will play at.
        CheckSaved();
        BuildTiles();
        BuildFirstChips();
        Refresh();
        Filter();
    }

    // "Coin flip / Me / Bot" for two; "Random / Me / Bot 1 ..." at a larger table.
    private void BuildFirstChips()
    {
        foreach (var old in _firstChips)
        {
            _first.RemoveChild(old);
            old.QueueFree();
        }
        _firstChips.Clear();
        var seats = Host.TableSize;
        var choices = new List<(string Label, int? Seat)> { (seats > 2 ? "Random" : "Coin flip", null), ("Me", 0) };
        choices.AddRange(Enumerable.Range(1, seats - 1).Select(i => (seats == 2 ? "Bot" : $"Bot {i}", (int?)i)));
        foreach (var (label, seat) in choices)
        {
            var b = Button(label, V.Chip, () => SetFirst(seat), 44);
            b.ToggleMode = true;
            b.SetMeta("first", label);
            b.SetMeta("first_seat", seat ?? -1);
            _firstChips.Add(b);
            _first.AddChild(b);
        }
        SetFirst(Host.FirstSeat);
    }

    /// <summary>Open the list of formats; a click on one chooses it.</summary>
    public ModalShell OpenFormats()
    {
        var modal = new ModalShell().Set("Format", ForOnline ? "Choose a hosting format" : "Choose a format",
            ForOnline ? OnlineCopy.FormatWhenHosting : "Every deck must be legal in it. Cards banned or not legal there stop the game.");
        modal.PanelWidth = 560;
        var rows = VBox(8).Expand();
        Button? current = null;
        foreach (var format in ForOnline ? MatchFormat.Online : MatchFormat.All)
        {
            var row = Button(format.Name, V.Chip, () => { SetFormat(format); modal.Close(); _format.CallDeferred(Control.MethodName.GrabFocus); }, 44);
            row.ToggleMode = true;
            row.ButtonPressed = format == Host.Format;
            row.SetMeta("format", format.Id);
            if (format == Host.Format) current = row;
            rows.AddChild(row);
        }
        modal.Body.AddChild(rows);
        modal.AddButton("Cancel", V.Secondary, modal.Close);
        AddChild(modal);
        current?.CallDeferred(Control.MethodName.GrabFocus);
        return modal;
    }

    /// <summary>Debug (autoplay): the format button.</summary>
    public Button FormatButton => _format;

    /// <summary>Debug (autoplay): the row of <paramref name="format"/> in the open format list, or null.</summary>
    public Button? FormatRow(string format) => GetChildren().OfType<ModalShell>().LastOrDefault(m => !m.IsQueuedForDeletion())
        ?.FindChildren("*", "Button", true, false).OfType<Button>()
        .FirstOrDefault(b => b.HasMeta("format") && (string)b.GetMeta("format") == format);

    /// <summary>Debug (autoplay): the button choosing <paramref name="seats"/> players, or null
    /// when the format offers no such table.</summary>
    public Button? SeatChip(int seats) => ChoosesSeats && Host.Format.SeatCounts.Contains(seats)
        ? _seatChips.FirstOrDefault(b => (int)b.GetMeta("seats") == seats) : null;

    /// <summary>Debug (autoplay): why Start is refused with the choices as they stand, or null.</summary>
    public string? Blocked => Plan(0).Blocked;

    public override void _Process(double delta)
    {
        if (_loading is { IsCompleted: true } done)
        {
            _loading = null;
            if (done.IsCompletedSuccessfully)
            {
                foreach (var (k, v) in done.Result.Summaries) _summaries[k] = v;
                foreach (var (k, v) in done.Result.Refusals) _refusals[k] = v;
                foreach (var tile in _tiles)
                    if (_summaries.TryGetValue(tile.Deck, out var s)) tile.SetSummary(s, Refusals(tile.Deck));
                Refresh();
            }
            else
            {
                _yourCounts.Text = "The deck list could not be read.";
            }
        }
        TakeChecks();
    }

    // The answers that have come in: the tiles and the panel say them.
    private void TakeChecks()
    {
        if (_checked.Count == _checks.Count) return;
        var done = _checks.Where(c => c.Value.IsCompleted && !_checked.Contains(c.Key)).ToList();
        if (done.Count == 0) return;
        foreach (var (key, check) in done)
        {
            _checked.Add(key);
            if (check.IsFaulted) GD.PushError($"[decks] a saved deck could not be checked: {check.Exception}");
            if (DeckKey.IdOf(key) is not { } id || Host.Library.Find(id) is not { } deck) continue;
            if (_tiles.FindIndex(t => t.Deck == key) is var at and >= 0)
            {
                var tile = SavedTile(deck, () => ChooseSaved(id));
                Swap(_tiles[at], tile);
                _tiles[at] = tile;
            }
            _botPickerAnswer?.Invoke(deck);
        }
        Refresh();
        Filter();
    }

    // #52: one engine deck check for the cards (main deck and sideboard) of every deck that can be
    // chosen, then each deck's own count and list. A deck that is not available (#205) has its
    // reason and the cards it waits on from the engine's availability instead.
    private static Dictionary<string, DeckRefusals> ReadRefusals(IReadOnlyList<string> names)
    {
        var why = DeckSupport.Unsupported(names.SelectMany(n => BuiltInDecks.GetCardNames(n).Concat(BuiltInDecks.GetSideboardNames(n))))
            .ToDictionary(c => c.Name, c => c.Why, StringComparer.Ordinal);
        return names.ToDictionary(n => n, n => DeckRefusals.From(BuiltInDecks.GetCardNames(n), BuiltInDecks.GetSideboardNames(n), why));
    }

    // A scripted screen (gallery) shows the refused cards its script names, never the engine's of
    // the day, so its pictures do not change as cards are proved.
    private static Dictionary<string, DeckRefusals> ScriptedRefusals(IReadOnlyList<DeckAvailability> decks) =>
        decks.Where(d => d.IsAvailable).ToDictionary(d => d.Deck, d => d.Refused.Count == 0 ? DeckRefusals.None
            : new DeckRefusals(d.Refused.Select(r => new RefusedEntry(r.Copies, r.Name, r.Reason)).ToList()));

    private static Control Divider() => new ColorRect { Color = Tokens.BrassLine, CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore };

    private void SetChip(DeckArchetype? chip)
    {
        _chip = chip;
        for (var i = 0; i < _chips.Count; i++) _chips[i].SetPressedNoSignal((string)_chips[i].GetMeta("chip") == (chip?.ToString() ?? "All"));
        Filter();
    }

    private void Filter()
    {
        var shown = 0;
        foreach (var tile in _tiles)
        {
            tile.Visible = DeckFilter.Matches(tile.Label, tile.Profile, _chip, _search.Text);
            if (tile.Visible) shown++;
        }
        _showing.Text = shown == _tiles.Count ? $"Showing all {shown} decks" : $"Showing {shown} of {_tiles.Count} decks";
        if ((ForOnline ? DeckOffer.CountOnline(_decks) : DeckOffer.Count(_decks.Concat(Host.Library.Decks.Select(Offered)).ToList())) is { Length: > 0 } available)
            _showing.Text += $" · {available}";
        LinkTabRing();
    }

    /// <summary>Tab order: search, chips, the visible tiles in reading order, then the panel
    /// (as on the match screen, one explicit ring rather than tree order).</summary>
    private void LinkTabRing()
    {
        var ring = new List<Control> { _format, _new, _import, _getPrecons, _search };
        ring.AddRange(_chips);
        ring.AddRange(_tiles.Where(t => t.Visible));
        ring.AddRange(_seatChips);
        ring.AddRange([_viewList, _edit, _change, _random]);
        ring.AddRange(_firstChips);
        ring.AddRange([_seed, _start, _back]);
        // A deck that can't be chosen (or a disabled button) is not a stop.
        ring.RemoveAll(c => !c.IsVisibleInTree() || c is BaseButton { Disabled: true });
        for (var i = 0; i < ring.Count; i++)
        {
            ring[i].FocusNext = ring[i].GetPathTo(ring[(i + 1) % ring.Count]);
            ring[i].FocusPrevious = ring[i].GetPathTo(ring[(i - 1 + ring.Count) % ring.Count]);
        }
    }

    /// <summary>Choose your deck. A deck that is not available is not chosen (false); one illegal
    /// in the format is, and Start says why it can't play.</summary>
    public bool Choose(string deck)
    {
        if (DeckKey.IdOf(deck) is { } id) return ChooseSaved(id);
        if (!DeckOffer.CanChoose(_decks, deck)) return false;
        Host.ChosenDeck = deck;
        Host.ChosenSaved = null;
        Press(deck);
        Refresh();
        return true;
    }

    private void Press(string deck)
    {
        foreach (var tile in _tiles) tile.SetPressedNoSignal(tile.Deck == deck);
    }

    // A saved deck may always be chosen, to read why it can't play or to rename or delete it. One of
    // the other kind of format is played in its own (#188): choosing it chooses that format.
    private bool ChooseSaved(string id)
    {
        if (ForOnline || Host.Library.Find(id) is not { } deck) return false;
        Host.ChosenSaved = id;
        if (SavedDeckOffer.OtherKind(deck, Host.Format) != null) SetFormat(deck.Format);
        Press(DeckKey.Saved(id));
        Refresh();
        return true;
    }

    // The deck builder (Commander), on a saved deck or a new one.
    private void OpenBuilder(string? id)
    {
        Host.BuilderDeck = id;
        Host.GoTo(Screens.DeckBuilder);
    }

    /// <summary>Open the import box (#185).</summary>
    public ImportDeckModal OpenImport()
    {
        // The commander marked on the list last kept is kept while the box still holds that list.
        var marks = Host.LastImport is { Format.HasCommander: true } held && held.Text == Host.ImportText
            ? held.Commanders.Select(c => c.Name).ToList()
            : null;
        var seats = SavedDeckOffer.Seats(Host.Format, Host.TableSize);
        var modal = new ImportDeckModal(GetViewportRect().Size, Host.Format, seats, Host.ImportText, marks,
            text => Host.ImportText = text, Keep, OpenInBuilder);
        AddChild(modal);
        return modal;
    }

    /// <summary>Open the precon list (#355566487). Nothing is asked of the network before this.</summary>
    public PreconDecksModal OpenPrecons()
    {
        var (source, added) = Host.Precons;
        var modal = new PreconDecksModal(GetViewportRect().Size, source, Host.Library, added,
            SavedDeckOffer.Seats(MatchFormat.Commander, Host.TableSize), SavedDecksChanged,
            id =>
            {
                _search.Text = "";
                SetChip(null);
                ChooseSaved(id);
                _start.CallDeferred(Control.MethodName.GrabFocus);
            },
            OpenBuilder);
        AddChild(modal);
        return modal;
    }

    // Keep the checked list in the library and choose it.
    private void Keep(DeckImportResult checkedList)
    {
        SavedDeck deck;
        try
        {
            deck = Host.Library.Add(checkedList);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Tell("The deck was not saved", ex.Message);
            return;
        }
        Host.LastImport = checkedList;
        Host.ChosenSaved = deck.Id;
        SavedDecksChanged();
        _search.Text = "";
        SetChip(null);
        ChooseSaved(deck.Id);
        _start.CallDeferred(Control.MethodName.GrabFocus);
    }

    // A new deck of what the list holds, refused and unknown cards included, open in the builder.
    private void OpenInBuilder(DeckImportResult checkedList)
    {
        SavedDeck deck;
        try
        {
            deck = Host.Library.Save(checkedList.ToSavedDeck(), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Tell("The deck was not saved", ex.Message);
            return;
        }
        OpenBuilder(deck.Id);
    }

    // The library changed: ask for what is new, and list it.
    private void SavedDecksChanged()
    {
        _checks.Clear();
        _checked.Clear();
        CheckSaved();
        _search.PlaceholderText = SearchText;
        BuildTiles();
        LoadDecks();
        Refresh();
        Filter();
    }

    private void Tell(string title, string message)
    {
        var modal = new ModalShell().Set("Your decks", title);
        modal.PanelWidth = 560;
        modal.Body.AddChild(Label(message, V.Sub, wrap: true));
        modal.AddButton("Close", V.Secondary, modal.Close);
        AddChild(modal);
        modal.FocusFirstButton();
    }

    // Change the library, say what went wrong, and list it again.
    private void Change(Action change)
    {
        try
        {
            change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Tell("The deck was not changed", ex.Message);
        }
        SavedDecksChanged();
    }

    // Rename and Delete on a saved deck's list view.
    private void AddDeckButtons(ModalShell modal, string id)
    {
        modal.AddButton("Rename", V.Secondary, () => { modal.Close(); OpenRename(id); });
        modal.AddButton("Delete", V.Secondary, () => { modal.Close(); OpenDelete(id); });
        modal.AddButton(BuilderCopy.Duplicate, V.Secondary, () =>
        {
            modal.Close();
            if (Host.Library.Find(id) is { } deck) Copy(deck);
            _viewList.CallDeferred(Control.MethodName.GrabFocus);
        });
        AddCopyText(modal, () => Host.Library.Find(id));
    }

    // A second deck with the same cards, listed and chosen.
    private void Copy(SavedDeck deck)
    {
        SavedDeck? copy = null;
        Change(() => copy = Host.Library.Duplicate(deck));
        if (copy != null) ChooseSaved(copy.Id);
    }

    private static void AddCopyText(ModalShell modal, Func<SavedDeck?> deck)
    {
        Button? button = null;
        button = modal.AddButton(BuilderCopy.CopyText, V.Secondary, () =>
        {
            if (deck() is not { } held) return;
            ClipboardText.Copy(DeckListWriter.Write(held));
            button!.Text = BuilderCopy.CopiedText;
        });
    }

    private void OpenRename(string id)
    {
        if (Host.Library.Find(id) is not { } deck) return;
        var modal = new ModalShell().Set("Your decks", "Rename the deck");
        modal.PanelWidth = 560;
        var box = new LineEdit { Text = deck.Name, MaxLength = DeckLibrary.MaxNameLength }.MinSize(0, 44).Expand();
        void Save()
        {
            if (DeckName.Clean(box.Text).Length == 0) return;
            modal.Close();
            Change(() => Host.Library.Rename(id, box.Text));
            _viewList.CallDeferred(Control.MethodName.GrabFocus);
        }
        box.TextSubmitted += _ => Save();
        modal.Body.AddChild(box);
        modal.AddButton("Cancel", V.Secondary, modal.Close);
        modal.AddButton("Save name", V.Primary, Save);
        AddChild(modal);
        box.CallDeferred(Control.MethodName.GrabFocus);
        box.CallDeferred(LineEdit.MethodName.SelectAll);
    }

    private void OpenDelete(string id)
    {
        if (Host.Library.Find(id) is not { } deck) return;
        var modal = new ModalShell().Set("Your decks", "Delete this deck?");
        modal.PanelWidth = 560;
        modal.Body.AddChild(Label($"{deck.Name} will be deleted from this computer. This can't be undone.", V.Sub, wrap: true));
        modal.AddButton("Keep it", V.Secondary, modal.Close);
        modal.AddButton("Delete the deck", V.Primary, () =>
        {
            modal.Close();
            Change(() => Host.Library.Delete(id));
            _start.CallDeferred(Control.MethodName.GrabFocus);
        });
        AddChild(modal);
        modal.FocusFirstButton();
    }

    /// <summary>Debug (autoplay): the buttons a click-driven import presses.</summary>
    public Button ImportButton => _import;

    /// <summary>Debug (autoplay).</summary>
    public Button StartButton => _start;

    /// <summary>Debug (autoplay).</summary>
    public LineEdit SeedBox => _seed;

    /// <summary>Debug (autoplay): the open import box, or null.</summary>
    public ImportDeckModal? ImportBox => GetChildren().OfType<ImportDeckModal>().LastOrDefault(m => !m.IsQueuedForDeletion());

    /// <summary>Choose the bots' deck: every bot's, or that of seat <paramref name="seat"/> (0 =
    /// Bot 1). A deck that can't be dealt is not chosen (false).</summary>
    public bool SetBotDeck(string deck, int? seat = null)
    {
        if (!DeckOffer.CanDeal(AllDecks(), deck)) return false;
        if (seat is { } one) Host.BotSeats[one] = deck;
        else Host.SetBots(deck);
        Refresh();
        return true;
    }

    /// <summary>Debug (autoplay): why <paramref name="deck"/> can't be chosen.</summary>
    public string WhyNot(string deck) =>
        AllDecks().FirstOrDefault(d => d.Deck == deck) is { } d ? DeckOffer.Detail(d) : "no such deck";

    /// <summary>Random opponents: the decks are picked when the game starts.</summary>
    public void SetRandomBot()
    {
        Host.SetBots(null);
        Refresh();
    }

    /// <summary>Who plays first (CR 103.1): null = drawn from the seed, else the chosen seat's
    /// index (0 = you). A seat the table does not have is no choice.</summary>
    public void SetFirst(int? seat)
    {
        if (seat >= Host.TableSize) seat = null;
        Host.FirstSeat = seat;
        foreach (var b in _firstChips) b.SetPressedNoSignal((int)b.GetMeta("first_seat") == (seat ?? -1));
    }

    private void Refresh()
    {
        var all = AllDecks();
        var any = DeckOffer.Available(all).Count > 0;
        // Start only deals decks the engine marks available and legal; with none there is no game, and
        // the line above the button says why (or that one deck plays both seats, or that online this
        // one can be joined with but not hosted).
        var plan = Plan(0);
        var notice = plan.Blocked ?? plan.Notice ?? "";
        var many = !ForOnline && Host.TableSize > 2;
        var seats = Seats();
        var apart = many && seats.Distinct().Count() > 1;
        // That line, and the player count, must not push the buttons off a short window: the curve
        // gives way to them.
        var tight = (notice.Length > 0 || ChoosesSeats) && IsInsideTree() && GetViewportRect().Size.Y
            < (notice.Length > 0 && ChoosesSeats ? Tokens.DeckPanelShortSeats : Tokens.DeckPanelShort);
        // A line for each bot takes the room of a long reason: the deck's tile and its list say it all.
        if (tight && ChoosesSeats && apart && plan.Blocked != null && YourIllegal() is { } refusedDeck)
            notice = $"{refusedDeck.Headline}. View deck list says why.";
        if (!ForOnline) _eyebrow.Text = many ? "Play against bots" : "Play against the bot";
        _panelTitle.Text = ChoosesSeats ? "Players" : "Your match";
        _seatRow.Visible = ChoosesSeats;
        foreach (var b in _seatChips) b.SetPressedNoSignal((int)b.GetMeta("seats") == Host.TableSize);
        _botHeading.Text = many ? "The bots play" : "The bot plays";
        var mine = Mine;
        if (mine != null)
        {
            var answer = Answer(mine);
            var summary = _summaries.GetValueOrDefault(DeckKey.Saved(mine.Id));
            var illegal = YourIllegal();
            _yourDeck.Text = mine.Name;
            if (mine.Format.HasCommander)
            {
                _yourFacts.Set(answer?.CommanderColours ?? summary?.Colours, mine.Format.Name);
                var names = answer != null ? CommanderCopy.Names(answer) : string.Join(" + ", mine.Commanders);
                _yourCounts.Text = tight ? names : $"{names}\n{summary?.CountsLine}";
            }
            else
            {
                _yourFacts.Set(summary?.Colours, profile: null);
                _yourCounts.Text = summary?.CountsLine ?? "Reading the deck list...";
            }
            _yourCurve.Set(tight ? null : summary?.Curve);
            ShowMark(illegal, illegal == null ? null : Refusals(DeckKey.Saved(mine.Id)));
        }
        else if (Host.ChosenDeck is { } you)
        {
            _yourDeck.Text = BuiltInDecks.Label(you);
            var summary = _summaries.GetValueOrDefault(you);
            _yourFacts.Set(summary?.Colours, DeckProfiles.For(you));
            _yourCounts.Text = summary?.CountsLine ?? "Reading the deck list...";
            _yourCurve.Set(tight ? null : summary?.Curve);
            ShowMark(YourIllegal(), _refusals.GetValueOrDefault(you));
        }
        else
        {
            _yourDeck.Text = "No deck";
            _yourFacts.SetText("");
            _yourCounts.Text = "";
            _yourCurve.Set(null);
            ShowMark(null, null);
        }
        ShowBots(all, any, apart, ForOnline ? null : seats[0]);
        _notice.Text = notice;
        _notice.Visible = notice.Length > 0;
        _panelRows.AddThemeConstantOverride("separation", tight ? Tokens.DeckPanelGapShort : Tokens.DeckPanelGap);
        // A short window with the player count has no height for everything: the dividers give way
        // too, and while Start is blocked the seed does (there is no game to seed). Start and Back
        // stay on screen at five players with the longest reason (gallery 89s).
        var squeezed = tight && ChoosesSeats;
        _youDivider.Visible = !squeezed;
        _botDivider.Visible = !squeezed && !ForOnline;
        _seedRow.Visible = !ForOnline && !(squeezed && plan.Blocked != null);
        _start.Disabled = !plan.CanStart;
        // The builder makes and changes Commander decks, for a game against the bots. In another
        // format the button says so; the deck it makes brings its format with it.
        _new.Visible = !ForOnline;
        _new.Text = Host.Format == MatchFormat.Commander ? BuilderCopy.NewDeck : BuilderCopy.NewCommanderDeck;
        _edit.Visible = mine?.Format == MatchFormat.Commander;
        _viewList.Disabled = mine != null ? mine.Format.HasCommander && Answer(mine) == null && !CheckFailed(mine) : Host.ChosenDeck == null;
        _change.Disabled = _random.Disabled = !any;
        var broken = Host.DeckMode == DeckSelectMode.Bot ? Host.Library.Problems : [];
        _fileProblems.Visible = broken.Count > 0;
        _fileProblems.Text = broken.Count switch
        {
            0 => "",
            1 => $"1 saved deck file can't be read: {broken[0].File}. It is left as it is.",
            _ => $"{broken.Count} saved deck files can't be read. They are left as they are.",
        };
        _fileProblems.TooltipText = string.Join('\n', broken.Select(p => $"{p.File}: {p.Why}"));
        if (IsInsideTree()) LinkTabRing();
    }

    // Why no game starts with your deck; null when one does.
    private IllegalInFormat? YourIllegal() => Mine is { } mine
        ? (SavedDeckOffer.OtherKind(mine, Host.Format) ?? Offered(mine)).Illegal
        : _decks.FirstOrDefault(d => d.Deck == Host.ChosenDeck)?.Illegal;

    // The bots' decks in the panel: one deck or a mix for all of them, else a line for each seat.
    private void ShowBots(IReadOnlyList<DeckAvailability> all, bool any, bool apart, string? first)
    {
        foreach (var old in _botLines.GetChildren())
        {
            _botLines.RemoveChild(old);
            old.QueueFree();
        }
        _botLines.Visible = apart;
        _botDeck.Visible = _botFacts.Visible = !apart;
        var many = !ForOnline && Host.TableSize > 2;
        if (apart)
        {
            foreach (var (seat, i) in Seats().Select((seat, i) => (seat, i)))
            {
                var line = Label($"Bot {i + 1} · {(seat == null ? MixLabel : NameOf(seat))}", V.Sub);
                line.ClipText = true;
                line.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                line.SetMeta("bot_seat", i);
                _botLines.AddChild(line);
            }
            return;
        }
        if (!ForOnline && first == null && any)
        {
            _botDeck.Text = many ? MixLabel : "Random opponent";
            _botFacts.SetText("Picked when the game starts");
        }
        else if (first != null)
        {
            _botDeck.Text = NameOf(first);
            if (DeckKey.IsSaved(first)) _botFacts.Set(_summaries.GetValueOrDefault(first)?.Colours, profile: null);
            else _botFacts.Set(_summaries.GetValueOrDefault(first)?.Colours, DeckProfiles.For(first));
        }
        else
        {
            _botDeck.Text = "No deck";
            _botFacts.SetText("");
        }
    }

    // The mark beside "View deck list": the format's refusal first, else the unsupported cards (#52).
    private void ShowMark(IllegalInFormat? illegal, DeckRefusals? refused)
    {
        _yourRefused.Text = illegal?.Headline ?? refused?.Badge ?? "";
        _yourRefused.TooltipText = illegal != null ? string.Join('\n', illegal.Problems) : refused?.Line ?? "";
        _yourRefused.Visible = illegal != null || refused is { Any: true };
    }

    /// <summary>What Start does with the choices as they stand.</summary>
    private DeckStart Plan(int seed) => Host.DeckMode == DeckSelectMode.Online
        ? DeckOffer.StartOnline(_decks, Host.ChosenDeck)
        : DeckOffer.Start(AllDecks(), MineKey ?? Host.ChosenDeck, Seats(), seed, NameOf);

    // The bots' picker. At a table of more than two, chips say whose deck is chosen: every bot's
    // (a click chooses and closes), or one seat's (it goes on to the next).
    private void ChangeBotDeck()
    {
        var many = Host.TableSize > 2;
        var modal = new ModalShell().Set(many ? "The bots play" : "The bot plays", many ? "Choose the bots' decks" : "Choose the bot's deck");
        modal.PanelWidth = Mathf.Min(980, GetViewportRect().Size.X - 64);
        var grid = new GridContainer { Columns = 2 }.Expand();
        grid.AddThemeConstantOverride("h_separation", Tokens.DeckGridGap);
        grid.AddThemeConstantOverride("v_separation", Tokens.DeckGridGap);

        int? seat = null;
        var chips = new List<Button>();
        var tiles = new List<(string? Deck, DeckTile Tile)>();
        DeckTile Mix(bool own) => new(null, () => Pick(null), randomLabel: many ? MixLabel : null, bot: true, ownDecks: own);
        DeckTile Own(SavedDeck deck) => SavedTile(deck, () => Pick(DeckKey.Saved(deck.Id)), bot: true);
        void Show()
        {
            var seats = Seats();
            // What the seat in hand has; for all the bots, what they share.
            var shared = seat is { } one ? seats[one] : seats.Distinct().Count() == 1 ? seats[0] : "";
            foreach (var (deck, tile) in tiles) tile.SetPressedNoSignal(deck == shared);
            for (var i = 0; i < chips.Count; i++) chips[i].SetPressedNoSignal(i == (seat ?? -1) + 1);
        }
        void Pick(string? deck)
        {
            if (seat is not { } one)
            {
                if (deck == null) SetRandomBot();
                else SetBotDeck(deck);
                modal.Close();
                return;
            }
            if (deck == null)
            {
                Host.BotSeats[one] = null;
                Refresh();
            }
            else SetBotDeck(deck, one);
            if (one + 1 >= Bots) modal.Close();
            else
            {
                seat = one + 1;
                Show();
            }
        }

        var saved = BotSaved().ToList();
        var random = Mix(saved.Count > 0);
        tiles.Add((null, random));
        foreach (var deck in saved) tiles.Add((DeckKey.Saved(deck.Id), Own(deck)));
        foreach (var deck in Listed(_decks))
        {
            var name = deck.Deck;
            tiles.Add((name, new DeckTile(name, () => Pick(name), deck, bot: true)));
        }
        foreach (var (key, tile) in tiles)
        {
            grid.AddChild(tile);
            if (key != null) Summarise(tile);
        }
        // Opened while the saved decks are still being checked: each is offered once it is.
        void Answered(SavedDeck deck)
        {
            var at = tiles.FindIndex(t => t.Deck == DeckKey.Saved(deck.Id));
            if (at < 0) return;
            var tile = Own(deck);
            Swap(tiles[at].Tile, tile);
            tiles[at] = (tiles[at].Deck, tile);
        }
        _botPickerAnswer = Answered;
        modal.TreeExiting += () => { if (_botPickerAnswer == Answered) _botPickerAnswer = null; };

        if (Bots > 1)
        {
            var row = new HFlowContainer();
            row.AddThemeConstantOverride("h_separation", 8);
            foreach (var choice in new int?[] { null }.Concat(Enumerable.Range(0, Bots).Select(i => (int?)i)))
            {
                // Not "Bot 1": that is a choice of who goes first, behind this box.
                var label = choice is { } i ? $"For bot {i + 1}" : "For all bots";
                var chip = Button(label, V.Chip, () => { seat = choice; Show(); }, 44);
                chip.ToggleMode = true;
                chip.SetMeta("bot_chip", choice ?? -1);
                chips.Add(chip);
                row.AddChild(chip);
            }
            modal.Body.AddChild(row);
        }
        Show();

        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }
            .MinSize(0, Mathf.Min(560, GetViewportRect().Size.Y - (Bots > 1 ? Tokens.BotPickerChromeSeats : Tokens.BotPickerChrome)));
        scroll.AddChild(Margin(grid, 16, 12, 16, 12).Expand());
        modal.Body.AddChild(scroll);
        modal.AddButton(Bots > 1 ? "Done" : "Cancel", V.Secondary, modal.Close);
        AddChild(modal);
        // Focus the current choice, so Enter keeps it and arrows move from it.
        var current = tiles.Select(t => t.Tile).FirstOrDefault(t => t.ButtonPressed) ?? random;
        current.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void ViewList()
    {
        if (Mine is not { } deck) ShowDeckList(Host.ChosenDeck!);
        else if (deck.Format.HasCommander && !CheckFailed(deck)) ShowCommanderList(deck);
        else ShowSavedList(deck);
    }

    // The commander first (#186); a card marked there is checked at once, kept and listed.
    private void ShowCommanderList(SavedDeck deck)
    {
        if (Answer(deck) is not { } answer) return;
        var seats = SavedDeckOffer.Seats(deck.Format, Host.TableSize);
        var (id, held) = (deck.Id, deck);
        var modal = new CommanderDeckModal(GetViewportRect().Size, answer,
            marks => DeckImport.Check(deck, deck.Format, seats, marks),
            changed => Change(() => held = Host.Library.Update(held, changed)));
        AddDeckButtons(modal, id);
        AddChild(modal);
    }

    private void ShowSavedList(SavedDeck deck)
    {
        var modal = new ModalShell();
        modal.PanelWidth = Tokens.SavedListWidth;
        var summary = _summaries.GetValueOrDefault(DeckKey.Saved(deck.Id));
        modal.Set("Deck list", deck.Name, summary?.CountsLine ?? "");
        var lines = (summary?.Entries.Select(e => Line(e.Count, e.Name)) ?? deck.Main.Select(l => Line(l.Count, l.Name))).ToList();
        if (deck.Sideboard.Count > 0)
            lines.AddRange(new[] { "", "Sideboard" }.Concat(deck.Sideboard.Select(l => Line(l.Count, l.Name))));
        var text = new RichTextLabel { BbcodeEnabled = false, FitContent = true, SelectionEnabled = true, Text = string.Join("\n", lines) };
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }.MinSize(0, Mathf.Min(460, GetViewportRect().Size.Y - Tokens.ImportChrome));
        var list = VBox(14).Expand();
        AddIllegal(list, Offered(deck).Illegal);
        list.AddChild(text);
        scroll.AddChild(Margin(list, 0, 0, 12, 0).Expand());
        modal.Body.AddChild(scroll);
        modal.AddButton("Close", V.Secondary, modal.Close);
        AddDeckButtons(modal, deck.Id);
        AddChild(modal);
        modal.FocusFirstButton();
    }

    private void ShowDeckList(string deck)
    {
        var modal = new ModalShell();
        modal.PanelWidth = 560;
        var summary = _summaries.TryGetValue(deck, out var s) ? s : null;
        modal.Set("Deck list", BuiltInDecks.Label(deck), summary?.CountsLine ?? "");
        var text = new RichTextLabel { BbcodeEnabled = false, FitContent = true, SelectionEnabled = true };
        var lines = summary?.Entries.Select(e => Line(e.Count, e.Name)) ?? BuiltInDecks.GetCardNames(deck).GroupBy(n => n).Select(g => Line(g.Count(), g.Key));
        text.Text = string.Join("\n", lines);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }.MinSize(0, 460);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var list = VBox(14).Expand();
        // #183: why the format refuses the deck, every reason, comes before everything else.
        AddIllegal(list, _decks.FirstOrDefault(d => d.Deck == deck)?.Illegal);
        // #52: the cards a game refuses come first, each with what it is missing.
        if (_refusals.GetValueOrDefault(deck) is { Any: true } refused)
        {
            var section = VBox(6, Label(refused.Heading, V.Warning), Label(DeckRefusals.Explanation, V.Sub, wrap: true)).Expand();
            section.SetMeta("refused", refused.Copies);
            foreach (var e in refused.Entries)
                section.AddChild(VBox(0, Label(e.Line, null, wrap: true), Label(e.Why, V.Sub, wrap: true)).Expand());
            list.AddChild(section);
            list.AddChild(Divider());
        }
        list.AddChild(text);
        scroll.AddChild(Margin(list, 0, 0, 12, 0).Expand());
        modal.Body.AddChild(scroll);
        modal.AddButton("Close", V.Secondary, modal.Close);
        // The builder makes Commander decks only.
        if (!ForOnline && BuiltInDecks.AllCommanderNames.Contains(deck))
        {
            modal.AddButton(BuilderCopy.ChangeACopy, V.Secondary, () =>
            {
                modal.Close();
                SavedDeck? copy = null;
                Change(() => copy = Host.Library.Duplicate(BuiltInDecks.AsSaved(deck)));
                if (copy != null) OpenBuilder(copy.Id);
            });
        }
        AddChild(modal);
        modal.FocusFirstButton();
    }

    // The random choice at a table of more than two.
    private const string MixLabel = "A mix of decks";

    // A deck list line, with what the format says of the card (#183).
    private static string Line(int count, string name) =>
        DeckLegality.CardNote(name, Host.Format) is { } note ? $"{count}  {name}  ·  {note}" : $"{count}  {name}";

    private static void AddIllegal(VBoxContainer list, IllegalInFormat? illegal)
    {
        if (illegal == null) return;
        var section = VBox(6, Label(illegal.Headline, V.Warning, wrap: true)).Expand();
        section.SetMeta("illegal", illegal.Problems.Count);
        foreach (var problem in illegal.Problems) section.AddChild(Label(problem, null, wrap: true));
        list.AddChild(section);
        list.AddChild(Divider());
    }

    /// <summary>Start with the chosen decks, first player and seed (random when the box is empty).</summary>
    public void StartGame()
    {
        var seed = int.TryParse(_seed.Text.Trim(), out var n) ? n : System.Random.Shared.Next(1, 1_000_000);
        // Never a deck that is not available, by button, Space or a script: no plan, no game.
        var plan = Plan(seed);
        if (!plan.CanStart) return;
        if (Host.DeckMode == DeckSelectMode.Online) { Host.PrepareOnline(plan.PlayerDeck!); return; }
        // A saved deck goes in as the list the engine's check made for this table, never otherwise.
        SeatDeck Seat(string key) => DeckKey.IdOf(key) is { } id
            ? SeatDeck.Own(Answer(Host.Library.Find(id)!)!.Deck!)
            : new SeatDeck(key);
        var options = LocalGameOptions.Table("You", Seat(plan.PlayerDeck!), plan.BotDecks.Select(Seat).ToList(), seed);
        Host.StartLocalGame(options with { FirstSeat = Host.FirstSeat, Format = Host.Format });
    }

    /// <summary>Debug/autoplay: start with an explicit seed.</summary>
    public void StartGame(int seed)
    {
        _seed.Text = seed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        StartGame();
    }

    /// <summary>The deck lists and the engine's deck check (#52) have been read: every tile shows
    /// its counts, curve and refused cards.</summary>
    public bool Loaded => _loading == null;

    /// <summary>Debug (gallery): choose the first deck holding cards the engine refuses (#52) and
    /// open its deck list; returns its name, or "" when no deck has any.</summary>
    public string OpenRefusedDeckList()
    {
        var deck = DeckOffer.Available(_decks).FirstOrDefault(n => _refusals.GetValueOrDefault(n) is { Any: true });
        if (deck == null || !Choose(deck)) return "";
        ShowDeckList(deck);
        return deck;
    }

    /// <summary>Debug (gallery): open the chosen deck's list.</summary>
    public void OpenChosenDeckList() => ShowDeckList(Host.ChosenDeck!);

    /// <summary>Debug (autoplay): the key of the deck called <paramref name="name"/>: a built-in
    /// one's name, or a saved deck's.</summary>
    public string KeyOf(string name) => Host.Library.Decks.FirstOrDefault(d => d.Name == name) is { } saved ? DeckKey.Saved(saved.Id) : name;

    /// <summary>Debug (gallery): "View deck list" for whatever is chosen, an imported deck too.</summary>
    public void OpenHeldDeckList() => ViewList();

    /// <summary>Debug (scenarios): the deck lists are read and no open box is checking a list.</summary>
    public bool Settled => Loaded && _checks.Values.All(c => c.IsCompleted) && _checked.Count == _checks.Count
        && !GetChildren().OfType<ImportDeckModal>().Any(m => m.Busy)
        && !GetChildren().OfType<CommanderDeckModal>().Any(m => m.Busy)
        && !GetChildren().OfType<PreconDecksModal>().Any(m => m.Busy);

    /// <summary>Debug (gallery): show the bot's deck picker.</summary>
    public void OpenBotDeckPicker() => ChangeBotDeck();

    /// <summary>Debug (gallery): filter by an archetype chip.</summary>
    public void FilterBy(DeckArchetype? chip) => SetChip(chip);

    /// <summary>Debug (gallery): focus the <paramref name="steps"/>-th control of the Tab ring
    /// from the search box, following the ring's links as Tab does; returns the ring's labels.</summary>
    public IReadOnlyList<string> WalkTabRing(int steps)
    {
        var seen = new List<string>();
        Control c = _search;
        for (var i = 0; i <= steps; i++)
        {
            seen.Add(c switch { DeckTile t => t.Label, Button b => b.Text, LineEdit l => l.PlaceholderText, _ => c.Name });
            if (i < steps) c = c.GetNode<Control>(c.FocusNext);
        }
        c.GrabFocus();
        return seen;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } key) return;
        var modal = GetChildren().OfType<ModalShell>().LastOrDefault(m => !m.IsQueuedForDeletion());
        if (key.Keycode == Key.Escape)
        {
            if (modal != null) modal.Close();
            else Host.GoTo(Screens.MainMenu);
            GetViewport().SetInputAsHandled();
        }
        // Space is the primary action, as on the match screen (not while typing in a box).
        else if (key.Keycode == Key.Space && modal == null && GetViewport().GuiGetFocusOwner() is not LineEdit)
        {
            StartGame();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Input(InputEvent e)
    {
        // An open modal keeps Tab inside it.
        if (e is InputEventKey { Pressed: true, Keycode: Key.Tab } tab && GetChildren().OfType<ModalShell>().LastOrDefault(m => !m.IsQueuedForDeletion()) is { } modal
            && GetViewport().GuiGetFocusOwner() is { } owner && !modal.IsAncestorOf(owner))
        {
            modal.FocusWrap(!tab.ShiftPressed);
            GetViewport().SetInputAsHandled();
        }
    }
}

/// <summary>One deck as a tile (mockup <c>.deck</c>): three key cards fanned at the left, the
/// name, colour pips and archetype, a line on how it plays, its card count and mana curve. A null
/// deck is the random tile ("Random opponent", or "A mix of decks" at a larger table).</summary>
public partial class DeckTile : Button
{
    private readonly DeckFacts _facts = new();
    private readonly Label _count;
    private readonly Label _refused = UiKit.Label("", V.Warning);
    private readonly CurveStrip _curve = new(panel: false);
    private readonly Control _fan = new() { MouseFilter = MouseFilterEnum.Ignore };

    public string Deck { get; }
    public string Label { get; }

    /// <summary>A tile of the bots' picker.</summary>
    public bool ForBot { get; }
    public DeckProfile? Profile { get; }

    /// <summary>What the engine says is left of the deck; null for "Random opponent".</summary>
    public DeckAvailability? Availability { get; }

    /// <summary>The deck is listed but can't be chosen (the engine marks it not available).</summary>
    public bool Unavailable => Availability is { IsAvailable: false };

    // No game starts with it: not available, or illegal in the format (#183).
    private readonly bool _refusedDeck;

    /// <summary>The words beside a saved deck's pips ("Commander", "Your deck"), and the pips
    /// when the tile's summary is not to give them (a commander's colour identity).</summary>
    public void Tag(string? colours, string tag)
    {
        _colours = colours;
        _tag = tag;
        _facts.Set(colours, tag);
    }

    private string? _colours, _tag;

    /// <param name="bot">A tile of the bot's picker: a deck illegal in the format can't be chosen
    /// there. In your own picker it can, so that its list says why.</param>
    /// <param name="ownDecks">The random tile draws on the player's saved decks too.</param>
    public DeckTile(string? deck, Action onPressed, DeckAvailability? availability = null,
        (string Label, IReadOnlyList<string> Cards, string Description)? imported = null, bool bot = false,
        string? randomLabel = null, bool ownDecks = false)
    {
        Availability = availability;
        ForBot = bot;
        var illegal = availability?.Illegal;
        _refusedDeck = availability != null && (!availability.IsAvailable || illegal != null);
        Deck = deck ?? "";
        Label = imported?.Label ?? (deck == null ? randomLabel ?? "Random opponent" : BuiltInDecks.Label(deck));
        Profile = deck == null || imported != null ? null : DeckProfiles.For(deck);
        var keyCards = imported?.Cards ?? Profile?.KeyCards;
        ThemeTypeVariation = V.Tile;
        ToggleMode = true;
        FocusMode = FocusModeEnum.All;
        CustomMinimumSize = new Vector2(0, Tokens.DeckTileHeight);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Pressed += onPressed;
        SetMeta("deck", Deck);
        // Not available: greyed (the disabled tile, its key cards dimmed), not clickable, not a
        // Tab stop; the reason and the count are on the tile.
        Disabled = Unavailable || (bot && illegal != null);
        if (Disabled) FocusMode = FocusModeEnum.None;

        _fan.CustomMinimumSize = new Vector2(Tokens.DeckFanWidth, 0);
        if (keyCards != null)
        {
            // Added last to first, so the first (most characteristic) card is drawn on top.
            for (var i = keyCards.Count - 1; i >= 0; i--)
            {
                var card = new CardNode { Zone = BoardZone.Modal, KeyboardFocusable = false };
                card.MouseFilter = MouseFilterEnum.Ignore;
                // No P/T or loyalty badge: at thumbnail size they only crowd the fan.
                card.SetFace(CardFace.FromName(keyCards[i], CardInfoService.Shared) with { PowerToughness = null, Loyalty = null });
                if (_refusedDeck) card.SetLook(CardGlow.None, dim: true);
                var mid = (keyCards.Count - 1) / 2f;
                var tilt = (i - mid) * Tokens.DeckThumbTilt;
                card.MoveTo(new Placement(new Box(4 + i * Tokens.DeckThumbStep, 22 + Mathf.Abs(i - mid) * 5,
                    Tokens.DeckThumb.X, Tokens.DeckThumb.Y), tilt, 0), false);
                _fan.AddChild(card);
            }
        }
        else if (deck == null)
        {
            // Three card backs fanned like the key cards: any deck.
            for (var i = 2; i >= 0; i--)
            {
                var back = new TextureRect
                {
                    Texture = Paints.CardBack(Tokens.DeckThumb, Tokens.FrameRadius / Tokens.CardHand.X),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.Scale,
                    Position = new Vector2(4 + i * Tokens.DeckThumbStep, 22 + Mathf.Abs(i - 1) * 5),
                    Size = Tokens.DeckThumb,
                    PivotOffset = Tokens.DeckThumb / 2,
                    RotationDegrees = (i - 1) * Tokens.DeckThumbTilt,
                    MouseFilter = MouseFilterEnum.Ignore,
                };
                _fan.AddChild(back);
            }
        }

        var name = UiKit.Label(Label, V.DeckName);
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        // A deck the format refuses says the engine's reason where it would say how it plays.
        var description = illegal != null
            ? UiKit.Label(DeckOffer.Problems(availability!), V.Warning, wrap: true)
            : UiKit.Label(imported?.Description ?? Profile?.Description ?? (deck != null ? ""
                : ownDecks ? "Any deck listed here that can play, picked when the game starts." : "Any of the built-in decks, picked when the game starts."), V.Sub, wrap: true);
        description.MaxLinesVisible = Tokens.DeckDescriptionLines;
        // A saved deck's name and the engine's reason are not ours to shorten: show that there is more.
        description.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        description.SizeFlagsVertical = SizeFlags.ExpandFill;
        _count = _refusedDeck ? UiKit.Label(DeckOffer.Reason(availability!), V.Sub) : UiKit.Label("", V.Muted);
        if (_refusedDeck)
        {
            _count.SetMeta(illegal != null ? "deck_illegal" : "deck_unavailable", Deck);
            _curve.Set(null);
            TooltipText = $"{Label}: {DeckOffer.Detail(availability!)}";
        }
        if (deck != null) _facts.Set(null, Profile);
        else _facts.Visible = false;
        _refused.Visible = false;
        var bottom = HBox(10, _count, _curve, _refused);
        bottom.Alignment = BoxContainer.AlignmentMode.Begin;
        var text = VBox(4, name, _facts, description, bottom).Expand(true, true);
        var row = HBox(8, _fan, text);
        row.MouseFilter = MouseFilterEnum.Ignore;
        foreach (var c in new Control[] { text, bottom, _facts }) c.MouseFilter = MouseFilterEnum.Ignore;
        var margin = Margin(row, 10, 12, 14, 12).Full();
        AddChild(margin);
    }

    /// <summary>How many of its cards the engine refuses, as the tile shows it (0 for none; audit, tests).</summary>
    public int RefusedCopies { get; private set; }

    public void SetSummary(DeckSummary s, DeckRefusals? refused = null)
    {
        if (_tag != null) _facts.Set(_colours ?? s.Colours, _tag);
        else _facts.Set(s.Colours, Profile);
        if (_refusedDeck) return; // the tile keeps its reason; the curve of a deck you can't play is noise
        _count.Text = $"{s.CardCount} cards";
        _curve.Set(s.Curve);
        // #52: a deck holding cards the engine refuses is marked with their count.
        RefusedCopies = refused?.Copies ?? 0;
        _refused.Text = refused?.Badge ?? "";
        _refused.Visible = refused is { Any: true };
        TooltipText = (refused?.Line is { } line ? line + "\n" : "") +$"{Label}: {s.CountsLine}\nMana curve (0 to 6+): {string.Join(" · ", s.Curve)}";
    }
}

/// <summary>Colour pips and the archetype tag on one line ("{U}{R}  AGGRO").</summary>
public partial class DeckFacts : HBoxContainer
{
    private readonly ManaPips _pips = new() { PipSize = Tokens.DeckPip };
    private readonly Label _tag = UiKit.Label("", V.Eyebrow);

    public DeckFacts()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AddThemeConstantOverride("separation", 10);
        _pips.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        AddChild(_pips);
        AddChild(_tag);
    }

    /// <summary>Pips for <paramref name="colours"/> ("UR"; empty = colourless; null = not read
    /// yet) and the profile's archetype.</summary>
    public void Set(string? colours, DeckProfile? profile)
    {
        _pips.SetCost(colours == null ? "" : colours.Length == 0 ? "{C}" : string.Concat(colours.Select(c => $"{{{c}}}")));
        _tag.Text = profile?.Archetype.ToString() ?? "";
        _tag.ThemeTypeVariation = V.Eyebrow;
    }

    /// <summary>Pips for <paramref name="colours"/> and a word beside them ("Commander").</summary>
    public void Set(string? colours, string tag)
    {
        Set(colours, profile: null);
        _tag.Text = tag;
    }

    public void SetText(string text)
    {
        _pips.SetCost("");
        _tag.Text = text;
        _tag.ThemeTypeVariation = V.Sub;
    }
}

/// <summary>The mana curve as bars (nonland cards at mana value 0 and up, the last bar "or more"),
/// scaled to the tallest bucket; in the panel with the values under the bars.</summary>
public partial class CurveStrip : Control
{
    private readonly bool _panel;
    private IReadOnlyList<int>? _curve;

    public CurveStrip(bool panel, int buckets = DeckSummary.CurveBuckets)
    {
        _panel = panel;
        MouseFilter = MouseFilterEnum.Ignore;
        var n = buckets;
        var bar = panel ? Tokens.CurveBarPanel : Tokens.CurveBar;
        var gap = panel ? Tokens.CurveGapPanel : Tokens.CurveGap;
        var h = panel ? Tokens.CurveHeightPanel + Tokens.FontBodyMin + 6 : Tokens.CurveHeightTile;
        CustomMinimumSize = new Vector2(n * bar + (n - 1) * gap, h);
        SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
    }

    public void Set(IReadOnlyList<int>? curve)
    {
        _curve = curve;
        Visible = curve != null;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_curve == null) return;
        var bar = _panel ? Tokens.CurveBarPanel : Tokens.CurveBar;
        var gap = _panel ? Tokens.CurveGapPanel : Tokens.CurveGap;
        var height = _panel ? Tokens.CurveHeightPanel : Tokens.CurveHeightTile;
        var max = Math.Max(1, _curve.Max());
        var font = GetThemeDefaultFont();
        for (var i = 0; i < _curve.Count; i++)
        {
            var x = i * (bar + gap);
            var h = _curve[i] == 0 ? 2 : Mathf.Max(3, height * _curve[i] / max);
            DrawRect(new Rect2(x, height - h, bar, h), _curve[i] == 0 ? Tokens.CurveEmpty : Tokens.CurveFill);
            if (_panel)
            {
                var label = i == _curve.Count - 1 ? $"{i}+" : i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var w = font.GetStringSize(label, HorizontalAlignment.Left, -1, Tokens.FontBodyMin).X;
                DrawString(font, new Vector2(x + (bar - w) / 2, height + 4 + Tokens.FontBodyMin), label,
                    HorizontalAlignment.Left, -1, Tokens.FontBodyMin, Tokens.TextFaint);
            }
        }
    }
}
