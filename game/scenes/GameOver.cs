using Godot;
using FileAccess = Godot.FileAccess;
using Majik.Client.Game.Autoload;
using Majik.Client.Game.Theme;
using Majik.Client.Game.Ui;
using Majik.Client.Presentation.Match;
using Majik.Client.Session;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Scenes;

/// <summary>Game over (End.dc.html, right half; #20), in a panel over the final board: the result, the final blow (the last damage
/// event's source card and amount, or what ended the game instead: decking, poison, a concession,
/// an effect), counts from the game's events (<see cref="GameRecap"/>), and play again / change
/// decks / review the log / main menu. Victory is warm, defeat cool blue, a draw grey. A fault says
/// so plainly and can save the log.</summary>
public partial class GameOver : Control
{
    private static SessionHost Host => SessionHost.Instance;

    private readonly ColorRect _dim = new() { Color = Tokens.EndDim, MouseFilter = MouseFilterEnum.Ignore };
    private Button _play = null!;
    public Action? ReviewPhasedOut { get; init; }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var r = Host.LastResult!;
        var outcome = r.Ended.Outcome;
        // The loop safety net ends a runaway game as a draw (both players lose at once, CR 104.4a):
        // a draw in the neutral layout, but said to be an engine fault, with the log to save.
        var safetyNet = outcome == GameOutcome.Draw && r.SafetyNet != null;
        AddChild(_dim.Full());

        var view = r.FinalView;
        var recap = r.Recap;
        // The other player by name, whoever sits there (the bot is "Bot", a friend their own
        // name); at a larger table the line speaks of all of them.
        var others = view.Others;
        var only = others is [var one] ? one : null;
        var them = only?.ShortName;
        var title = r.ConnectionText != null && outcome == GameOutcome.Faulted ? "Game over" : outcome switch
        {
            GameOutcome.Won => "Victory",
            GameOutcome.Lost => "Defeat",
            GameOutcome.Draw => "Draw",
            _ => "The engine stopped",
        };
        var reason = r.ConnectionText ?? outcome switch
        {
            GameOutcome.Lost when recap?.Ending == EndingKind.Conceded => "You conceded the game.",
            GameOutcome.Won when only == null => "Every other player lost the game.",
            GameOutcome.Won when only.Life <= 0 => $"{them}'s life reached 0.",
            GameOutcome.Won => $"{them} lost the game.",
            GameOutcome.Lost when view.You.Life <= 0 => "Your life reached 0.",
            GameOutcome.Lost => "You lost the game.",
            GameOutcome.Draw when safetyNet => "The game was stopped as a draw because it stopped making progress. This is an engine fault.",
            GameOutcome.Draw when view.TurnNumber >= r.Options.MaxTurns => $"The game reached the {r.Options.MaxTurns}-turn limit.",
            GameOutcome.Draw => "The game was drawn.",
            _ => "The rules engine hit an error and the game could not continue. This is a defect, not your doing.",
        };
        var titleLabel = Label(title, outcome switch { GameOutcome.Won => V.ResultTitle, GameOutcome.Lost => V.ResultDefeat, _ => V.ResultDraw },
            HorizontalAlignment.Center);
        titleLabel.VerticalAlignment = VerticalAlignment.Center;
        var halo = outcome switch { GameOutcome.Won => Tokens.VictoryHalo, GameOutcome.Lost => Tokens.DefeatHalo, _ => Tokens.DrawHalo };
        var titleBox = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        titleBox.AddChild(Halo(halo));
        titleBox.AddChild(titleLabel);
        titleBox.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        // An ending that is not damage: the recap's sentence is the line under the word.
        if (recap is { Ending: EndingKind.Conceded or EndingKind.Poison or EndingKind.Decked or EndingKind.LifeLoss or EndingKind.Other })
            reason = recap.Line;
        var turns = recap?.Turns ?? view.TurnNumber;
        var column = VBox(10,
            Label($"Turn {turns} · {r.Options.PlayerDeckLabel} against {r.Options.Against(BuiltInDecks.Label)}", V.Eyebrow, HorizontalAlignment.Center),
            titleBox,
            Label(reason, V.Line, HorizontalAlignment.Center, wrap: true).MinSize(560, 0));

        if (outcome == GameOutcome.Faulted)
        {
            var fault = new RichTextLabel { Text = r.Ended.FaultText ?? "(no details)", SelectionEnabled = true, FitContent = false }.MinSize(640, 160);
            column.AddChild(Panel(V.Info, fault));
        }
        else if (recap != null)
        {
            if (recap.Ending is EndingKind.Damage or EndingKind.CommanderDamage) column.AddChild(Margin(FinalBlow(recap, outcome), 0, 18, 0, 0));
            var biggest = recap.BiggestHit is { } hit ? hit.SourceName is { } name ? $"biggest hit ({name})" : "biggest hit" : "biggest hit";
            var stats = HBox(12,
                Stat(recap.Turns.ToString(), "turns"),
                Stat(recap.DamageDealt.ToString(), $"damage to {them ?? "the others"}"),
                Stat(recap.DamageTaken.ToString(), "damage to you"),
                Stat(recap.SpellsCast.ToString(), "spells you cast"),
                Stat(recap.CardsDrawn.ToString(), "cards you drew"),
                Stat(recap.BiggestHit?.Amount.ToString() ?? "–", biggest));
            stats.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            column.AddChild(Margin(stats, 0, 18, 0, 0));
            // CR 708.9: what the engine turned up at the end (no modal: nothing waits on it, and the result stays in view).
            if (recap.EndRevealLine(view) is { } turnedUp)
                column.AddChild(Margin(Label(turnedUp, V.Muted, HorizontalAlignment.Center, wrap: true).MinSize(560, 0), 0, 14, 0, 0));
        }

        var status = Label("", V.Muted, HorizontalAlignment.Center, wrap: true).MinSize(420, 0);
        // Online: no rematch here (host again from the menu).
        var play = r.Online
            ? Button("Main menu", V.Primary, () => Host.GoTo(Screens.MainMenu), 64).MinSize(260, 64)
            : Button("Play again", V.Primary, PlayAgain, 64).MinSize(260, 64);
        var buttons = HBox(12, play);
        if (!r.Online) buttons.AddChild(Button("Change decks", V.Secondary, () => Host.GoTo(Screens.DeckSelect), 52));
        buttons.AddChild(Button("Review the game log", V.Secondary, () => AddChild(new LogModal(r.Log)), 52));
        if (outcome == GameOutcome.Faulted || safetyNet)
            buttons.AddChild(Button("Save the log to a file", V.Secondary, () => status.Text = SaveLog(r), 52));
        if (!r.Online) buttons.AddChild(Button("Main menu", V.Secondary, () => Host.GoTo(Screens.MainMenu), 52));
        foreach (var b in buttons.GetChildren().OfType<Button>().Skip(1)) { b.SizeFlagsVertical = SizeFlags.ShrinkCenter; b.CustomMinimumSize = new Vector2(Tokens.EndButtonMinWidth, 52); }
        buttons.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        column.AddChild(Margin(buttons, 0, 12, 0, 0));
        var ring = buttons.GetChildren().OfType<Button>().ToList();
        if (ReviewPhasedOut is { } review && view.Players.Any(p => p.PhasedOut.Count > 0))
        {
            var phased = Button("Review phased-out permanents", V.Secondary, review);
            phased.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            column.AddChild(phased);
            ring.Add(phased);
        }
        column.AddChild(status);
        var centre = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore }.Full();
        centre.AddChild(Panel(V.Glass, column));
        AddChild(centre);
        _play = play;
        // Tab stays among the result's own buttons, not the board behind.
        Callable.From(() =>
        {
            for (var i = 0; i < ring.Count; i++)
            {
                ring[i].FocusNext = ring[i].GetPathTo(ring[(i + 1) % ring.Count]);
                ring[i].FocusPrevious = ring[i].GetPathTo(ring[(i - 1 + ring.Count) % ring.Count]);
            }
            FocusPrimary();
        }).CallDeferred();
        Debug.MotionTrace.Mark("game-over", null); // no subject: the strip runs until the screen is still
    }

    /// <summary>Keyboard focus goes to Play again (or Main menu, online).</summary>
    public void FocusPrimary() => _play.GrabFocus();

    /// <summary>The result's accent (#291): the board dims behind the panel, which is there and
    /// working from the first frame. False under reduce motion.</summary>
    public bool Accent()
    {
        if (Motion.Reduced) return false;
        _dim.Modulate = Colors.White with { A = 0 };
        _dim.CreateTween().TweenProperty(_dim, "modulate:a", 1f, Tokens.ResultFadeSeconds);
        return true;
    }

    /// <summary>The final blow (mockup: the card large, ringed in the result's colour, "Final blow"
    /// and one line); for an ending that is not damage, only the line ("How it ended").</summary>
    private static Control FinalBlow(GameRecap recap, GameOutcome outcome)
    {
        var card = recap.FinalBlow?.SourceName is { } name ? name : null;
        var text = VBox(6,
            Label(recap.Ending == EndingKind.CommanderDamage ? "Commander damage" : card != null ? "Final blow" : "How it ended", V.Eyebrow),
            Label(recap.Line, V.Line, wrap: true).MinSize(Tokens.FinalBlowLineWidth, 0));
        text.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        var row = HBox(18);
        row.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        if (card != null)
        {
            var size = Tokens.CardModal;
            var holder = new Control { CustomMinimumSize = size, MouseFilter = MouseFilterEnum.Ignore };
            var (ring, halo) = outcome == GameOutcome.Won ? (Tokens.Gold, Tokens.VictoryHalo) : (Tokens.DefeatInk, Tokens.DefeatHalo);
            var glow = new Panel { MouseFilter = MouseFilterEnum.Ignore, Size = size };
            glow.AddThemeStyleboxOverride("panel", NightglassTheme.Glow(ring, halo, size.X, glowSize: 40));
            holder.AddChild(glow);
            var node = new Table.CardNode { Zone = Majik.Client.Ui.Board.BoardZone.Modal, KeyboardFocusable = false, MouseFilter = MouseFilterEnum.Ignore };
            node.SetFace(Majik.Client.Ui.Board.CardFace.FromName(card, Majik.Client.Presentation.Cards.CardInfoService.Shared));
            node.MoveTo(new Majik.Client.Ui.Layout.Placement(new Majik.Client.Ui.Layout.Box(0, 0, size.X, size.Y), 0, 0), false);
            holder.AddChild(node);
            row.AddChild(holder);
        }
        row.AddChild(text);
        return row;
    }

    /// <summary>A soft radial glow in <paramref name="colour"/>, fading to nothing at its edge.</summary>
    private static TextureRect Halo(Color colour)
    {
        var g = new Gradient();
        g.SetColor(0, colour);
        g.SetColor(1, colour with { A = 0 });
        g.AddPoint(0.45f, colour with { A = colour.A * 0.45f });
        return new TextureRect
        {
            MouseFilter = MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            CustomMinimumSize = Tokens.ResultHalo,
            Texture = new GradientTexture2D
            {
                Gradient = g, Fill = GradientTexture2D.FillEnum.Radial,
                FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(0.5f, 0f), Width = 128, Height = 64,
            },
        };
    }

    private static Control Stat(string value, string caption)
    {
        var c = Label(caption, V.Muted, wrap: true);
        return Panel(V.Info, VBox(2, Label(value, V.Numeral), c)).MinSize(Tokens.StatMinWidth, 0);
    }

    /// <summary>Same decks, a new seed.</summary>
    public void PlayAgain()
    {
        var o = Host.LastResult!.Options;
        var seed = Host.Args.Has("autoplay") ? o.Seed + 1 : System.Random.Shared.Next(1, 1_000_000);
        Host.StartLocalGame(o with { Seed = seed });
    }

    private static string SaveLog(MatchResult r)
    {
        var dir = "user://logs";
        DirAccess.MakeDirRecursiveAbsolute(dir);
        var path = $"{dir}/game-{SessionHost.Now:yyyyMMdd-HHmmss}.txt";
        using var f = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (f == null) return $"Could not write {path}.";
        foreach (var line in GameLogExport.Lines(r.Options, r.Online, r.Ended, r.SafetyNet, r.Log))
            f.StoreLine(line);
        return "Saved to " + ProjectSettings.GlobalizePath(path);
    }
}

/// <summary>The game log in a modal.</summary>
public partial class LogModal : ModalShell
{
    public LogModal(IReadOnlyList<Presentation.Match.LogEntry> log)
    {
        PanelWidth = 720;
        Set("Game log", "What happened", $"{log.Count} entries, oldest first.");
        var text = new RichTextLabel { SelectionEnabled = true, ScrollFollowing = false }.MinSize(0, 480);
        text.Text = string.Join('\n', Presentation.Match.LogSections.Of(log)
            .SelectMany(sec => (sec.Header != null ? new[] { $"── {sec.Header} ──" } : []).Concat(sec.Lines.Select(e => e.Text))));
        Body.AddChild(text);
        AddButton("Close", V.Secondary, Close);
        FocusFirstButton();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }
}
