using Godot;
using Majik.Client.Game.Autoload;
using Majik.Client.Game.Scenes;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Game.Debug;

/// <summary>
/// Smoke path: <c>-- --autoplay [--seed=N] [--deck=Burn] [--bot=Yawg] [--policy=active|passive]
/// [--games=1] [--delay-ms=40] [--shots=dir] [--timeout-s=90] [--live[=dir] --turns=N]</c>.
/// <c>--policy=thorough</c> also uses each non-mana ability once per step. <c>--clicks[=mouse|keyboard]</c>
/// (#94): every answer is performed only by pressing its on-screen control (<see cref="UiDriver.Strict"/>);
/// a prompt or choice no control does is exit 2, naming them.
/// <c>--format=id</c> (#183): the game's format, chosen on deck select by clicking the format
/// button and its row; exit 8 when the decks are refused in it.
/// <c>--seats=N</c> (#188): the number of players, chosen by clicking its button on deck select
/// (a format that offers none is exit 8); <c>--bot=</c> is then every bot's deck. With
/// <c>--clicks</c>, Start game is clicked too, and <c>--turns=N</c> stops the run after N turns.
/// <c>--spread-attacks</c>: at a table, attackers are divided among the opponents left.
/// <c>--table-log</c>: one line when a turn starts, with the seconds since the first, the process's
/// memory, each player's life and each commander's tax; one when a player loses, and one per attack
/// declaration naming who is attacked.
/// <c>--import=path[;path...]</c> (#185): each list in turn is imported on the deck-select screen
/// only by injected input (Import a deck list, the text typed as key events, Check list, Use this
/// deck), then Start game is clicked; your deck is the last one unless <c>--deck=</c> names another,
/// and a list the engine refuses is exit 8. <c>--import-only</c> exits once they are saved.
/// <c>--decks-dir=path</c> keeps saved decks there (without it they last for the run only).
/// <c>--deck=</c> and <c>--bot=</c> take a saved deck's name too; <c>--bot=a;b;c</c> gives each bot
/// seat its own.
/// <c>--live</c>: play the human seat (rendering, not headless) for N turns and save one
/// screenshot, as it is (not staged), the first time each prompt kind comes up, into
/// <c>docs/screenshots/live/</c> (or dir), named deck-vs-bot-seed-kind.
/// Walks the real flow (menu, deck select, loading, match, game over), answers every prompt with
/// <see cref="SimplePromptAnswerer"/> through the real <see cref="MatchViewModel"/> while the real
/// scenes render, and exits 0. Exit codes: 1 exception, 2 unanswerable or unknown prompt,
/// 3 engine fault, 4 no progress, 5 refused too often, 7 the online game never came up or ended
/// on a lost link.
/// 8 an asked-for deck is not available (#205; with no <c>--deck</c> / <c>--bot</c> the deck-select
/// screen's own choice of available decks plays).
/// Online (<c>--online=public|private</c> with <c>--host</c> or <c>--join[=invite]</c>): deck select goes to the Play online
/// screen, and every online control (the hosting format, Continue with this deck, Host a public
/// game, Host a private game, a listed game's Join, Copy invite, Join with an invite)
/// is pressed only by an injected click (<see cref="UiInput"/>), the invite typed in as key
/// events. A public guest joins the oldest listed game; a private host writes its copied invite to
/// <c>--invite-file=path</c>, which a private guest reads (the invite names a lobby id, so it is
/// never printed). <c>--reach</c> stops with exit 0 once the clicked control led to the lobby
/// screen's hosting or joining state (one process, with <c>--fake-lobbies=N</c>).
/// </summary>
public partial class Autoplay : Node
{
    private SimplePromptAnswerer _answerer = null!;
    private int _gamesWanted;
    private int _gamesDone;
    private bool _dropped;
    private bool _announced;
    private double _delay;
    private double _sinceAnswer;
    private double _sinceProgress;
    private double _timeout;
    private double _sceneTime;
    private Task<(LocalGameSession Session, LocalGameOptions Options)>? _cardNamePosition;
    private Node? _scene;
    private MatchViewModel? _watched;
    private MatchViewModel? _tabled;
    private PromptModel? _answered;
    private int _rejections;
    private bool _done;
    private Screenshots? _shots;
    private readonly HashSet<string> _prompted = new();
    private Screenshots? _live;
    private int _turns;
    private readonly HashSet<string> _liveSeen = new();

    public static bool Active { get; private set; }

    /// <summary>The online game asked for: "public", "private", or null for the bot.</summary>
    private string? _online;
    private bool _onlineHost;
    private Control? _clicking;
    private string _clickingWhat = "";
    private int _clickStage;
    private Action? _afterClick;
    private bool _pressed;
    private bool _copied;

    public override void _Ready()
    {
        Active = true;
        var a = SessionHost.Instance.Args;
        // The seed also decides which "up to" targets prompts get no target (#116).
        var seed = a.GetInt("seed", 1);
        _answerer = a.Get("policy") switch
        {
            "passive" => new SimplePromptAnswerer(AnswerPolicy.Passive, seed: seed),
            // As Active, and also uses each non-mana ability once per step (fetches, the Cauldron, loyalty).
            "thorough" => new SimplePromptAnswerer(AnswerPolicy.Thorough, new AnswerUsage(), seed),
            _ => new SimplePromptAnswerer(AnswerPolicy.Active, seed: seed),
        };
        if (a.Has("spread-attacks"))
            _answerer = new SimplePromptAnswerer(_answerer.Policy, new AnswerUsage(), seed) { SpreadAttacks = true };
        _tableLog = a.Has("table-log");
        _gamesWanted = a.GetInt("games", 1);
        _delay = a.GetInt("delay-ms", 40) / 1000.0;
        _timeout = a.GetInt("timeout-s", 90);
        if (a.Get("shots") is { Length: > 0 } dir) _shots = new Screenshots(dir);
        if (_shots != null) AddChild(_shots);
        if (a.Has("live"))
        {
            var liveDir = a.Get("live") is { Length: > 0 } d && d != "true" ? d
                : ProjectSettings.GlobalizePath("res://").TrimEnd('/') + "/../docs/screenshots/live";
            _live = new Screenshots(liveDir) { Settle = 0.5 };
            AddChild(_live);
            _turns = a.GetInt("turns", 6);
        }
        if (a.Has("clicks"))
        {
            // #94: the answer is picked as always, then done only by pressing the on-screen control.
            // A control missing or not doing it (or a board candidate with no node, #102) ends the run
            // with exit 2; nothing is submitted behind the screen's back.
            var input = a.Get("clicks") == "keyboard" ? DriveInput.Keyboard : DriveInput.Mouse;
            _reportDir = a.Get("audit") is { Length: > 0 } rd ? rd : ProjectSettings.GlobalizePath("user://clicks");
            _driver = new UiDriver(input, CaptureNow) { Strict = true, YieldOnce = a.Has("yield"), Unanswerable = why => Fail(2, $"unanswerable via the screen: {why}") };
            AddChild(_driver);
            _turns = a.GetInt("turns", 0);
        }
        else if (a.Has("via-ui"))
        {
            var input = a.Get("via-ui") == "keyboard" ? DriveInput.Keyboard : DriveInput.Mouse;
            _reportDir = a.Get("audit") is { Length: > 0 } rd ? rd : ProjectSettings.GlobalizePath("user://via-ui");
            _driver = new UiDriver(input, CaptureNow);
            AddChild(_driver);
        }
        if (a.Has("audit-every") && a.Get("audit") is { Length: > 0 } auditDir)
        {
            _every = new Screenshots(System.IO.Path.Combine(auditDir, "img")) { Settle = 0.5 };
            AddChild(_every);
            _turns = a.GetInt("turns", 0);
        }
        _online = a.Get("online") is { Length: > 0 } mode ? mode.ToLowerInvariant() : null;
        if (_online is not (null or "public" or "private")) { Fail(7, $"bad --online={_online}: public or private"); return; }
        _onlineHost = a.Has("host");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fail(1, $"unhandled exception: {e.ExceptionObject}");
        Log($"autoplay: policy={_answerer.Policy} games={_gamesWanted} seed={a.GetInt("seed", 1)}");
    }

    private static void Log(string line) => GD.Print($"[autoplay] {line}");

    private void Fail(int code, string why)
    {
        if (_done) return;
        _done = true;
        if (_driver != null) WriteDriverReport();
        GD.PrintErr($"[autoplay] FAILED ({code}): {why}");
        SessionHost.Instance.Quit(code);
    }

    private void Succeed()
    {
        if (_done) return;
        if (_driver != null)
        {
            WriteDriverReport();
            if (_driver.Failures.Count > 0)
            {
                _done = true;
                GD.PrintErr($"[autoplay] FAILED (6): {_driver.Failures.Count} on-screen answer(s) did not work");
                SessionHost.Instance.Quit(6);
                return;
            }
        }
        _done = true;
        Log("done: exit 0");
        SessionHost.Instance.Quit(0);
    }

    private UiDriver? _driver;
    private int _driven;
    private string _reportDir = "";

    /// <summary>Save the screen now (a driver failure), returning the file.</summary>
    private string? CaptureNow(string name)
    {
        var dir = System.IO.Path.Combine(_reportDir, "img");
        System.IO.Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, name + ".png");
        return GetViewport().GetTexture().GetImage().SavePng(path) == Error.Ok ? path : null;
    }

    private void WriteDriverReport()
    {
        var o = SessionHost.Instance.Options;
        var name = $"{(_driver!.Strict ? "clicks" : "via-ui")}-{_driver.Input.ToString().ToLowerInvariant()}-{o?.PlayerDeck}-vs-{o?.OtherDecksKey}-s{o?.Seed}".ToLowerInvariant();
        System.IO.Directory.CreateDirectory(_reportDir);
        var report = new { Input = _driver.Input.ToString(), Game = name, _driver.Exercised, _driver.AutoAnswered, _driver.Notices, _driver.Failures, NoOpCasts = _answerer.Findings };
        System.IO.File.WriteAllText(System.IO.Path.Combine(_reportDir, name + ".json"),
            System.Text.Json.JsonSerializer.Serialize(report, VisualRecorder.Json));
        Log($"via-ui: exercised {string.Join(", ", _driver.Exercised.Select(kv => $"{kv.Key} {kv.Value}"))}; failures {_driver.Failures.Count}");
        // What the client answered by itself (auto-pass), so not driven through a control.
        Log($"via-ui: answered by the client itself {(_driver.AutoAnswered.Count == 0 ? "none" : string.Join(", ", _driver.AutoAnswered.Select(kv => $"{kv.Key} {kv.Value}")))}");
        Log($"via-ui: casts taken back by the engine {_driver.Notices.Count}" + string.Concat(_driver.Notices.Select(n => $"\n  notice: {n}")));
        // A cast the engine accepted that changed nothing (offered again in the same step): a finding, never retried.
        Log($"via-ui: no-op casts {_answerer.Findings.Count}" + string.Concat(_answerer.Findings.Select(f => $"\n  finding: {f}")));
    }

    public override void _Process(double delta)
    {
        if (_done || _driver is { Busy: true } || _shots is { Busy: true } || _live is { Busy: true } || _every is { Busy: true }) return;
        var host = SessionHost.Instance;
        // The result is a panel over the match screen: once it is up, that is what there is to drive.
        Node? scene = GetTree().CurrentScene is Match { Result: { } result } ? result : GetTree().CurrentScene;
        if (scene != _scene)
        {
            _scene = scene;
            _sceneTime = 0;
        }
        _sceneTime += delta;
        _sinceProgress += delta;
        if (_sinceProgress > _timeout) { Fail(4, $"no progress for {_timeout} s on {scene?.Name}"); return; }

        try
        {
            if (_clicking != null)
            {
                StepClick();
                return;
            }
            switch (scene)
            {
                case MainMenu when _sceneTime > 0.6:
                    if (Shot("01-main-menu")) return;
                    if (_driver is { Strict: true } && host.Args.Has("card-name-position"))
                    {
                        var seed = host.Args.GetInt("seed", 1);
                        var starting = _cardNamePosition ??= Task.Run(() => CardNamePosition.Start(seed));
                        if (!starting.IsCompleted) return;
                        var (session, options) = starting.GetAwaiter().GetResult();
                        _cardNamePosition = null;
                        Progress();
                        host.Attach(session, options);
                        _scene = null;
                        break;
                    }
                    Progress();
                    host.DeckMode = _online != null ? DeckSelectMode.Online : DeckSelectMode.Bot;
                    if (_online != null) host.Settings.OnlineName = _onlineHost ? "Host" : "Guest";
                    host.GoTo(Screens.DeckSelect);
                    _scene = null;
                    break;
                case DeckSelect online when _sceneTime > 0.8 && host.DeckMode == DeckSelectMode.Online:
                    // #219: the hosting format, by clicks; it never applies to a game that is joined.
                    if (host.Args.Get("format") is { Length: > 0 } hosting && host.Format.Id != hosting) { DriveFormat(online, hosting); return; }
                    // An asked-for deck that is not available is an error, never a quiet swap (#205).
                    if (host.Args.Get("deck") is { } mine && !online.Choose(mine)) { Fail(8, $"--deck={mine}: {online.WhyNot(mine)}"); return; }
                    if (host.ChosenDeck == null) { Fail(8, DeckOffer.NoneAvailable); return; }
                    if (Shot("02-deck-select-online")) return;
                    Progress();
                    Click(online.StartButton, "Continue with this deck", () => _sceneTime = 0);
                    break;
                case PlayOnline play when _sceneTime > 0.8:
                    DrivePlayOnline(host, play);
                    break;
                case Lobby lobby when _sceneTime > 0.8:
                    DriveLobby(host, lobby);
                    break;
                case DeckSelect deck when _sceneTime > 0.8:
                    var a = host.Args;
                    // #183: the format is chosen first, by clicks, since it decides which decks play.
                    if (a.Get("format") is { Length: > 0 } wanted && host.Format.Id != wanted) { DriveFormat(deck, wanted); return; }
                    // #188: then the number of players, by its button.
                    if (a.GetInt("seats", 0) is var seats and > 0 && host.TableSize != seats)
                    {
                        if (deck.SeatChip(seats) is not { } chip) { Fail(8, $"--seats={seats}: {host.Format.Name} offers no such table"); return; }
                        Progress();
                        Click(chip, $"{seats} players", () => { Log($"players: {SessionHost.Instance.TableSize}"); _sceneTime = 0; });
                        return;
                    }
                    if (!deck.Settled) return; // the saved decks are being checked
                    // #185: the lists to import, by clicks and typing, before anything is chosen.
                    var lists = (a.Get("import") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
                    if (_imported < lists.Length) { DriveImport(deck, lists[_imported]); return; }
                    if (lists.Length > 0 && a.Has("import-only"))
                    {
                        Log($"import: saved {string.Join("; ", host.Library.Decks.Select(d => d.Name))}");
                        Succeed();
                        return;
                    }
                    // No --deck / --bot: the screen's own choice (an available deck). An asked-for
                    // deck that is not available is an error, never a quiet swap (#205). Either may
                    // name a saved deck; --bot=a;b;c gives each bot seat its own.
                    if (a.Get("deck") is { } asked && !deck.Choose(deck.KeyOf(asked))) { Fail(8, $"--deck={asked}: {deck.WhyNot(deck.KeyOf(asked))}"); return; }
                    var bots = (a.Get("bot") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
                    for (var i = 0; i < bots.Length; i++)
                    {
                        var key = deck.KeyOf(bots[i]);
                        if (!deck.SetBotDeck(key, bots.Length == 1 ? null : i)) { Fail(8, $"--bot={bots[i]}: {deck.WhyNot(key)}"); return; }
                    }
                    if (lists.Length == 0 && a.Get("deck") == null && host.ChosenDeck == null) { Fail(8, DeckOffer.NoneAvailable); return; }
                    if (Shot("02-deck-select")) return;
                    // A deck the format refuses starts no game: say why instead of waiting.
                    if (deck.Blocked is { } blocked) { Fail(8, blocked); return; }
                    Progress();
                    if (a.Has("clicks") || lists.Length > 0)
                    {
                        deck.SeedBox.Text = a.GetInt("seed", 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        Click(deck.StartButton, "Start game", () => _scene = null);
                        return;
                    }
                    deck.StartGame(a.GetInt("seed", 1));
                    _scene = null;
                    break;
                case Match:
                    if (host.Args.GetInt("drop-at-turn", 0) is var dropAt and > 0 && !_dropped && host.Session is Majik.Client.Session.Online.RemoteGameSession remote
                        && host.ViewModel?.View is { } v && v.TurnNumber >= dropAt)
                    {
                        _dropped = true;
                        Log($"dropping the link at turn {v.TurnNumber}");
                        _ = remote.DropLink().AsTask();
                    }
                    DriveMatch(host, delta);
                    break;
                case GameOver over when _sceneTime > 0.8:
                    var r = host.LastResult!;
                    Log($"game {_gamesDone + 1} over: {r.Ended.Outcome} turn {r.FinalView.TurnNumber} seed {r.Options.Seed}");
                    if (r.ConnectionText != null && r.Ended.Outcome == GameOutcome.Faulted) { Fail(7, $"online: {r.ConnectionText}"); return; }
                    if (r.Ended.Outcome == GameOutcome.Faulted) { Fail(3, $"engine fault: {r.Ended.FaultText}"); return; }
                    if (Shot($"90-game-over-{_gamesDone + 1}")) return;
                    _gamesDone++;
                    Progress();
                    if (_gamesDone >= _gamesWanted) Succeed();
                    else
                    {
                        over.PlayAgain();
                        _scene = null;
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Fail(1, ex.ToString());
        }
    }

    private void Progress() => _sinceProgress = 0;

    private bool _formatOpened;

    /// <summary>One step of choosing the format <paramref name="id"/>: the format button, then its
    /// row, each pressed by an injected click (#183).</summary>
    private void DriveFormat(DeckSelect deck, string id)
    {
        Progress();
        if (Majik.Client.Session.MatchFormat.Find(id) == null) { Fail(8, $"--format={id}: no such format"); return; }
        if (deck.FormatRow(id) is { } row)
        {
            Click(row, $"the {id} format", () => { Log($"format: {SessionHost.Instance.Format.Name}"); _sceneTime = 0; });
            return;
        }
        if (_formatOpened) return; // the list is on its way up
        _formatOpened = true;
        Click(deck.FormatButton, "the format button", () => _sceneTime = 0); // let the list settle
    }

    private int _imported;
    private bool _importTyped;
    private bool _importPressed;

    /// <summary>One step of importing the list at <paramref name="path"/>, each control pressed by an
    /// injected click (#185).</summary>
    private void DriveImport(DeckSelect deck, string path)
    {
        Progress();
        if (deck.ImportBox is not { } box)
        {
            if (_importPressed)
            {
                (_importPressed, _importTyped) = (false, false);
                _imported++;
            }
            else Click(deck.ImportButton, "Import a deck list", () => { });
            return;
        }
        if (!_importTyped)
        {
            _importTyped = true;
            var text = System.IO.File.ReadAllText(path).ReplaceLineEndings("\n").TrimEnd();
            TypeList(box.TextBox, text, () => Click(box.CheckButton, "Check list", () => { }));
        }
        else if (box.Checked && !_importPressed)
        {
            var report = box.Report!;
            if (!report.CanUse)
            {
                Fail(8, $"--import: {report.Verdict} {string.Join("; ", report.Sections.Select(s => $"{s.Heading} ({s.Text})"))}");
                return;
            }
            Log($"import: {report.Counts}. {report.Verdict}");
            _importPressed = true;
            Click(box.UseButton, "Use this deck", () => { });
        }
    }

    /// <summary>Clicks the text box, then types <paramref name="text"/> as key events, Enter between lines.</summary>
    private void TypeList(TextEdit box, string text, Action then) => Click(box, "the deck list box", () =>
    {
        box.SelectAll(); // the box keeps the list typed before
        foreach (var c in text)
        {
            if (c == '\n') { UiInput.Key(Godot.Key.Enter); continue; }
            UiInput.Send(new InputEventKey { Pressed = true, Unicode = c });
            UiInput.Send(new InputEventKey { Pressed = false, Unicode = c });
        }
        _clicking = box;
        _clickingWhat = "typed list";
        _clickStage = 2;
        _afterClick = () =>
        {
            if (box.Text != text) { Fail(2, $"typing the list gave {box.Text.Length} characters, not {text.Length}"); return; }
            then();
        };
    });

    /// <summary>The Play online screen: the online control for the game asked for, by a click.</summary>
    private void DrivePlayOnline(SessionHost host, PlayOnline play)
    {
        if (_pressed) return; // the click is on its way to a scene change
        if (!play.Resolved) return;
        if (play.Unavailable)
        {
            if (Shot("04-play-online-unavailable")) return;
            Fail(7, $"online: {host.Args.Get("online")} needs the online service: {OnlineServices.UnavailableReason}");
            return;
        }
        else
        {
            if (!play.Listed) return;
            if (Shot(play.JoinButtons.Count == 0 ? "04-play-online-empty" : "04-play-online")) return;
        }
        Progress();
        switch (_online, _onlineHost)
        {
            case ("public", true):
                Click(play.HostPublic, "Host a public game", () => _pressed = true);
                _pressed = true;
                break;
            case ("private", true):
                Click(play.HostPrivate, "Host a private game", () => _pressed = true);
                _pressed = true;
                break;
            case ("public", false):
                if (play.JoinButtons.Count == 0) return; // the host's game is not listed yet
                Log($"public games listed: {play.JoinButtons.Count}; joining the oldest");
                Click(play.JoinButtons[0].Join, "a listed game's Join", () => _pressed = true);
                _pressed = true;
                break;
            case ("private", false):
                if (PrivateInvite(host) is not { } invite) return; // the host has not written it yet
                Type(play.InviteBox, invite, "the invite box", () => Click(play.JoinInvite, "Join with an invite", () => _pressed = true));
                _pressed = true;
                break;
        }
    }

    /// <summary>A private guest's invite: --join=majik://eos/... or the host's --invite-file.</summary>
    private static string? PrivateInvite(SessionHost host)
    {
        if (host.Args.Get("join") is { Length: > 0 } text) return text;
        if (host.Args.Get("invite-file") is { Length: > 0 } file && System.IO.File.Exists(file))
            return System.IO.File.ReadAllText(file).Trim() is { Length: > 0 } read ? read : null;
        return null;
    }

    /// <summary>The lobby screen: waiting (hosting) or a join in progress.</summary>
    private void DriveLobby(SessionHost host, Lobby lobby)
    {
        _pressed = false;
        if (host.OnlineError is { } why)
        {
            if (host.Args.Has("reach")) { Log($"reached the lobby screen: {(_onlineHost ? "hosting" : "joining")} ended with \"{why}\""); Succeed(); return; }
            Fail(7, $"online: {why}");
            return;
        }
        if (host.IsOnlineHost)
        {
            if (host.OpeningLobby || host.Hosting == null) return;
            if (Shot($"05-lobby-host-{_online}")) return;
            if (_online == "private" && !_copied)
            {
                if (lobby.Copy == null) return;
                _copied = true;
                Click(lobby.Copy, "Copy invite", () =>
                {
                    if (Lobby.Copied != lobby.InviteShown) { Fail(2, "Copy invite did not copy the invite on screen"); return; }
                    if (host.Args.Get("invite-file") is { Length: > 0 } file) System.IO.File.WriteAllText(file, Lobby.Copied);
                    Log("private invite copied" + (host.Args.Get("invite-file") != null ? " to the invite file" : ""));
                });
                return;
            }
            if (!_announced)
            {
                _announced = true;
                Log($"hosting a {_online} game");
            }
            if (host.Args.Has("reach")) { Log($"reached the lobby screen: hosting a {_online} game"); Succeed(); return; }
            Progress(); // waiting for the guest is not a stall
            return;
        }
        if (host.Joining != null)
        {
            if (Shot($"05-lobby-joining-{_online}")) return;
            if (host.Args.Has("reach")) { Log($"reached the lobby screen: joining a {_online} game"); Succeed(); return; }
        }
        Progress();
    }

    /// <summary>Presses <paramref name="target"/> by an injected click at its centre once the
    /// control under the pointer is it (exit 2 when something covers it), then runs <paramref name="then"/>.</summary>
    private void Click(Control target, string what, Action then)
    {
        _clicking = target;
        _clickingWhat = what;
        _clickStage = 0;
        _afterClick = then;
    }

    /// <summary>Clicks the box, then types <paramref name="text"/> as key events.</summary>
    private void Type(LineEdit box, string text, string what, Action then) => Click(box, what, () =>
    {
        foreach (var c in text)
        {
            UiInput.Send(new InputEventKey { Pressed = true, Unicode = c });
            UiInput.Send(new InputEventKey { Pressed = false, Unicode = c });
        }
        _clicking = box;
        _clickingWhat = "typed text";
        _clickStage = 2;
        _afterClick = () =>
        {
            if (box.Text != text) { Fail(2, $"typing into {what} gave \"{box.Text.Length} characters\", not the invite"); return; }
            then();
        };
    });

    private void StepClick()
    {
        var target = _clicking!;
        if (_clickStage < 2)
        {
            if (!GodotObject.IsInstanceValid(target) || !target.IsVisibleInTree()) { Fail(2, $"{_clickingWhat}: no control on screen"); return; }
            if (target is BaseButton { Disabled: true }) { Fail(2, $"{_clickingWhat}: its control is disabled"); return; }
        }
        Viewport window = null!;
        var at = _clickStage < 2 ? UiInput.PointInWindow(target, new Vector2(0.5f, 0.5f), out window) : default;
        switch (_clickStage)
        {
            case 0:
                UiInput.Move(at);
                _clickStage = 1;
                return;
            case 1:
                var hovered = window.GuiGetHoveredControl();
                if (!UiInput.Hits(target, hovered)) { Fail(2, $"{_clickingWhat}: covered (by {(hovered == null ? "nothing that takes the mouse" : hovered.GetPath().ToString())})"); return; }
                UiInput.Click(at, MouseButton.Left);
                Log($"clicked {_clickingWhat}");
                _clickStage = 2;
                return;
            default:
                // A frame for the click (or the typed keys) to land.
                if (++_clickStage < 5) return;
                _clicking = null;
                var then = _afterClick;
                _afterClick = null;
                then?.Invoke();
                return;
        }
    }

    /// <summary>Queue a screenshot (once per name); true while it is being taken.</summary>
    private bool Shot(string name) => _shots?.Take(name) ?? false;

    private bool _tableLog;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private MatchViewModel? _logged;
    private int _loggedTurn;
    private readonly HashSet<Guid> _lost = new();

    private void LogTable(MatchViewModel vm)
    {
        if (vm != _logged) // the next game of a run starts its own log
        {
            _logged = vm;
            _loggedTurn = 0;
            _lost.Clear();
            _clock.Reset();
        }
        var view = vm.View;
        foreach (var p in view.Players)
            if (p.HasLost && _lost.Add(p.Id)) Log($"table: {p.Name} lost on turn {view.TurnNumber}");
        if (view.TurnNumber <= _loggedTurn) return;
        _loggedTurn = view.TurnNumber;
        if (!_clock.IsRunning) _clock.Start();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var players = view.Players.Select(p =>
            $"{(p.IsActive ? "*" : "")}{p.Name} {p.Life}{(p.HasLost ? " lost" : "")}{string.Concat(p.Commanders.Select(c => $" tax {c.Tax}"))}");
        Log($"table: turn {view.TurnNumber} at {_clock.Elapsed.TotalSeconds:0.0} s, {process.WorkingSet64 / 1048576} MB; {string.Join(", ", players)}");
    }

    private void DriveMatch(SessionHost host, double delta)
    {
        var vm = host.ViewModel;
        if (vm == null) return;
        if (_tableLog && vm.View.TurnNumber >= 1) LogTable(vm);
        if (vm != _tabled && vm.View.TurnNumber >= 1)
        {
            _tabled = vm;
            Log($"turn {vm.View.TurnNumber}, {vm.View.Players.Count} players: {string.Join(", ", vm.View.Players.Select(p => $"{p.Name} ({p.Life} life)"))}");
        }
        if (vm != _watched)
        {
            _watched = vm;
            _answered = null;
            vm.Changed += Progress;
        }
        if (vm.Ended != null || vm.IsSubmitting) return;
        // #164: a reveal or look waits for OK; the scripted player answers it on screen (or, without a driver, directly).
        if (GetTree().CurrentScene is Match shown && shown.Reveal?.Open != null)
        {
            if (_driver == null) vm.AcknowledgeReveal();
            else if (!_driver.Busy) _driver.Acknowledge(shown);
            return;
        }
        if ((_live != null || ((_every != null || _driver != null) && _turns > 0)) && vm.View.TurnNumber > _turns)
        {
            Log($"live: {_turns} turns played");
            Succeed();
            return;
        }
        var prompt = vm.CurrentPrompt;
        if (prompt == null) return;
        if (prompt is UnknownPrompt u) { Fail(2, $"unknown prompt: {u.Reason}"); return; }
        if (prompt.IsEmptyRequired && prompt is not TargetsPrompt) { Fail(2, $"required pick with nothing offered: {prompt.Text}"); return; }

        if (ReferenceEquals(prompt, _answered))
        {
            // Same prompt still up: either it was refused (try again) or the reply is in flight.
            if (vm.LastRejection == null) return;
            if (++_rejections > 50) { Fail(5, $"refused {_rejections} times; last: {vm.LastRejection}"); return; }
            Log($"refused: {vm.LastRejection}");
        }

        _sinceAnswer += delta;
        if (_sinceAnswer < _delay) return;
        if (GetTree().CurrentScene is Match match && match.TryDebugShot(prompt, _shots, _prompted)) return;
        if (_live != null && LiveShot(host, vm, prompt)) return;
        if (_every != null && EveryShot(host, vm, prompt)) return;

        var state = host.Session?.GetState();
        if (state == null) return;
        GameCommandAnswer(vm, prompt, state);
    }

    private Screenshots? _every;
    private PromptModel? _everyShot;
    private int _everyCount;

    // --audit-every: capture (and so audit) the settled screen at every prompt for the viewer.
    private bool EveryShot(SessionHost host, MatchViewModel vm, PromptModel prompt)
    {
        if (ReferenceEquals(prompt, _everyShot)) return _every!.Busy;
        _everyShot = prompt;
        var o = host.Options!;
        var name = $"{o.PlayerDeck}-vs-{o.OtherDecksKey}-s{o.Seed}-{++_everyCount:000}-{LiveKind(prompt, vm.View)}".ToLowerInvariant();
        return _every!.Take(name);
    }

    // The first time each prompt kind comes up, capture the screen as the player sees it.
    private bool LiveShot(SessionHost host, MatchViewModel vm, PromptModel prompt)
    {
        var kind = LiveKind(prompt, vm.View);
        // A developed board: the first prompt of every third turn from turn 6.
        var turn = vm.View.TurnNumber;
        if (turn >= 6 && turn % 3 == 0 && _liveSeen.Add($"board-t{turn:00}"))
        {
            var b = host.Options!;
            return _live!.Take($"{b.PlayerDeck}-vs-{b.OtherDecksKey}-s{b.Seed}-board-t{turn:00}".ToLowerInvariant());
        }
        if (!_liveSeen.Add(kind)) return false;
        var o = host.Options!;
        var name = $"{o.PlayerDeck}-vs-{o.OtherDecksKey}-s{o.Seed}-{kind}".ToLowerInvariant();
        Log($"live shot: {name} (turn {vm.View.TurnNumber}: {prompt.Text})");
        return _live!.Take(name);
    }

    private static string LiveKind(PromptModel prompt, MatchView view)
    {
        var kind = prompt.GetType().Name.Replace("Prompt", "").ToLowerInvariant();
        return prompt switch
        {
            PriorityPrompt when view.Stack.Count > 0 => kind + "-stack",
            PriorityPrompt when !view.IsYourTurn => kind + "-their-turn",
            ChoicePrompt { IsModes: true } => kind + "-modes",
            ChoicePrompt c => kind + "-" + c.Kind.ToLowerInvariant() + (c.Cards.Count > 0 ? "-cards" : ""),
            _ => kind,
        };
    }

    private (CardNamePrompt Prompt, Task<Majik.Core.Api.Commands.ChooseCardNameCommand> Answer)? _catalogAnswer;

    private void GameCommandAnswer(MatchViewModel vm, PromptModel prompt, Majik.Core.Api.Dtos.GameStateDto state)
    {
        Majik.Core.Api.Commands.GameCommand command;
        try
        {
            if (prompt is CardNamePrompt { Suggested.Count: 0 } name)
            {
                if (_catalogAnswer is not { } work || !ReferenceEquals(work.Prompt, name))
                {
                    _catalogAnswer = (name, Task.Run(() => SimplePromptAnswerer.CardName(name.Raw)));
                    return;
                }
                if (!work.Answer.IsCompleted) return;
                _catalogAnswer = null;
                command = work.Answer.GetAwaiter().GetResult();
            }
            else command = _answerer.Answer(prompt.Raw, state);
        }
        catch (UnanswerablePromptException ex)
        {
            Fail(2, $"unanswerable: {ex.Message}");
            return;
        }
        _answered = prompt;
        _sinceAnswer = 0;
        if (_tableLog && command is Majik.Core.Api.Commands.DeclareAttackersCommand { Attackers.Count: > 0 } attack)
            Log($"table: turn {vm.View.TurnNumber}, attacking {string.Join(", ", attack.Attackers.GroupBy(a => a.DefenderId).Select(g => $"{vm.View.Players.FirstOrDefault(p => p.Id == g.Key)?.Name ?? "a permanent"} with {g.Count()}"))}");
        if (_driver != null && GetTree().CurrentScene is Match screen)
        {
            var o = SessionHost.Instance.Options!;
            _driver.Drive(screen, vm, prompt, command, $"{o.PlayerDeck}-vs-{o.OtherDecksKey}-s{o.Seed}-t{vm.View.TurnNumber}-{++_driven:000}".ToLowerInvariant());
            return;
        }
        _ = vm.Submit(command);
    }
}
