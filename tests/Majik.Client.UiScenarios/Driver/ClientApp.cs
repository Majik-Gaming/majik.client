using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Majik.Client.Ui.Audit;
using Majik.Client.Ui.Imaging;
using Majik.Client.Ui.Scenario;

namespace Majik.Client.UiScenarios.Driver;

/// <summary>Scripted boards (the gallery's hand-made states): deterministic, for pixel goldens and exact assertions.</summary>
public static class Boards
{
    public const string TargetWithStack = "42-choose-target-with-stack";
    public const string LibrarySearch = "35-fan-search-narrow";
    public const string TargetRefused = "44-choose-target-refused";
    public const string DeclareBlockers = "05-declare-blockers";
    public const string ModeUnavailable = "33d-modal-list-mode-unavailable";
    public const string Scry = "30-modal-piles-scry";
    public const string Surveil = "31-modal-piles-surveil";
    public const string OrderTriggers = "32-modal-list-order-triggers";
    public const string PayMana = "43-pay-mana";
    public const string BottomCards = "37-modal-row-bottom";
    public const string ChooseX = "39-number-x";
    public const string DamageDivision = "40-number-damage-division";
    public const string TargetCancel = "42c-choose-target-cancel";
    public const string CastTakenBack = "42d-cast-taken-back";
    public const string CastOptionsPitch = "42e-cast-options-pitch";
    public const string FlashbackFromGraveyard = "42f-flashback-from-graveyard";
    public const string FlashbackCancel = "42g-flashback-cancel";
    public const string OwnSpellOnStack = "42h-own-spell-on-stack";
    public const string CastOptionsBackFace = "42i-cast-options-back-face";
    public const string OppHandOneRevealed = "36b-opp-hand-one-revealed";
    public const string OppHandAllRevealed = "36c-opp-hand-all-revealed";
    public const string SacrificeCost = "46b-modal-row-sacrifice-cost";
    public const string AttackPlaneswalker = "56-attack-planeswalker";
    public const string AttackRequirements = "56b-attack-requirements";
    public const string BlockMenace = "57-block-options-menace";
    public const string BlockMustBeBlocked = "57b-block-must-be-blocked";
    public const string BlockMaximum = "blocker-maximum";
    public const string HandAbility = "58-hand-ability-cast-or-cycle";
    public const string NoManaAbility = "58g-ability-menu-no-mana";
    public const string GraveyardAbility = "58b-graveyard-ability-pile";
    public const string CastOptionsSplit = "42j-cast-options-split";
    public const string TargetAbilityOnStack = "42k-target-ability-on-stack";
    public const string PayManaAbility = "43c-pay-mana-ability";
    public const string CleanupDiscard = "59-cleanup-discard";
    public const string TargetTheirGraveyard = "42l-target-in-their-graveyard";
    public const string BrowseTheirGraveyard = "42m-browse-their-graveyard";
    public const string TargetTwoGraveyards = "42p-target-two-graveyards";
    public const string ChooseTwoFromGraveyard = "42q-choose-two-from-graveyard";
    public const string TargetBoardOrGraveyard = "42r-target-board-or-graveyard";
    public const string CastFromExile = "42s-cast-from-exile-pile";
    public const string CommanderCast = "100-commander-cast";
    public const string CommanderReturnFromGraveyard = "103-commander-return-graveyard";
    public const string TargetLandOrGraveyard = "42u-target-land-or-graveyard";
}

/// <summary>What to launch: a seeded real game (<see cref="Deck"/>, <see cref="OpponentDeck"/>,
/// <see cref="Seed"/>; for flow tests) or a scripted <see cref="Board"/> (deterministic).</summary>
public sealed record ScenarioOptions
{
    public string Deck { get; init; } = "Prowess";
    public string OpponentDeck { get; init; } = "Burn";
    public int Seed { get; init; } = 1;
    public string? Board { get; init; }

    /// <summary>A real game from a set starting position instead of two decks ("commander", #187).</summary>
    public string? Position { get; init; }

    /// <summary>Launch on deck select instead of a game.</summary>
    public bool DeckSelect { get; init; }
    public string Size { get; init; } = "1440x900";

    /// <summary>Keep saved decks in this folder (<c>--decks-dir=</c>); null holds them in memory
    /// only. A scenario never sees the player's own.</summary>
    public string? DecksDir { get; init; }

    /// <summary>Serve the precon deck lists from the files of this folder
    /// (<c>--precon-source=</c>); null leaves them out of reach. A scenario never uses the network.</summary>
    public string? PreconSourceDir { get; init; }

    /// <summary>Keep the downloaded lists here (<c>--precon-cache=</c>).</summary>
    public string? PreconCacheDir { get; init; }

    /// <summary>Run an interaction scenario without a renderer.</summary>
    public bool Headless { get; init; }

    /// <summary>Pay mana automatically (the player setting; on by default, as for a new player).</summary>
    public bool AutoPayMana { get; init; } = true;

    /// <summary>Stop at every priority window (the player setting; off by default).</summary>
    public bool FullControl { get; init; }
}

/// <summary>A scenario step that did not work; artifacts are written before it is thrown.</summary>
public sealed class ScenarioFailure(string message) : Exception(message);

/// <summary>Glow names as a player reads them (the fixed colour meaning).</summary>
public enum Glow { None, Playable, Target, Chosen, Attacking, Blocking }

/// <summary>
/// The client under test, driven the way a player drives it. Every action is a real mouse or
/// key event in the client; reads come from the view model and the screen.
/// <code>
/// using var app = ClientApp.Launch(Client, new ScenarioOptions { Deck = "Prowess", OpponentDeck = "Burn", Seed = 1 });
/// app.Mulligan.Keep();
/// app.Hand.Card("Mountain").Click();
/// app.State.You.Battlefield.Should().Contain(c => c.Name == "Mountain");
/// </code>
/// </summary>
public sealed class ClientApp : IDisposable
{
    private readonly ClientProcess _p;
    private int _seenPrompt;

    private ClientApp(ClientProcess p, string test)
    {
        _p = p;
        TestName = test;
    }

    public string TestName { get; }

    public static ClientApp Launch(ClientProcess process, ScenarioOptions options, [CallerMemberName] string test = "")
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(options);
        process.EnsureStarted(options.Size, options.Headless, options.DecksDir, options.PreconSourceDir, options.PreconCacheDir);
        var app = new ClientApp(process, test);
        app.Call("setting", new JsonObject { ["name"] = "autoPayMana", ["value"] = options.AutoPayMana });
        app.Call("setting", new JsonObject { ["name"] = "fullControl", ["value"] = options.FullControl });
        if (options.DeckSelect)
            app.Call("decks", new JsonObject { ["seed"] = options.Seed }, TimeSpan.FromSeconds(90));
        else if (options.Board != null)
            app.Call("board", new JsonObject { ["name"] = options.Board }, TimeSpan.FromSeconds(20));
        else
        {
            app.Call("start", new JsonObject { ["deck"] = options.Deck, ["bot"] = options.OpponentDeck, ["seed"] = options.Seed, ["deterministic"] = true,
                ["position"] = options.Position }, TimeSpan.FromSeconds(90));
            app.WaitFor("screen:Match", 60);
        }
        app.WaitFor("idle", 60);
        app._seenPrompt = app.State.PromptSeq;
        return app;
    }

    // ── Plumbing ──────────────────────────────────────────────────────────
    internal JsonObject Call(string op, JsonObject? args = null, TimeSpan? timeout = null)
    {
        args ??= new JsonObject();
        args["op"] = op;
        JsonObject reply;
        try
        {
            reply = _p.Send(args, timeout ?? TimeSpan.FromSeconds(30));
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            throw Failed($"{op}: {e.Message}", capture: false);
        }
        if (reply["ok"]?.GetValue<bool>() != true)
        {
            var shot = (string?)reply["screenshot"];
            throw Failed($"{op} {args.ToJsonString()}: {reply["error"]}{(shot != null ? $"\nscreenshot: {shot}" : "")}");
        }
        return reply;
    }

    internal readonly List<string> Steps = new();

    internal JsonObject Act(string op, Selector? selector, JsonObject? extra = null)
    {
        var args = extra ?? new JsonObject();
        if (selector != null) args["selector"] = JsonSerializer.SerializeToNode(selector);
        Steps.Add($"{op} {selector?.ToString() ?? args.ToJsonString()}");
        return Call(op, args);
    }

    /// <summary>Write the failure artifacts, then return the exception to throw.</summary>
    internal ScenarioFailure Failed(string message, bool capture = true)
    {
        WriteArtifacts(message, capture);
        return new ScenarioFailure($"{message}\nartifacts: {ArtifactDir}");
    }

    public string ArtifactDir => Path.Combine(ClientProcess.ArtifactsRoot, TestName);

    private void WriteArtifacts(string? failure, bool capture)
    {
        try
        {
            Directory.CreateDirectory(ArtifactDir);
            var report = new JsonObject { ["test"] = TestName, ["failure"] = failure };
            if (capture)
            {
                if (!_p.Headless)
                {
                    var shot = _p.Send(new JsonObject { ["op"] = "capture", ["name"] = $"{TestName}-last" }, TimeSpan.FromSeconds(10));
                    if ((string?)shot["path"] is { } path && File.Exists(path))
                        File.Copy(path, Path.Combine(ArtifactDir, "screen.png"), true);
                    var audit = _p.Send(new JsonObject { ["op"] = "audit", ["name"] = TestName }, TimeSpan.FromSeconds(10));
                    report["audit"] = audit["findings"]?.DeepClone();
                }
                var state = _p.Send(new JsonObject { ["op"] = "state" }, TimeSpan.FromSeconds(10));
                report["prompt"] = new JsonObject
                {
                    ["kind"] = state["prompt"]?["kind"]?.DeepClone(), ["text"] = state["prompt"]?["text"]?.DeepClone(),
                    ["headline"] = state["headline"]?.DeepClone(), ["hint"] = state["hint"]?.DeepClone(),
                    ["primary"] = state["primary"]?.DeepClone(), ["rejection"] = state["rejection"]?.DeepClone(),
                };
                report["log"] = state["log"]?.DeepClone();
                report["uiActions"] = state["actions"]?.DeepClone();
                report["commands"] = state["commands"]?.DeepClone();
            }
            report["steps"] = new JsonArray(Steps.TakeLast(20).Select(s => (JsonNode)s!).ToArray());
            report["clientOutput"] = new JsonArray(_p.OutputTail.TakeLast(30).Select(s => (JsonNode)s!).ToArray());
            File.WriteAllText(Path.Combine(ArtifactDir, failure == null ? "last.json" : "failure.json"),
                report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Reporting must not hide the original failure.
        }
    }

    public void Dispose() => WriteArtifacts(null, capture: true);

    // ── Reading ───────────────────────────────────────────────────────────
    public GameState State => new(Call("state"));

    public PromptView Prompt => new(this);

    public LogView Log => new(this, State.Log);

    public IReadOnlyList<string> Commands => State.Commands;

    /// <summary>Every line of words on screen.</summary>
    public IReadOnlyList<string> Texts => Call("texts")["texts"]!.AsArray().Select(t => (string)t!).ToList();

    /// <summary>The text the client last copied.</summary>
    public string Clipboard => (string)Call("clipboard")["text"]!;

    /// <summary>Type into the focused text box (<paramref name="replace"/>: over what is there).</summary>
    public void Type(string text, bool replace = false) => Act("type", null, new JsonObject { ["text"] = text, ["replace"] = replace });

    // ── Things on screen ──────────────────────────────────────────────────
    public CardArea Hand => new(this, "hand", null);

    /// <summary>The commanders in the command zones on the plates (#187).</summary>
    public CardArea CommandZone => new(this, "command", null);

    /// <summary>Your permanents.</summary>
    public CardArea Board => new(this, "battlefield", "you");

    public CardArea OpponentBoard => new(this, "battlefield", "opponent");

    public CardArea Stack => new(this, "stack", null);

    /// <summary>The opponent's hand cards revealed to you (CR 701.20), face up in the hidden-hand row.</summary>
    public CardArea OpponentHand => new(this, "opphand", null);

    public ModalView Modal => new(this);

    /// <summary>The cards of the zone fan (#166, #153).</summary>
    public CardArea Fan => new(this, "fan", null);

    /// <summary>The open fan: "mode" (Pick, Beside, Browse), "labels" and "chosen"; null "node" when none.</summary>
    public JsonObject FanState => Call("fan");

    /// <summary>Click the table beside the fan's cards.</summary>
    public void ClickAwayFromTheFan() => Act("click-away", null);

    /// <summary>A click where the last one was, once the cards have settled.</summary>
    public void ClickAgain() => Act("click-again", null);

    public UiElement Button(string label) => new(this, new Selector { Button = label });

    public UiElement Primary => new(this, new Selector { Role = "primary" });

    public UiElement Cancel => Button("Cancel");

    /// <summary>Answer every reveal or look notice on screen with its OK button, as a player must
    /// (#164: it covers the action buttons until then), and return the settled state.</summary>
    public GameState AcknowledgeReveals(double timeoutS = 60)
    {
        var s = WaitUntilIdle(timeoutS);
        var ok = new UiElement(this, new Selector { Tag = "reveal-ok" });
        while (ok.Exists)
        {
            ok.Click();
            s = WaitUntilIdle(timeoutS);
        }
        return s;
    }

    public UiElement Plate(string owner) => new(this, new Selector { Plate = owner });

    /// <summary>A player's graveyard or exile pile ("Grave" / "Exile"): a click opens it in the fan.</summary>
    public UiElement Pile(string name, string owner = "you") => new(this, new Selector { Button = name, Owner = owner });

    public MulliganView Mulligan => new(this);

    public KeyboardInput Keyboard => new(this);

    public ScreenView Screen => new(this);

    public LayoutView Layout => new(this);

    // ── Waiting ───────────────────────────────────────────────────────────
    internal GameState WaitFor(string until, double timeoutS = 20, int? after = null)
    {
        var args = new JsonObject { ["until"] = until, ["timeout"] = timeoutS };
        if (after is { } a) args["after"] = a;
        var reply = Call("wait", args, TimeSpan.FromSeconds(timeoutS + 15));
        var state = new GameState(reply);
        if (until is "prompt" || until.StartsWith("kind:", StringComparison.Ordinal)) _seenPrompt = state.PromptSeq;
        return state;
    }

    /// <summary>The next prompt after the last one this test waited for (optionally of one kind).</summary>
    public GameState WaitForPrompt(string? kind = null, double timeoutS = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutS);
        while (true)
        {
            var s = WaitFor("prompt", Math.Max(1, (deadline - DateTime.UtcNow).TotalSeconds), _seenPrompt);
            if (kind == null || s.PromptKind == kind) return s;
            if (DateTime.UtcNow > deadline) throw Failed($"waited {timeoutS} s for a {kind} prompt; last was {s.PromptKind}: {s.PromptText}");
        }
    }

    /// <summary>A settled prompt of this kind: the current one if it already is, else the next.</summary>
    public GameState WaitForKind(string kind, double timeoutS = 30)
    {
        var s = WaitUntilIdle(timeoutS);
        return s.PromptKind == kind ? s : WaitForPrompt(kind, timeoutS);
    }

    public GameState WaitUntilIdle(double timeoutS = 20) => WaitFor("idle", timeoutS);

    public GameState WaitUntilStackEmpty(double timeoutS = 30) => WaitFor("stack-empty", timeoutS);

    public GameState WaitUntilEnded(double timeoutS = 30) => WaitFor("ended", timeoutS);

    public GameState WaitForScreen(string screen, double timeoutS = 30) => WaitFor($"screen:{screen}", timeoutS);

    /// <summary>Pass priority (click the primary "Pass" / "Resolve" button) until <paramref name="until"/>
    /// holds at a settled prompt; other prompts end the loop too (the test decides what to do).</summary>
    public GameState PassUntil(Func<GameState, bool> until, int maxPasses = 40)
    {
        for (var i = 0; i < maxPasses; i++)
        {
            var s = AcknowledgeReveals();
            if (until(s) || s.Ended != null) return s;
            if (s.PromptKind != "Priority") throw Failed($"passing stopped at a {s.PromptKind} prompt: {s.PromptText}");
            Primary.Click();
            WaitForPrompt(timeoutS: 60);
        }
        throw Failed($"still not there after {maxPasses} passes");
    }

    /// <summary>Everything on screen a player could act on (cards, buttons, rows, plates).</summary>
    /// <summary>Per hand card, left to right, a window point of the part of it no card to its right
    /// covers: fractions "across" that part and "down" the card, as the fan is now.</summary>
    public IReadOnlyList<HandPoint> HandPoints(float across, float down) =>
        Call("hand-points", new JsonObject { ["across"] = across, ["down"] = down })["points"]!.AsArray()
            .Select(p => new HandPoint(Guid.Parse((string)p!["id"]!), (string)p["name"]!, (float)p["x"]!, (float)p["y"]!)).ToList();

    /// <summary>Per card of the open fan, left to right, the window point "up" its resting place on
    /// the arc (a share of its height).</summary>
    public IReadOnlyList<FanPoint> FanPoints(float up) =>
        Call("fan-points", new JsonObject { ["up"] = up })["points"]!.AsArray()
            .Select(p => new FanPoint(Guid.Parse((string)p!["id"]!), (string)p["name"]!, (float)p["x"]!, (float)p["y"]!, (bool)p["choosable"]!)).ToList();

    /// <summary>Motion on, the cards all but stopped where they are (false: motion off again).</summary>
    public void SlowMotion(bool on) => Act("slow-motion", null, new JsonObject { ["on"] = on });

    /// <summary>A click at a window point the pointer did not travel to (a touch).</summary>
    public void Tap(float x, float y) => Act("click-again", null, new JsonObject { ["at"] = new JsonArray(x, y) });

    /// <summary>What the open fan answers where the pointer rests.</summary>
    public FanAnswers FanAnswers()
    {
        var o = FanState;
        Guid? Id(string key) => o[key] is { } v ? Guid.Parse((string)v!) : null;
        return new FanAnswers(Id("previewed"), Id("magnified"), Id("drawn"), Id("taken"), Id("selected"));
    }

    /// <summary>The pointer travels to a window point and rests there.</summary>
    public void PointerTo(float x, float y) => Act("hover", null, new JsonObject { ["at"] = new JsonArray(x, y) });

    /// <summary>A right click where the pointer rests: it takes no action, the card under it is
    /// <see cref="GameState.Clicked"/>.</summary>
    public void RightClickAgain() => Act("click-again", null, new JsonObject { ["button"] = "right" });

    public IReadOnlyList<ScreenNode> Nodes() => Call("nodes")["nodes"]!.Deserialize<List<ScreenNode>>()!;

    internal ScreenNode? Node(Selector s, bool required = true)
    {
        var r = Call("find", new JsonObject { ["selector"] = JsonSerializer.SerializeToNode(s) });
        var matches = r["matches"]!.Deserialize<List<ScreenNode>>()!;
        var index = s.Position ?? s.Index;
        if (matches.Count > index) return matches[index];
        if (!required) return null;
        throw Failed($"{s}: {(matches.Count == 0 ? "nothing matches" : $"only {matches.Count} match")}. On screen: {r["screen"]}");
    }
}

/// <summary>A snapshot of the client's state (the view model and the action cluster).</summary>
public sealed class GameState(JsonObject o)
{
    public JsonObject Raw => o;
    public string Screen => (string?)o["screen"] ?? "";
    public int PromptSeq => (int?)o["promptSeq"] ?? 0;
    public string? PromptKind => (string?)o["prompt"]?["kind"];
    public string? PromptText => (string?)o["prompt"]?["text"];
    public string? Headline => (string?)o["headline"];
    public string? Hint => (string?)o["hint"];
    public string? PrimaryLabel => (string?)o["primary"]?["label"];
    public bool PrimaryEnabled => (bool?)o["primary"]?["enabled"] ?? false;
    public string? Ended => (string?)o["ended"];
    /// <summary>How often the arena, its glass and the stack's words have been placed.</summary>
    public int InlayPlacements => (int)o["inlay"]!["placements"]!;
    /// <summary>A glass panel is not behind the block it belongs to.</summary>
    public bool GlassStale => (bool)o["inlay"]!["glassStale"]!;
    public bool CombatLineLit => (bool)o["inlay"]!["combatLineLit"]!;
    public string? Rejection => (string?)o["rejection"];
    public string? RejectionShown => (string?)o["rejectionShown"];
    public int Turn => (int?)o["turn"] ?? 0;
    public int Players => (int?)o["players"] ?? 0;
    public bool YourTurn => (bool?)o["yourTurn"] ?? false;
    public string? Phase => (string?)o["phase"];
    public bool ModalOpen => (bool?)o["modalOpen"] ?? false;
    public string? Preview => (string?)o["preview"];

    /// <summary>The card the pointer or keys hold, the one the preview stands beside, and the one
    /// the last click went to.</summary>
    public Guid? Hovered => Id("hovered");
    public Guid? Previewed => Id("previewed");

    /// <summary>The hand cards drawn with the pointer / focus ring.</summary>
    public IReadOnlyList<Guid> Ringed => GameState.Strings(o["ringed"]).Select(Guid.Parse).ToList();
    public Guid? Clicked => Id("clicked");

    private Guid? Id(string key) => o[key] is { } v ? Guid.Parse((string)v!) : null;

    /// <summary>Where the floating preview is drawn, in window pixels; null when none shows.</summary>
    public Majik.Client.Ui.Layout.Box? PreviewRect => o["previewRect"] is JsonArray r
        ? new((float)r[0]!, (float)r[1]!, (float)r[2]!, (float)r[3]!) : null;
    public IReadOnlyList<string> Stack => Strings(o["stack"]);
    public IReadOnlyList<string> Log => Strings(o["log"]);
    public IReadOnlyList<string> Commands => Strings(o["commands"]);
    public PlayerState You => new(o["you"]?.AsObject() ?? new JsonObject());
    public PlayerState Opponent => new(o["opponent"]?.AsObject() ?? new JsonObject());
    /// <summary>Every other player, in turn order (id, name).</summary>
    public IReadOnlyList<(Guid Id, string Name)> Others => (o["others"]?.AsArray() ?? []).Select(x => (Guid.Parse((string)x!["id"]!), (string)x["name"]!)).ToList();
    /// <summary>Whose side of the table is drawn, pinned (or null) and whose turn it is.</summary>
    public string? Shown => (string?)o["shown"];
    public string? Pinned => (string?)o["pinned"];
    public string? Active => (string?)o["active"];

    internal static IReadOnlyList<string> Strings(JsonNode? n) => n?.AsArray().Select(x => (string)x!).ToList() ?? [];

    public override string ToString() => $"{Screen} turn {Turn} {PromptKind}: {PromptText}";
}

/// <summary>A point of a fan card to aim the pointer at, in window pixels.</summary>
public sealed record FanPoint(Guid Id, string Name, float X, float Y, bool Choosable);

/// <summary>What a fan answers for one pointer position: the card previewed, the one drawn largest,
/// the one drawn on top under the pointer, the one a click takes, and the one chosen last.</summary>
public sealed record FanAnswers(Guid? Previewed, Guid? Magnified, Guid? Drawn, Guid? Taken, Guid? Selected);

/// <summary>A point of a hand card to aim the pointer at, in window pixels.</summary>
public sealed record HandPoint(Guid Id, string Name, float X, float Y);

public sealed record CardState(Guid Id, string Name, string Types, bool Tapped, string Highlight, string ManaCost)
{
    public bool IsLand => Types.Contains("Land", StringComparison.Ordinal);
    public bool IsCreature => Types.Contains("Creature", StringComparison.Ordinal);
    public bool IsPlayable => Highlight == "Playable";
}

public sealed class PlayerState(JsonObject o)
{
    public Guid Id => Guid.TryParse((string?)o["id"], out var g) ? g : Guid.Empty;
    public int Life => (int?)o["life"] ?? 0;
    /// <summary>The floating mana, as counts in W, U, B, R, G, C order.</summary>
    public IReadOnlyList<int> Pool => (o["pool"]?.AsArray() ?? []).Select(n => (int)n!).ToList();
    public int HandCount => (int?)o["handCount"] ?? 0;
    public IReadOnlyList<CardState> Hand => Cards(o["hand"]);
    public IReadOnlyList<CardState> Command => Cards(o["command"]);
    public IReadOnlyList<string> CommanderTax => (o["commanderTax"]?.AsArray() ?? []).Select(n => (string)n!).ToList();
    public IReadOnlyList<int> CommanderDamage => (o["commanderDamage"]?.AsArray() ?? []).Select(n => (int)n!).ToList();
    public IReadOnlyList<CardState> Battlefield => Cards(o["battlefield"]);
    public IReadOnlyList<string> Graveyard => GameState.Strings(o["graveyard"]);
    public IReadOnlyList<string> Exile => GameState.Strings(o["exile"]);

    private static List<CardState> Cards(JsonNode? n) => n?.AsArray().Select(c => new CardState(
        Guid.Parse((string)c!["id"]!), (string)c["name"]!, (string?)c["types"] ?? "", (bool?)c["tapped"] ?? false,
        (string?)c["highlight"] ?? "None", (string?)c["manaCost"] ?? "")).ToList() ?? [];
}

/// <summary>Cards in one part of the screen.</summary>
public sealed class CardArea(ClientApp app, string zone, string? owner)
{
    public UiElement Card(string name, int index = 0) => new(app, new Selector { Name = name, Zone = zone, Owner = owner, Index = index });

    public UiElement Card(Guid id) => new(app, new Selector { Id = id, Zone = zone });

    public UiElement At(int position) => new(app, new Selector { Zone = zone, Owner = owner, Position = position });

    public UiElement Top => At(0);
}

/// <summary>The open modal: its cards (tiles), rows and buttons.</summary>
public sealed class ModalView(ClientApp app)
{
    public UiElement Card(string name, int index = 0) => new(app, new Selector { Name = name, Zone = "modal", Index = index });

    public UiElement Row(string tag) => new(app, new Selector { Tag = tag });

    public UiElement Button(string label) => app.Button(label);
}

public sealed class MulliganView(ClientApp app)
{
    public void Keep()
    {
        app.WaitForKind("Mulligan", 60);
        app.Button("Keep hand").Click();
        app.WaitForPrompt(timeoutS: 60);
    }

    /// <summary>Answer the opening-hand question by keyboard: Tab to "Keep hand", Enter.</summary>
    public void KeepByKeyboard()
    {
        app.WaitForKind("Mulligan", 60);
        app.Button("Keep hand").Focus();
        app.Keyboard.Enter();
        app.WaitForPrompt(timeoutS: 60);
    }

    public void TakeMulligan()
    {
        app.WaitForKind("Mulligan", 60);
        app.Button("Mulligan").Click();
        app.WaitForPrompt(timeoutS: 60);
    }
}

/// <summary>One control on screen, found again by its selector at every use.</summary>
public sealed class UiElement(ClientApp app, Selector selector)
{
    public Selector Selector { get; } = selector;

    public ScreenNode Node => app.Node(Selector)!;

    public bool Exists => app.Node(Selector, required: false) != null;

    public UiElement Click()
    {
        app.Act("click", Selector);
        return this;
    }

    /// <summary>A click at a point of the element, as fractions of its size.</summary>
    public UiElement ClickAt(float x, float y)
    {
        app.Act("click", Selector, new JsonObject { ["x"] = x, ["y"] = y });
        return this;
    }

    public UiElement RightClick()
    {
        app.Act("click", Selector, new JsonObject { ["button"] = "right" });
        return this;
    }

    public UiElement Hover()
    {
        app.Act("hover", Selector);
        return this;
    }

    /// <summary>The pointer travels to a point of the element (fractions of its size, where it is
    /// now) and rests there; <see cref="ClientApp.ClickAgain"/> then clicks without moving.</summary>
    public UiElement PointAt(float x, float y)
    {
        app.Act("hover", Selector, new JsonObject { ["x"] = x, ["y"] = y });
        return this;
    }

    /// <summary>Keyboard only: Tab until this has focus.</summary>
    public UiElement Focus()
    {
        app.Act("focus", Selector);
        return this;
    }

    public ElementAssertions Should() => new(app, this);

    public override string ToString() => Selector.ToString();
}

public sealed class ElementAssertions(ClientApp app, UiElement element)
{
    private ScreenNode N => element.Node;

    private ElementAssertions Check(bool ok, string what)
    {
        if (!ok) throw app.Failed($"expected {element} {what}");
        return this;
    }

    public ElementAssertions Glow(Glow glow)
    {
        var n = N;
        return Check(Map(n.Glow) == glow, $"to glow {glow}, but it glows {Map(n.Glow)} ({n.GlowColour}){(n.Dim ? ", dimmed" : "")}");
    }

    public ElementAssertions BeDimmed() => Check(N.Dim, "to be dimmed");

    public ElementAssertions NotBeDimmed() => Check(!N.Dim, "not to be dimmed");

    public ElementAssertions BeEnabled() => Check(N.Enabled, "to be enabled");

    public ElementAssertions BeDisabled() => Check(!N.Enabled, "to be disabled");

    public ElementAssertions HaveFocus() => Check(N.Focused, "to have keyboard focus");

    public ElementAssertions BeTapped() => Check(N.Tapped, "to be tapped");

    public ElementAssertions Exist() => Check(element.Exists, "to be on screen");

    public ElementAssertions NotExist() => Check(!element.Exists, "not to be on screen");

    private static Glow Map(string g) => g switch
    {
        "Playable" => Driver.Glow.Playable,
        "Selectable" => Driver.Glow.Target,
        "Chosen" => Driver.Glow.Chosen,
        "Attacking" => Driver.Glow.Attacking,
        "Blocking" => Driver.Glow.Blocking,
        _ => Driver.Glow.None,
    };
}

/// <summary>The current prompt as the player sees it (kind, the action cluster's words).</summary>
public sealed class PromptView(ClientApp app)
{
    public GameState Now => app.State;

    public PromptAssertions Should() => new(app, app.State);

    /// <summary>Pay with the "Pay automatically" button (a manual-payment game).</summary>
    public void PayAutomatically() => app.Button("Pay automatically").Click();

    /// <summary>The big button (Pass / Resolve / Attack / Done ...).</summary>
    public void Confirm() => app.Primary.Click();
}

public sealed class PromptAssertions(ClientApp app, GameState s)
{
    private PromptAssertions Check(bool ok, string what)
    {
        if (!ok) throw app.Failed($"expected the prompt {what}; it is {s.PromptKind} \"{s.PromptText}\" (headline \"{s.Headline}\", button \"{s.PrimaryLabel}\")");
        return this;
    }

    public PromptAssertions BeKind(string kind) => Check(s.PromptKind == kind, $"to be {kind}");
    public PromptAssertions BeTargets() => BeKind("Targets");
    public PromptAssertions BePriority() => BeKind("Priority");
    public PromptAssertions BePayMana() => BeKind("PayMana");
    public PromptAssertions BeAttackers() => BeKind("Attackers");
    public PromptAssertions BeBlockers() => BeKind("Blockers");

    public PromptAssertions WithHeadline(string text) =>
        Check(s.Headline?.Contains(text, StringComparison.OrdinalIgnoreCase) == true || s.PromptText?.Contains(text, StringComparison.OrdinalIgnoreCase) == true,
            $"to read \"{text}\"");

    public PromptAssertions WithPrimary(string label) =>
        Check(s.PrimaryLabel != null && SelectorResolver.Label(s.PrimaryLabel).Equals(label, StringComparison.OrdinalIgnoreCase), $"to have the button \"{label}\"");

    public PromptAssertions ShowRejection(string text) =>
        Check(s.RejectionShown?.Contains(text, StringComparison.OrdinalIgnoreCase) == true, $"to show the refusal \"{text}\" (shown: \"{s.RejectionShown}\")");
}

public sealed class LogView(ClientApp app, IReadOnlyList<string> lines)
{
    public IReadOnlyList<string> Lines => lines;

    public LogAssertions Should() => new(app, lines);
}

public sealed class LogAssertions(ClientApp app, IReadOnlyList<string> lines)
{
    public LogAssertions ContainLine(string text)
    {
        if (!lines.Any(l => l.Contains(text, StringComparison.OrdinalIgnoreCase)))
            throw app.Failed($"expected a log line containing \"{text}\"; last lines:\n  {string.Join("\n  ", lines.TakeLast(12))}");
        return this;
    }
}

/// <summary>Keyboard-only input.</summary>
public sealed class KeyboardInput(ClientApp app)
{
    public KeyboardInput Press(string key, bool shift = false, bool ctrl = false)
    {
        app.Act("key", null, new JsonObject { ["key"] = key, ["shift"] = shift, ["ctrl"] = ctrl });
        return this;
    }

    public KeyboardInput Tab() => Press("Tab");
    public KeyboardInput ShiftTab() => Press("Tab", shift: true);
    public KeyboardInput Enter() => Press("Enter");
    public KeyboardInput Space() => Press("Space");
    public KeyboardInput Escape() => Press("Escape");
}

/// <summary>Pixels: whole-screen and region goldens under <c>tests/golden/scenarios/</c> (each test has one fixed window size).
/// <c>MAJIK_UPDATE_GOLDEN=1</c> (visual-check.ps1 -UpdateGolden) rewrites them.</summary>
public sealed class ScreenView(ClientApp app)
{
    public string Capture(string name) => (string)app.Call("capture", new JsonObject { ["name"] = name })["path"]!;

    public void ShouldMatchGolden(string name) => Compare(name, null);

    public void RegionShouldMatchGolden(string name, UiElement element) => Compare(name, element.Node.Rect);

    private void Compare(string name, Majik.Client.Ui.Layout.Box? region)
    {
        app.WaitUntilIdle();
        var image = Png.Load(Capture($"{app.TestName}-{name}"));
        if (region is { } r) image = image.Crop((int)r.X, (int)r.Y, (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height));
        var size = $"{image.Width}x{image.Height}";
        var dir = Path.Combine(ClientProcess.RepoRoot, "tests", "golden", "scenarios");
        var baseline = Path.Combine(dir, $"{name}.png");
        if (System.Environment.GetEnvironmentVariable("MAJIK_UPDATE_GOLDEN") == "1")
        {
            Png.Save(image, baseline);
            return;
        }
        if (!File.Exists(baseline)) throw app.Failed($"no golden for '{name}' ({size}); run tools/visual-check.ps1 -Tests ... -UpdateGolden to create it");
        var diff = ImageDiff.Compare(Png.Load(baseline), image);
        if (diff.Passes(ImageDiff.DefaultThreshold)) return;
        Directory.CreateDirectory(app.ArtifactDir);
        var diffPath = Path.Combine(app.ArtifactDir, $"{name}-diff.png");
        Png.Save(diff.Diff, diffPath);
        Png.Save(image, Path.Combine(app.ArtifactDir, $"{name}-actual.png"));
        throw app.Failed(diff.SameSize
            ? $"'{name}' differs from its golden: {diff.ChangedFraction:P3} of pixels changed in {diff.Regions.Count} region(s); diff {diffPath}"
            : $"'{name}' is {size}, its golden is a different size");
    }
}

public sealed class LayoutView(ClientApp app)
{
    /// <summary>The layout audit (layer 1) finds no hard problem on the current screen.</summary>
    public void ShouldBeClean()
    {
        // Deck select has no prompt to settle; the click that led here waited for its frames.
        if (app.State.Screen != "DeckSelect") app.WaitUntilIdle();
        var findings = app.Call("audit", new JsonObject { ["name"] = app.TestName })["findings"]!.AsArray();
        var hard = findings.Where(f => (string?)f!["Severity"]?.ToString() is "0" or "Hard").ToList();
        if (hard.Count > 0)
            throw app.Failed($"layout audit: {hard.Count} finding(s):\n  " + string.Join("\n  ", hard.Select(f => $"{f!["Rule"]} {f["NodePath"]}: {f["Detail"]}")));
    }
}
