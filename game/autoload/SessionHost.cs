using Godot;
using Majik.Client.Game.Debug;
using Majik.Client.Game.Theme;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Precons;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Session.Online;
using Majik.Client.Session.Online.Lobbies;
using Majik.Client.Ui;
using Majik.Client.Ui.Layout;
using Majik.Client.Ui.Online;

namespace Majik.Client.Game.Autoload;

/// <summary>What deck select starts: a game against the bot, or the Play online screen.</summary>
public enum DeckSelectMode { Bot, Online }

/// <summary>Screen scene paths.</summary>
public static class Screens
{
    public const string MainMenu = "res://scenes/MainMenu.tscn";
    public const string DeckSelect = "res://scenes/DeckSelect.tscn";
    public const string Loading = "res://scenes/Loading.tscn";
    public const string Match = "res://scenes/Match.tscn";
    public const string Lobby = "res://scenes/Lobby.tscn";
    public const string PlayOnline = "res://scenes/PlayOnline.tscn";
    public const string DeckBuilder = "res://scenes/DeckBuilder.tscn";
}

/// <summary>How a game ended, kept for the game-over screen after the session is gone.</summary>
/// <param name="SafetyNet">The engine's loop safety net ended the game (its message): a draw, but an engine fault.</param>
/// <param name="Recap">The final blow and the game's counts, from the events (#20).</param>
public sealed record MatchResult(EndedMessage Ended, MatchView FinalView, IReadOnlyList<LogEntry> Log, LocalGameOptions Options,
    string? SafetyNet = null, GameRecap? Recap = null, bool Online = false, string? ConnectionText = null);

/// <summary>
/// Autoload. Owns the one live game: starts it off the main thread behind the loading screen,
/// creates the <see cref="MatchViewModel"/> on the main thread (which then owns it), pumps it
/// every frame, and disposes the session when the match screen is left or the window closes.
/// </summary>
public partial class SessionHost : Node
{
    private readonly List<Task> _disposals = new();
    private Task<LocalGameSession>? _starting;
    private bool _abandonStart;
    private bool _quitting;

    public static SessionHost Instance { get; private set; } = null!;

    public CommandLine Args { get; private set; } = CommandLine.Parse([]);

    public ClientSettings Settings { get; private set; } = new();

    /// <summary>The live session, or null outside a match.</summary>
    public IGameSession? Session { get; private set; }

    /// <summary>The live view model (main-thread owned), or null outside a match.</summary>
    public MatchViewModel? ViewModel { get; private set; }

    /// <summary>Options of the current or last game.</summary>
    public LocalGameOptions? Options { get; private set; }

    /// <summary>Set when starting a game failed.</summary>
    public string? StartError { get; private set; }

    /// <summary>The client cannot run (a file of the engine is missing or damaged): the loading
    /// screen shows <see cref="StartError"/>, and every way out ends with exit code 1.</summary>
    public bool StartFailed { get; private set; }

    public bool IsStarting => _starting != null;

    /// <summary>The last finished game.</summary>
    public MatchResult? LastResult { get; private set; }

    // The choices are kept per kind of deck list (60-card, Commander), so changing the format and
    // back keeps them.
    private readonly string?[] _chosenDeck = new string?[2];
    private readonly Dictionary<int, string?>[] _botSeats = [new(), new()];
    private int Kind => Format.HasCommander ? 1 : 0;

    /// <summary>The most bot seats a table has.</summary>
    public const int MostBots = Majik.Core.Api.GameFacade.MaxSeats - 1;

    /// <summary>Your built-in deck choice on the deck-select screen (kept between visits).</summary>
    public string? ChosenDeck
    {
        get => _chosenDeck[Kind];
        set => _chosenDeck[Kind] = value;
    }

    /// <summary>The player's own decks on this computer (<c>user://decks</c>). Automated runs hold
    /// them in memory unless given <c>--decks-dir=</c>, and never see the player's.</summary>
    public DeckLibrary Library { get; private set; } = new(null);

    /// <summary>The engine's checks of the saved decks.</summary>
    public SavedDeckChecks SavedChecks { get; } = new();

    /// <summary>Your choice is this saved deck, not <see cref="ChosenDeck"/>; null when it is a
    /// built-in one.</summary>
    public string? ChosenSaved { get; set; }

    /// <summary>The saved deck the deck builder opens; null for a new one.</summary>
    public string? BuilderDeck { get; set; }

    /// <summary>The last imported list as it was checked, so the import box keeps its marks.</summary>
    public DeckImportResult? LastImport { get; set; }

    /// <summary>The text left in the import box.</summary>
    public string ImportText { get; set; } = "";

    /// <summary>What has been chosen for each bot seat (0 = Bot 1): a deck, or null for "a mix". A
    /// seat with no entry has the screen's default.</summary>
    public Dictionary<int, string?> BotSeats => _botSeats[Kind];

    /// <summary>Every bot plays <paramref name="deck"/>; null gives every bot "a mix".</summary>
    public void SetBots(string? deck)
    {
        for (var i = 0; i < MostBots; i++) BotSeats[i] = deck;
    }

    // A run nobody is at: it never sees the player's files and never reaches the network.
    private bool Automated => Args.Has("autoplay") || Args.Has("gallery") || Args.Has("scenario-host") || Args.Has("cue-benchmark");

    private PreconSource? _precons;
    private AddedPrecons? _addedPrecons;

    /// <summary>The precon deck lists of MTGJSON (<c>user://cache/precon</c>), made when the player
    /// first asks for them. <c>--offline</c> serves only saved files. An automated run is offline
    /// unless given <c>--precon-source=</c> (debug), and keeps files in <c>--precon-cache=</c>.</summary>
    public (PreconSource Source, AddedPrecons Added) Precons
    {
        get
        {
            if (_precons != null) return (_precons, _addedPrecons!);
            var cache = Args.Get("precon-cache") is { Length: > 0 } dir ? dir
                : Automated ? Path.Combine(Path.GetTempPath(), "majik-automated-precons")
                : ProjectSettings.GlobalizePath("user://cache/precon");
            HttpMessageHandler? folder = null;
#if DEBUG
            if (Args.Get("precon-source") is { Length: > 0 } source) folder = new PreconFolderHandler(source);
#endif
            _precons = new PreconSource(cache, folder) { Offline = folder == null && (Automated || Args.Has("offline")) };
            return (_precons, _addedPrecons = new AddedPrecons(cache));
        }
    }

    /// <summary>Read the saved decks again from where this run keeps them.</summary>
    public void OpenLibrary()
    {
        var automated = Automated;
        Library = new DeckLibrary(Args.Get("decks-dir") is { Length: > 0 } dir ? dir
            : automated ? null : ProjectSettings.GlobalizePath("user://decks"));
        foreach (var problem in Library.Problems) GD.PushWarning($"[decks] {problem.File}: {problem.Why}");
    }

    private MatchFormat _format = MatchFormat.Modern;

    /// <summary>The format of the games started or hosted here (#183), as chosen on deck select.
    /// A joined game is in its host's format. Online, a format that cannot be hosted reads as
    /// Modern (Commander online is a later stage).</summary>
    public MatchFormat Format
    {
        get => DeckMode == DeckSelectMode.Online && !MatchFormat.Online.Contains(_format) ? MatchFormat.Modern : _format;
        set => _format = value;
    }

    private int _tableSize = 2;

    /// <summary>How many players a game against bots has, you included (#188): the choice, when
    /// the format offers it.</summary>
    public int TableSize
    {
        get => Format.SeatCounts.Contains(_tableSize) ? _tableSize : Format.SeatCounts[0];
        set => _tableSize = value;
    }

    /// <summary>The seat that plays first, as chosen on deck select: 0 = you, 1 upward = the bots,
    /// null = drawn from the seed (CR 103.1).</summary>
    public int? FirstSeat { get; set; }

    public MatchAudio CueAudio { get; private set; } = null!;

    public override void _Ready()
    {
        Instance = this;
        Args = CommandLine.Parse(OS.GetCmdlineUserArgs());
        Settings = Automated ? new ClientSettings() : ClientSettings.Load();
        OpenLibrary();
        Settings.ReduceMotionChanged += RefreshCardMotion;
        if (Args.Has("reduce-motion")) Settings.ReduceMotion = true;
        Table.CardNode.FreezeCues = Args.Has("freeze-cues");
        if (Args.Has("golden")) Golden();
#if DEBUG
        else if (Args.Has("scenario-host")) Steady(input: true);
#endif
        GetTree().Root.Theme = NightglassTheme.Build();
        GetTree().AutoAcceptQuit = false;
        GetTree().Root.MinSize = new Vector2I(1024, 640);
        // Space is the match screen's primary action; keep it from also pressing the focused button.
        foreach (var e in InputMap.ActionGetEvents("ui_accept"))
            if (e is InputEventKey { Keycode: Key.Space } or InputEventKey { PhysicalKeycode: Key.Space })
                InputMap.ActionEraseEvent("ui_accept", e);

        // Load the engine's files before the menu can open a screen that reads cards.
        try { _ = BuildIdentity.CardPool; }
        catch (Exception ex)
        {
            StartFailed = true;
            StartError = StartFailure.Message(ex);
            GD.PushError($"Game start failed: {StartError} {ex}");
        }
        if (!StartFailed) AddParts();
        else if (Automated) CallDeferred(MethodName.Quit, 1); // nobody is there to press Quit

        if (Args.Get("resolution") is { } res && res.Split('x') is [var w, var h]
            && int.TryParse(w, out var wi) && int.TryParse(h, out var hi))
            GetTree().Root.Size = new Vector2I(wi, hi);
        // A person's run (no debug mode, no --resolution) opens at the remembered or default size (#39).
        _personal = !Args.Has("autoplay") && !Args.Has("gallery") && !Args.Has("scenario-host") && !Args.Has("golden") && !Args.Has("cue-benchmark") && Args.Get("resolution") == null;
        if (_personal) RestoreWindow();
        GetTree().Root.SizeChanged += ApplyScale;
        ApplyScale();
    }

    // What needs the engine: the card pool, the card images and sounds, and the debug drivers.
    private void AddParts()
    {
        // The card pool is the slow part of the first game start; warm it while the menu shows.
        _ = Task.Run(() =>
        {
            try { CardInfoService.Shared.Preload(); }
            catch (Exception ex) { GD.PushWarning($"Card pool preload failed: {ex.Message}"); }
        });

        AddChild(new CardImages());
        CueAudio = new MatchAudio();
        AddChild(CueAudio);
        if (Args.Has("autoplay")) AddChild(new Autoplay());
        if (Args.Has("gallery")) AddChild(new Gallery());
        var benchmark = Args.Get("cue-benchmark");
        if (benchmark is "on" or "off")
            AddChild(new CueBenchmark(benchmark == "on"));
#if DEBUG
        if (Args.Has("scenario-host")) AddChild(new ScenarioHost());
#endif
        // Debug: --msaa=0|2|4|8 overrides the project's 2D MSAA (before/after anti-aliasing checks).
        if (Args.Get("msaa") is { } msaa && int.TryParse(msaa, out var samples))
            GetTree().Root.Msaa2D = samples switch { 2 => Viewport.Msaa.Msaa2X, 4 => Viewport.Msaa.Msaa4X, 8 => Viewport.Msaa.Msaa8X, _ => Viewport.Msaa.Disabled };
        Majik.Client.Game.Table.CardNode.BakeOff = Args.Has("no-bake");
        if (Args.Get("motion") is { Length: > 0 } motionDir) AddChild(new MotionRecorder(motionDir));
        if (Args.Get("audit") is { Length: > 0 } auditDir)
            AddChild(new VisualRecorder(auditDir, Args.Get("audit-layer") ?? (Args.Has("gallery") ? "gallery" : "live")));
    }

    private bool _personal;

    /// <summary>#39: the remembered window (size, maximised or full screen), else 1920x1080 when the
    /// display fits it, else the largest supported size that fits.</summary>
    private void RestoreWindow()
    {
        var screen = DisplayServer.WindowGetCurrentScreen();
        var usable = DisplayServer.ScreenGetUsableRect(screen);
        var (w, h) = WindowPlacement.Initial(usable.Size.X, usable.Size.Y, Settings.WindowSize);
        var root = GetTree().Root;
        root.Size = new Vector2I(w, h);
        root.Position = usable.Position + (usable.Size - root.Size) / 2;
        root.Mode = Settings.WindowMode switch
        {
            "maximized" => Window.ModeEnum.Maximized,
            "fullscreen" => Window.ModeEnum.Fullscreen,
            _ => Window.ModeEnum.Windowed,
        };
    }

    /// <summary>Remember the window as the player leaves it (on quit).</summary>
    public void RememberWindow()
    {
        if (!_personal) return;
        var root = GetTree().Root;
        Settings.WindowMode = root.Mode switch
        {
            Window.ModeEnum.Maximized => "maximized",
            Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen => "fullscreen",
            _ => "windowed",
        };
        if (root.Mode == Window.ModeEnum.Windowed) Settings.WindowSize = (root.Size.X, root.Size.Y);
        Settings.Save();
    }

    /// <summary>F11 and Alt+Enter toggle full screen (#39).</summary>
    public override void _Input(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.Keycode == Key.F11 || (key.Keycode is Key.Enter or Key.KpEnter && key.AltPressed))
        {
            var root = GetTree().Root;
            root.Mode = root.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen
                ? _beforeFullscreen
                : Remember(root.Mode);
            GetViewport().SetInputAsHandled();
        }
    }

    private Window.ModeEnum _beforeFullscreen = Window.ModeEnum.Windowed;

    private Window.ModeEnum Remember(Window.ModeEnum mode)
    {
        _beforeFullscreen = mode == Window.ModeEnum.Maximized ? mode : Window.ModeEnum.Windowed;
        return Window.ModeEnum.Fullscreen;
    }

    /// <summary>
    /// <c>--golden</c> (with <c>--gallery</c>): deterministic captures for the golden-image compare.
    /// Refuses to run online (baselines must never hold card art); every card is a text frame;
    /// no motion (pulses, tweens), cues frozen at their peak; the real mouse is ignored (no hover);
    /// 1440x900 unless <c>--resolution</c> says otherwise.
    /// </summary>
    public static bool IsGolden { get; private set; }

    /// <summary>The wall clock for anything drawn on screen (a fixed time in golden mode, so
    /// captures do not change with the time of day).</summary>
    public static DateTime Now => IsGolden ? new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Local) : DateTime.Now;

    private void Golden()
    {
        if (Args.Get("online") == "")
        {
            GD.PrintErr("[golden] refused: golden captures run offline only (baselines must never contain card art).");
            CallDeferred(MethodName.Quit, 2);
            return;
        }
        IsGolden = true;
        Steady(input: false);
    }

    /// <summary>The steady look of golden captures and UI scenario tests: text-only cards, no
    /// motion, cues frozen at their peak, a fixed window size; <paramref name="input"/> false also
    /// ignores the real mouse (no stray hover).</summary>
    private void Steady(bool input)
    {
        CardImages.TextOnly = true;
        Settings.ReduceMotion = true;
        Table.CardNode.FreezeCues = true;
        if (!input) GetTree().Root.GuiDisableInput = true;
        if (Args.Get("resolution") == null) GetTree().Root.Size = new Vector2I(1440, 900);
        GD.Print($"[steady] text-only cards, no motion{(input ? "" : ", input off")}; fonts: {(DirAccess.DirExistsAbsolute("res://assets/fonts") ? "project fonts" : "Godot's default font (project fonts absent)")}");
    }

    /// <summary>
    /// The sizing rule (#39, <see cref="UiScale"/>): the logical canvas is the window divided by a
    /// factor (1, 4/3, 3/2 or 2 at or above 1920x1080; 1 below; h/800, not below 0.9, under 800 px
    /// tall). The base size is the window itself, so the stretch is 1 and the factor exact. Card and
    /// column sizes follow the canvas (<see cref="BoardSizes"/>) and the face bake follows the factor.
    /// </summary>
    private void ApplyScale()
    {
        var root = GetTree().Root;
        var size = root.Size;
        if (size.X <= 0 || size.Y <= 0) return;
        var s = UiScale.For(size.X, size.Y);
        if (root.ContentScaleSize != size) root.ContentScaleSize = size;
        if (!Mathf.IsEqualApprox(root.ContentScaleFactor, s.Factor)) root.ContentScaleFactor = s.Factor;
        Tokens.ApplySizes(BoardSizes.For(s.LogicalWidth, s.LogicalHeight), s.Factor);
        Table.CardNode.SetBakeScale(UiScale.BakeScale(s.Factor), GetTree());
    }

    public void GoTo(string scene) => CallDeferred(MethodName.ChangeScene, scene);

    private void ChangeScene(string scene)
    {
        var err = GetTree().ChangeSceneToFile(scene);
        if (err != Error.Ok) GD.PushError($"Could not open {scene}: {err}");
    }

    /// <summary>Start a local game against bots; shows the loading screen, then the match.</summary>
    public void StartLocalGame(LocalGameOptions options)
    {
        EndMatch();
        Options = options;
        StartError = null;
        _abandonStart = false;
        _starting = Task.Run(() => LocalGameSession.Start(options));
        // Every deck's images, fetched while the engine starts; the match waits for them up to
        // ImageWait, then starts anyway and late images pop in as they arrive.
        ImageNames = DeckImageNames(options);
        _images = CardImages.Instance?.Prefetch(ImageNames) ?? Task.CompletedTask;
        _imageDeadline = Time.GetTicksMsec() + (ulong)ImageWait.TotalMilliseconds;
        GoTo(Screens.Loading);
    }

    /// <summary>Which game deck select starts: against the bot, hosting or joining a friend.</summary>
    public DeckSelectMode DeckMode { get; set; } = DeckSelectMode.Bot;

    /// <summary>The live online game's link (null for a game against the bot).</summary>
    public IOnlineStatus? Online { get; private set; }

    /// <summary>True when this computer hosts the online game.</summary>
    public bool IsOnlineHost { get; private set; }

    /// <summary>The live online game is someone else's: its format is theirs, not <see cref="Format"/>.</summary>
    public bool IsJoinedGame => Online != null && !IsOnlineHost;

    /// <summary>Waiting for a friend (the lobby shows its invite).</summary>
    public OnlineHost? Hosting { get; private set; }

    /// <summary>A join in progress.</summary>
    public Task<RemoteGameSession>? Joining { get; private set; }

    /// <summary>Why hosting or joining failed, for the lobby.</summary>
    public string? OnlineError { get; private set; }

    /// <summary>The game is public or private through the lobby service (set while hosting one).</summary>
    public LobbyVisibility? HostingVisibility { get; private set; }

    /// <summary>A lobby is being opened for the game (the lobby screen says so).</summary>
    public bool OpeningLobby => _opening != null;

    /// <summary>Whose game is being joined, when known (a public game's host).</summary>
    public string? JoiningHostName { get; private set; }

    /// <summary>The deck chosen for online play.</summary>
    public string? OnlineDeck => _onlineDeck;

    private string? _onlineDeck;
    private Task<OnlineHost>? _opening;
    private CancellationTokenSource? _openingStop;
    private CancellationTokenSource? _joiningStop;
    // The live game's lobby link when it was joined through a lobby (left when the game ends).
    private LobbyGuestTransport? _gameLink;

    // The host of the last online game: after the game it may still be waiting for a guest who was
    // away at the end (it stops by itself). A new hosted game or quitting stops it at once.
    private OnlineHost? _lastHost;

    /// <summary>Show the Play online screen with <paramref name="deck"/> chosen.</summary>
    public void PrepareOnline(string deck)
    {
        EndMatch();
        CancelOnline();
        _onlineDeck = deck;
        GoTo(Screens.PlayOnline);
    }

    /// <summary>Join the game a pasted online invite (<c>majik://eos/...</c>) names, through the
    /// lobby service, and show the lobby screen. Returns why the text is not an invite (an address
    /// included), or null when the join started.</summary>
    public string? StartJoining(string inviteText)
    {
        if (!LobbyInvite.TryParse(inviteText, out var invite, out var error)) return error;
        if (Joining != null) return null;
        JoinLobby(invite!.LobbyId, invite.Code, hostName: null);
        return null;
    }

    /// <summary>Join a public game from the list.</summary>
    public void StartJoiningLobby(LobbyListing listing) => JoinLobby(listing.LobbyId, listing.Code, listing.HostName);

    private void JoinLobby(string lobbyId, string code, string? hostName)
    {
        EndMatch();
        CancelOnline();
        IsOnlineHost = false;
        JoiningHostName = hostName;
        var backend = OnlineServices.GetBackendAsync();
        var name = Settings.OnlineName;
        var deck = _onlineDeck!;
        var stop = new CancellationTokenSource();
        _joiningStop = stop;
        var link = new TaskCompletionSource<LobbyGuestTransport>(TaskCreationOptions.RunContinuationsAsynchronously);
        Joining = Task.Run(async () =>
        {
            var b = await backend.ConfigureAwait(false);
            if (b == null)
            {
                link.TrySetCanceled();
                throw new OnlineConnectException(OnlineServices.UnavailableReason ?? OnlineCopy.LobbyInviteNeedsLobbies);
            }
            var transport = new LobbyGuestTransport(b, lobbyId, TimeProvider.System, OnlineCopy.NoLongerAvailable, OnlineCopy.EpicUnreachable);
            link.TrySetResult(transport);
            return await OnlineGuest.JoinAsync(transport, code, name, deck, ct: stop.Token).ConfigureAwait(false);
        });
        _joiningLinkTask = link.Task;
        ShowLobby();
    }

    private Task<LobbyGuestTransport>? _joiningLinkTask;

    /// <summary>Host a public or private game through the lobby service; the lobby screen says
    /// "Opening your game…" until the lobby is up, then shows the wait (and a private game's invite).</summary>
    public void StartHostingLobby(LobbyVisibility v)
    {
        EndMatch();
        CancelOnline();
        _lastHost?.StopLingering();
        IsOnlineHost = true;
        HostingVisibility = v;
        var backend = OnlineServices.GetBackendAsync();
        var name = Settings.OnlineName;
        var deck = _onlineDeck!;
        var format = Format;
        var code = JoinCode.New();
        var stop = new CancellationTokenSource();
        _openingStop = stop;
        _opening = Task.Run(async () =>
        {
            // No lobby is opened for a game that could not start (#183).
            try { OnlineHost.CheckHostDeck(deck, format); }
            catch (IllegalDeckException ex) { throw new OnlineConnectException(ex.Message, ex); }
            var b = await backend.ConfigureAwait(false)
                ?? throw new OnlineConnectException(OnlineServices.UnavailableReason ?? OnlineCopy.EpicUnreachable);
            LobbyHostTransport transport;
            try { transport = await LobbyHostTransport.CreateAsync(b, v, name, code, TimeProvider.System, stop.Token, line => GD.PrintErr(line)).ConfigureAwait(false); }
            catch (ArgumentException ex) { throw new OnlineConnectException(OnlineCopy.NameNeeded, ex); }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw new OnlineConnectException(OnlineCopy.EpicUnreachable, ex); }
            return OnlineHost.Start(new HostSettings(name, deck, Code: transport.Invite.Code)
                { Format = format, Diagnostics = line => GD.PrintErr(line) }, transport);
        });
        GoTo(Screens.Lobby);
    }

    /// <summary>Shows the lobby screen unless it is showing.</summary>
    private void ShowLobby()
    {
        if (GetTree().CurrentScene?.SceneFilePath != Screens.Lobby) GoTo(Screens.Lobby);
    }

    /// <summary>Stop hosting or joining (before a game started).</summary>
    public void CancelOnline()
    {
        OnlineError = null;
        if (Hosting is { } h) Track(h.DisposeAsync().AsTask());
        Hosting = null;
        if (_opening is { } opening)
        {
            _openingStop?.Cancel();
            Track(opening.ContinueWith(t => t.IsCompletedSuccessfully ? t.Result.DisposeAsync().AsTask() : Task.CompletedTask, TaskScheduler.Default).Unwrap());
        }
        _opening = null;
        _openingStop = null;
        _joiningStop?.Cancel();
        _joiningStop = null;
        if (Joining is { } j)
        {
            var link = _joiningLinkTask;
            Track(j.ContinueWith(async t =>
            {
                if (t.IsCompletedSuccessfully) await t.Result.DisposeAsync().ConfigureAwait(false);
                if (link is { IsCompletedSuccessfully: true }) await link.Result.DisposeAsync().ConfigureAwait(false);
            }, TaskScheduler.Default).Unwrap());
        }
        else if (_joiningLinkTask is { IsCompletedSuccessfully: true } done) Track(done.Result.DisposeAsync().AsTask());
        Joining = null;
        _joiningLinkTask = null;
    }

    private void PumpOnline()
    {
        if (_opening is { IsCompleted: true } opened)
        {
            _opening = null;
            _openingStop = null;
            if (opened.IsCompletedSuccessfully) Hosting = opened.Result;
            else OnlineError = opened.Exception?.GetBaseException() is OnlineConnectException oce ? oce.Message : OnlineCopy.EpicUnreachable;
        }
        if (Hosting?.GameStarted is { IsCompleted: true } started && Session == null && _ready == null)
        {
            _lastHost = Hosting;
            Hosting = null;
            if (started.IsCompletedSuccessfully)
            {
                var g = started.Result;
                BeginOnline(g.HostSession, g.Status, new LocalGameOptions(Settings.OnlineName, _onlineDeck!, g.GuestDeck, 0) { Format = g.Format });
            }
        }
        if (Joining is { IsCompleted: true } joining)
        {
            Joining = null;
            var link = _joiningLinkTask is { IsCompletedSuccessfully: true } l ? l.Result : null;
            _joiningLinkTask = null;
            _joiningStop = null;
            if (joining.IsCompletedSuccessfully)
            {
                var s = joining.Result;
                _gameLink = link;
                BeginOnline(s, s, new LocalGameOptions(Settings.OnlineName, _onlineDeck!, s.HostDeck, 0) { Format = s.Format });
            }
            else
            {
                // A refused or failed join leaves the lobby it joined.
                if (link != null) Track(link.DisposeAsync().AsTask());
                OnlineError = joining.Exception?.GetBaseException() is { } ex && ex is OnlineRefusedException or OnlineConnectException
                    ? ex.Message : "Could not join the game.";
            }
        }
    }

    private void BeginOnline(IGameSession session, IOnlineStatus status, LocalGameOptions options)
    {
        Options = options;
        Online = status;
        StartError = null;
        _abandonStart = false;
        ImageNames = DeckImageNames(options);
        _images = CardImages.Instance?.Prefetch(ImageNames) ?? Task.CompletedTask;
        _imageDeadline = Time.GetTicksMsec() + (ulong)ImageWait.TotalMilliseconds;
        _ready = session;
        GoTo(Screens.Loading);
    }

    /// <summary>Use an already-built session (the debug gallery's scripted sessions).</summary>
    public void Attach(IGameSession session, LocalGameOptions options)
    {
        EndMatch();
        Options = options;
        Session = session;
        ViewModel = new MatchViewModel(session, CardInfoService.Shared);
        GoTo(Screens.Match);
    }

    /// <summary>How long the loading screen waits for card images; --await-images (design review)
    /// waits for all of them.</summary>
    public static TimeSpan ImageWait => Instance?.Args.Has("await-images") == true ? TimeSpan.FromSeconds(300) : TimeSpan.FromSeconds(12);

    // Every seat's deck, and the back face of every double-faced card in them (#176).
    private static IReadOnlyList<string> DeckImageNames(LocalGameOptions options) =>
        CardInfoService.Shared.WithBackFaces(
            options.PlayerCardNames.Concat(Enumerable.Range(0, options.OtherDecks.Count).SelectMany(options.OtherCardNames)));

    /// <summary>The card names of the match being started (for the loading screen's progress).</summary>
    public IReadOnlyList<string> ImageNames { get; private set; } = [];

    private Task _images = Task.CompletedTask;
    private ulong _imageDeadline;
    private IGameSession? _ready;

    /// <summary>The engine is ready and the match waits for card images.</summary>
    public bool WaitingForImages => _ready != null;

    /// <summary>Leave the loading screen before the game is ready.</summary>
    public void AbandonStart() => _abandonStart = true;

    private double _uptime;

    public override void _Process(double delta)
    {
        // Quit has disposed what there was; nothing may open a screen while the old ones are released.
        if (_quitting) return;

        // Debug: "--quit-after-s=N" takes the same path as closing the window.
        _uptime += delta;
        if (Args.Get("quit-after-s") is { } q && double.TryParse(q, System.Globalization.CultureInfo.InvariantCulture, out var limit) && _uptime > limit)
        {
            GD.Print($"[host] quit-after-s reached with a session {(Session == null ? "absent" : "live")}; closing.");
            Quit(0);
        }

        if (_starting is { IsCompleted: true } starting)
        {
            _starting = null;
            if (starting.IsFaulted || starting.IsCanceled)
            {
                StartError = starting.Exception?.GetBaseException().Message ?? "The game could not start.";
                GD.PushError($"Game start failed: {starting.Exception}");
            }
            else if (_abandonStart)
            {
                Track(starting.Result.DisposeAsync().AsTask());
            }
            else _ready = starting.Result;
        }
        if (_ready != null && (_abandonStart || _images.IsCompleted || Time.GetTicksMsec() >= _imageDeadline))
        {
            var ready = _ready;
            _ready = null;
            if (_abandonStart)
            {
                Track(ready.DisposeAsync().AsTask());
                Online = null; // an abandoned online game leaves nothing for the next one
                if (_gameLink is { } link) { _gameLink = null; Track(link.DisposeAsync().AsTask()); }
            }
            else
            {
                if (!_images.IsCompleted) GD.Print($"[images] starting the match before every image arrived ({CardImages.Instance?.Cached(ImageNames)})");
                Session = ready;
                // Constructed here, on the main thread, which from now on owns it.
                ViewModel = new MatchViewModel(Session, CardInfoService.Shared);
                if (IsJoinedGame) ViewModel.Note(OnlineCopy.HostsFormatLine(Options!.Format.Name));
                GoTo(Screens.Match);
            }
        }

        PumpOnline();
        ViewModel?.Pump();
    }

    /// <summary>The match screen saw the game end: keep the result, drop the session.</summary>
    public void FinishMatch(MatchResult result)
    {
        LastResult = Online is { } link ? result with { Online = true, ConnectionText = link.EndText } : result;
        EndMatch();
    }

    /// <summary>Dispose the live session (in the background) and forget the view model.</summary>
    public void EndMatch()
    {
        if (Session is not { } s) return;
        Session = null;
        ViewModel = null;
        Online = null;
        // A game joined through a lobby leaves it once the session is gone.
        var link = _gameLink;
        _gameLink = null;
        Track(Task.Run(async () =>
        {
            await s.DisposeAsync().ConfigureAwait(false);
            if (link != null) await link.DisposeAsync().ConfigureAwait(false);
        }));
    }

    private void Track(Task disposal)
    {
        _disposals.RemoveAll(t => t.IsCompleted);
        _disposals.Add(disposal.ContinueWith(t =>
        {
            if (t.Exception != null) GD.PushWarning($"Session dispose failed: {t.Exception.GetBaseException().Message}");
        }, TaskScheduler.Default));
    }

    public override void _Notification(int what)
    {
        // The deck builder writes first; a write that fails asks before the window goes.
        if (what == NotificationWMCloseRequest && (GetTree().CurrentScene is not Scenes.DeckBuilder builder || builder.MayQuit(() => Quit(0)))) Quit(0);
    }

    /// <summary>End any game, wait briefly for the engine task to stop, release the screen
    /// (<see cref="EngineShutdown"/>), then exit. The only way the client quits.</summary>
    public void Quit(int exitCode)
    {
        if (_quitting) return;
        _quitting = true;
        if (StartFailed && exitCode == 0) exitCode = 1;
        (GetTree().CurrentScene as Scenes.DeckBuilder)?.WriteNow();
        RememberWindow();
        _abandonStart = true;
        CancelOnline();
        EndMatch();
        _lastHost?.StopLingering();
        if (_ready != null)
        {
            // An online game on the loading screen: dispose it so the friend hears we left.
            Track(_ready.DisposeAsync().AsTask());
            _ready = null;
        }
        if (_gameLink is { } gameLink)
        {
            _gameLink = null;
            Track(gameLink.DisposeAsync().AsTask());
        }
        if (_starting != null)
        {
            var pending = _starting;
            Track(pending.ContinueWith(t => t.IsCompletedSuccessfully ? t.Result.DisposeAsync().AsTask() : Task.CompletedTask,
                TaskScheduler.Default).Unwrap());
        }
        // Leaves any lobby and signs out of the online service once the games above are down.
        var games = _disposals.ToArray();
        Track(Task.Run(async () =>
        {
            await Task.WhenAll(games).ConfigureAwait(false);
            await OnlineServices.ShutdownAsync().ConfigureAwait(false);
        }));
        if (!Task.WaitAll(_disposals.ToArray(), TimeSpan.FromSeconds(5)))
            GD.PushWarning("A game session did not stop within 5 s; exiting anyway.");
        else if (games.Length > 0)
            GD.Print("[host] game session disposed; engine task ended.");
        if (Majik.Client.Game.Table.CardNode.Bakes > 0)
            GD.Print($"[faces] {Majik.Client.Game.Table.CardNode.Bakes} bakes, {Majik.Client.Game.Table.CardNode.BakeMs / Majik.Client.Game.Table.CardNode.Bakes:0.00} ms each; "
                + $"peak {Majik.Client.Game.Table.CardNode.PeakAlive} baked faces, {Majik.Client.Game.Table.CardNode.PeakBytes / 1048576.0:0.0} MB");
        ReleaseAndExit(exitCode);
    }

    private bool _checkingShutdown;

    private async void ReleaseAndExit(int exitCode)
    {
        var tree = GetTree();
        try
        {
            // A frame on: none of a node's own code (the one that asked to quit) is on the stack.
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            EngineShutdown.FreeNodes(tree.Root, this);
            // Another: whatever was already queued for deletion is gone too.
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            EngineShutdown.RunFinalizers();
            if (Args.Has("autoplay") || Args.Has("gallery") || Args.Has("scenario-host"))
            {
                EngineShutdown.HoldFinalizers();
                _checkingShutdown = true;
            }
        }
        finally
        {
            tree.Quit(exitCode);
        }
    }

    private void RefreshCardMotion() => Table.CardNode.RefreshMotionIn(GetTree());

    public override void _ExitTree()
    {
        Settings.ReduceMotionChanged -= RefreshCardMotion;
        // The shutdown check's last look (EngineShutdown.HoldFinalizers).
        if (_checkingShutdown) GC.Collect();
    }
}

/// <summary>User command-line arguments (after <c>--</c>): <c>--flag</c> or <c>--key=value</c>.</summary>
public sealed class CommandLine
{
    private readonly Dictionary<string, string> _values;

    private CommandLine(Dictionary<string, string> values) => _values = values;

    public static CommandLine Parse(IEnumerable<string> args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in args)
        {
            if (!raw.StartsWith("--", StringComparison.Ordinal)) continue;
            var body = raw[2..];
            var eq = body.IndexOf('=');
            if (eq < 0) values[body] = "";
            else values[body[..eq]] = body[(eq + 1)..];
        }
        return new CommandLine(values);
    }

    public bool Has(string key) => _values.ContainsKey(key);

    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;

    public int GetInt(string key, int fallback) => int.TryParse(Get(key), out var v) ? v : fallback;
}
