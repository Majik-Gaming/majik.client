using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Presentation.Match;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table;

/// <summary>The persistent game log at the far right, oldest at the top and newest at the
/// bottom (<see cref="LogSections"/>): each turn's header is a separator above its lines. It
/// follows new lines unless the player has scrolled up; then "New entries" jumps back down.</summary>
public partial class LogPanel : PanelContainer
{
    private const int ShownTurns = 12;
    private readonly RichTextLabel _text;
    private readonly Button _newEntries;
    private const int EntriesPerFrame = 32;
    private readonly List<(string? Header, LogEntry? Entry)> _shown = [];
    private (string? Header, LogEntry? Entry)[] _wanted = [];
    private string _you = "";
    private string[] _others = [];

    /// <summary>The widen button: widen or narrow the column.</summary>
    public event Action? WidthToggled;

    private readonly Button _widen;
    private readonly Button _answers;

    /// <summary>The "Answers" button: show what is answered for you.</summary>
    public event Action? AnswersPressed;

    /// <summary>The button, shown while any answer is given for you (the Tab ring).</summary>
    public Button AnswersButton => _answers;

    public int Answers
    {
        set
        {
            _answers.Visible = value > 0;
            _answers.Text = $"Auto {value}  (R)";
        }
    }

    /// <summary>Wide (the widen button pressed) or compact (board E's narrow column).</summary>
    public bool Wide
    {
        set
        {
            _widen.TooltipText = value ? "Narrow the log" : "Widen the log";
            _widen.Text = value ? "›‹" : "‹›";
        }
    }

    /// <summary>The pointer is over a linked line (a trigger's AbilityId), or left it (null).</summary>
    public event Action<Guid?>? LinkHovered;
    // False only after the player scrolls away from the newest line (wheel, drag, keys).
    private bool _following = true;

    public LogPanel()
    {
        ThemeTypeVariation = V.Log;
        _text = new RichTextLabel { BbcodeEnabled = true, SelectionEnabled = false, ScrollActive = true, ScrollFollowing = true, MetaUnderlined = false };
        _text.MetaHoverStarted += meta => LinkHovered?.Invoke(Guid.TryParse(meta.AsString(), out var id) ? id : null);
        _text.MetaHoverEnded += _ => LinkHovered?.Invoke(null);
        _text.SizeFlagsVertical = SizeFlags.ExpandFill;
        _text.AddThemeConstantOverride("line_separation", Tokens.LogLineGap);
        _newEntries = Button("New entries ↓", V.ChipSmall, JumpToEnd);
        _newEntries.Visible = false;
        _newEntries.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        var bar = _text.GetVScrollBar();
        bar.ValueChanged += _ =>
        {
            if (!AtEnd) return;
            _following = true;
            _newEntries.Visible = false;
        };
        bar.Scrolling += () => _following = AtEnd;
        _text.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } or InputEventKey or InputEventPanGesture)
                Callable.From(() => _following = AtEnd).CallDeferred();
        };
        _widen = Button("‹›", V.Icon, () => WidthToggled?.Invoke());
        _widen.TooltipText = "Widen the log";
        _widen.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        var title = Label("Log", V.Eyebrow);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _answers = Button("", V.ChipSmall, () => AnswersPressed?.Invoke());
        _answers.TooltipText = "Answers given for you (\"always choose this\"): see them and switch them off";
        _answers.Visible = false;
        _answers.FocusMode = FocusModeEnum.All;
        AddChild(VBox(8, HBox(4, title, _answers, _widen), _text, _newEntries));
    }

    private bool AtEnd
    {
        get
        {
            var bar = _text.GetVScrollBar();
            return bar.Value + bar.Page >= bar.MaxValue - 4;
        }
    }

    private void JumpToEnd()
    {
        _text.ScrollToLine(Math.Max(0, _text.GetLineCount() - 1));
        _text.ScrollFollowing = true;
        _following = true;
        _newEntries.Visible = false;
    }

    /// <param name="you">The viewer's name, and <paramref name="others"/> every other player's short
    /// name: each is coloured where a line names it.</param>
    public void Render(IReadOnlyList<LogEntry> log, string you, IReadOnlyList<string> others)
    {
        var wanted = LogSections.Of(log, ShownTurns).SelectMany(section =>
            (section.Header is { } header ? new[] { ((string?)header, (LogEntry?)null) } : [])
                .Concat(section.Lines.Select(entry => ((string?)null, (LogEntry?)entry)))).ToArray();
        var sameNames = you == _you && others.SequenceEqual(_others);
        if (sameNames && wanted.SequenceEqual(_wanted)) return;
        var keep = _text.GetVScrollBar().Value;
        // Folding can revise earlier lines. Append only when the text already on screen
        // still matches the start of the new log.
        if (!sameNames || !_shown.SequenceEqual(wanted.Take(_shown.Count)))
        {
            _text.Clear();
            _shown.Clear();
        }
        _you = you;
        if (!sameNames) _others = others.ToArray();
        _wanted = wanted;
        if (_following) _text.ScrollFollowing = true;
        else
        {
            _text.ScrollFollowing = false;
            Callable.From(() => _text.GetVScrollBar().Value = keep).CallDeferred();
            _newEntries.Visible = true;
        }
        SetProcess(_shown.Count < _wanted.Length);
    }

    public override void _Ready() => SetProcess(_shown.Count < _wanted.Length);

    public override void _Process(double delta)
    {
        var count = Math.Min(EntriesPerFrame, _wanted.Length - _shown.Count);
        var entries = _wanted.AsSpan(_shown.Count, count);
        var gap = $"\n[font_size={Tokens.LogEntryGap}] [/font_size]\n";
        var text = new System.Text.StringBuilder();
        foreach (var item in entries)
        {
            if (_shown.Count > 0) text.Append(gap);
            text.Append(Format(item.Header, item.Entry));
            _shown.Add(item);
        }
        if (text.Length > 0) _text.AppendText(text.ToString());
        if (_shown.Count == _wanted.Length) SetProcess(false);
    }

    private string Format(string? header, LogEntry? entry)
    {
        string Names(string text) =>
            Colour(_others.Aggregate(text, (t, name) => Colour(t, name, Tokens.BotName)), _you, Tokens.YouName);
        if (header != null)
        {
            var title = Names(Escape(header).Replace("You's turn", "Your turn"));
            return $"[font_size={Tokens.FontSmall}][color=#{Tokens.TextFaint.ToHtml(false)}]{title}[/color][/font_size]";
        }

        var e = entry!;
        var text = Escape(e.Text);
        if (e.EventType == "PromptDefect") text = $"[color=#{Tokens.Danger.ToHtml(false)}]{text}[/color]";
        text = ManaBbcode.Pips(Names(text));
        return e.Link is Guid link ? $"[url={link}]{text}[/url]" : text;
    }

    private static string Escape(string s) => s.Replace("[", "[lb]");

    private static string Colour(string text, string name, Color colour) =>
        string.IsNullOrEmpty(name) ? text : text.Replace(name, $"[color=#{colour.ToHtml(false)}]{name}[/color]");
}

/// <summary>
/// The enlarged card on hover (#77, owner decision 2026-12-03): it floats beside the hovered card,
/// on whichever side has room (<see cref="Majik.Client.Ui.Layout.PreviewPlacement"/>: right first,
/// vertically centred on it, inside the window), about 1.7 times the old docked preview
/// (<see cref="Tokens.PreviewFloatScale"/> x <see cref="Tokens.PreviewDocked"/>), over the board
/// and under modals. It never covers the hovered card or <see cref="KeepClear"/> (the action
/// cluster, the log column, the stack's words);
/// with too little room it shrinks. The note (face-down, on the stack, what changed) travels under
/// the card. Its text is drawn in MSDF fonts (<see cref="NightglassTheme.PreviewTheme"/>), so it
/// stays sharp at this size.
/// </summary>
public partial class PreviewPanel : Control
{
    private readonly CardNode _card = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false, Preview = true };
    private readonly Label _note = Label("", V.Small, HorizontalAlignment.Center, wrap: true);
    // What the card has that is not native to it (#267): one line each, in the added blue, after the note.
    private readonly Label _added = Label("", V.Added, HorizontalAlignment.Left, wrap: true);
    private readonly Panel _notePanel = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
    private Control? _anchor;
    private Majik.Client.Ui.Board.CardFace? _anchorFace;
    private Rect2 _placedFor;

    /// <summary>Between the card and the note under it.</summary>
    private const float NoteGap = 8;

    public PreviewPanel()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_card);
        _card.FrameHeightChanged += () => Callable.From(Place).CallDeferred();
        // The note's panel is the theme's info panel, laid out by hand (an autowrapped label in a
        // container can report its height from a narrow first pass and stretch the panel).
        _notePanel.ThemeTypeVariation = V.Info;
        // Clipped, so its minimum height is not a narrow pass's wrap: NoteHeight sizes it to the text.
        _note.ClipText = true;
        _notePanel.AddChild(_note);
        _added.ClipText = true;
        _added.MouseFilter = MouseFilterEnum.Ignore;
        _notePanel.AddChild(_added);
        AddChild(_notePanel);
        Resized += Place;
    }

    /// <summary>The card the preview shows (what an arrow must not cross).</summary>
    public Control Card => _card;

    /// <summary>Global rects the preview never covers (the action cluster, the log column).</summary>
    public Func<IEnumerable<Rect2>>? KeepClear { get; set; }

    /// <summary>Global rects the preview keeps off while it can stay at least
    /// <see cref="Tokens.PreviewDocked"/> wide (the hand): readable comes first.</summary>
    public Func<IEnumerable<Rect2>>? KeepClearWhenRoom { get; set; }

    /// <summary>The hovered card's rect as the preview avoids it (global; its final place, so a hand
    /// card rising on hover is never covered); null when nothing is shown.</summary>
    public Func<Control, Rect2>? AnchorRect { get; set; }

    /// <summary>The card the preview stands beside.</summary>
    public Control? Beside => _anchor;

    /// <summary>What the preview shows changed (its text may have moved).</summary>
    public event Action? Changed;

    /// <summary>The name the preview shows now, null when it shows none (scenario state).</summary>
    public string? ShownName => _card.Visible ? _card.Face.Name : null;

    /// <summary>Audit (#77): the floating preview as drawn (card and note, global), the card it
    /// previews, or null when nothing is shown.</summary>
    public (Rect2 Overlay, Rect2? Anchor)? Shown => !_card.Visible ? null
        : (_notePanel.Visible ? CardRect.Merge(_notePanel.GetGlobalRect()) : CardRect,
           _anchor != null && IsInstanceValid(_anchor) ? _placedFor : null);

    private Rect2 CardRect
    {
        get
        {
            var t = _card.GetGlobalTransformWithCanvas();
            return new Rect2(t.Origin, new Vector2(CardNode.Canonical.X, _card.FrameHeight) * t.Scale);
        }
    }

    /// <summary>Show <paramref name="face"/> beside <paramref name="anchor"/> (the hovered card), or
    /// hide the preview (null).</summary>
    public void Show(Majik.Client.Ui.Board.CardFace? face, Control? anchor = null)
    {
        _anchor = anchor;
        _anchorFace = face;
        // A face-down permanent: its controller looks at the real card (CR 708.6); anyone else
        // sees the back and what it is (a 2/2 creature), never more.
        var note = face is { IsFaceDown: true }
            ? face.Peek != null ? "Face-down: only you can see this" : "Face-down permanent: a creature with no name"
            : null;
        if (face?.Peek is { } peek) face = peek;
        // An ability on the stack: with its text, the ability itself over its card (all of the
        // text); without, its source card in full.
        _card.AbilityTextLines = 12;
        if (face?.Source is { } source)
        {
            note = $"On the stack: {face.Name} ({face.TypeLine.ToLowerInvariant()})";
            if (face.RulesText.Length == 0) face = source;
        }
        if (face == null || (face.IsHidden && !face.IsFaceDown) || anchor == null)
        {
            Clear();
            return;
        }
        // What differs from the printed card: the current P/T, keywords gained (#3785); then what
        // the game's format says of the card (#183: restricted, banned, not legal).
        note = Majik.Client.Ui.Board.PreviewNote.For(face, note ?? face.StateNote,
            Autoload.SessionHost.Instance.Options?.Format ?? Majik.Client.Session.MatchFormat.Modern);
        _note.Text = note ?? "";
        _note.Visible = note != null;
        // Then what an effect added, in blue (#267): the same lines wherever a card shows them.
        _added.Text = Majik.Client.Ui.Board.AddedText.Block(face.Added);
        _added.Visible = face.Added.Count > 0;
        _notePanel.Visible = note != null || face.Added.Count > 0;
        // The frame grows downward to show the whole rules text: as tall as the window holds at
        // the old preview's width (placement then scales the card to fit).
        var room = Size.Y - Majik.Client.Ui.Layout.PreviewPlacement.Margin * 2 - NoteHeight(Tokens.PreviewDocked);
        _card.PreviewMaxHeight = Mathf.Max(CardNode.Canonical.Y, room * CardNode.Canonical.X / Tokens.PreviewDocked);
        _card.SetFace(face);
        _card.SetLook(Majik.Client.Ui.Board.CardGlow.None, false);
        _card.Visible = true;
        _placedFor = default;
        Place();
        Changed?.Invoke();
    }

    public void RefreshBoardCard(BoardView board)
    {
        if (_anchor is not CardNode card || !IsInstanceValid(card) || card.GetParent() != board) return;
        if (board.NodeOf(card.Key) != card || !card.IsVisibleInTree()) Clear();
        else if (_anchorFace != card.Face) Show(card.Face, card);
    }

    private void Clear()
    {
        var was = _card.Visible;
        _anchor = null;
        _anchorFace = null;
        _card.Visible = false;
        _notePanel.Visible = false;
        if (was) Changed?.Invoke();
    }

    // The info panel's box (its margins are the note's padding).
    private StyleBox NoteBox => GetThemeStylebox("panel", V.Info);

    // The panel's height at a width: its wrapped note, then the added lines, plus the panel's margins.
    private float NoteHeight(float width)
    {
        if (!_notePanel.Visible) return 0;
        var box = NoteBox;
        var inner = width - box.GetMinimumSize().X;
        var h = box.GetMinimumSize().Y;
        if (_note.Visible && _note.Text.Length > 0) h += TextHeight(_note, inner);
        if (_added.Visible && _added.Text.Length > 0) h += TextHeight(_added, inner) + (_note.Visible ? AddedGap : 0);
        return Mathf.Ceil(h);
    }

    /// <summary>Between the note and the added lines.</summary>
    private const float AddedGap = 6;

    // A label's wrapped height at a width; the measure leaves out line spacing and the label may wrap a
    // little earlier, so a line of slack.
    private static float TextHeight(Label l, float inner)
    {
        var font = l.GetThemeFont("font");
        var size = l.GetThemeFontSize("font_size");
        var lines = Mathf.CeilToInt(font.GetMultilineStringSize(l.Text, l.HorizontalAlignment, inner, size).Y / font.GetHeight(size)) + 1;
        return lines * (font.GetHeight(size) + l.GetThemeConstant("line_spacing"));
    }

    public override void _Process(double delta)
    {
        if (!_card.Visible || _anchor == null) return;
        // The hovered card left the board: nothing to show beside.
        if (!IsInstanceValid(_anchor) || !_anchor.IsVisibleInTree()) Clear();
        // The hovered card settles after the hover (a hand card rises): follow its final place.
        else if (!Same(AnchorOf(_anchor), _placedFor)) Place();
    }

    private static bool Same(Rect2 a, Rect2 b) => a.Position.DistanceTo(b.Position) < 0.5f && a.Size.DistanceTo(b.Size) < 0.5f;

    private Rect2 AnchorOf(Control anchor) => AnchorRect?.Invoke(anchor) ?? anchor.GetGlobalRect();

    private void Place()
    {
        if (!_card.Visible) return;
        if (_anchor == null || !IsInstanceValid(_anchor))
        {
            Clear();
            return;
        }
        var origin = GetGlobalRect().Position;
        var window = new Majik.Client.Ui.Layout.Box(origin.X, origin.Y, Size.X, Size.Y);
        var anchor = AnchorOf(_anchor);
        _placedFor = anchor;
        static Majik.Client.Ui.Layout.Box B(Rect2 r) => new(r.Position.X, r.Position.Y, r.Size.X, r.Size.Y);
        static List<Majik.Client.Ui.Layout.Box> Boxes(Func<IEnumerable<Rect2>>? rects) =>
            (rects?.Invoke() ?? []).Where(r => r.Size.X > 0 && r.Size.Y > 0).Select(B).ToList();
        var clear = Boxes(KeepClear);
        var soft = Boxes(KeepClearWhenRoom);
        var width = Tokens.PreviewDocked * Tokens.PreviewFloatScale;
        var height = width * _card.FrameHeight / CardNode.Canonical.X;
        // The note is measured at the narrowest width the card may take (it only gets shorter wider).
        // A P/T plaque hangs off the card's bottom corner (about 20 canonical px): the note goes under it.
        var gap = NoteGap + (_card.PlaqueBadge != null ? 20 * width / CardNode.Canonical.X : 0);
        var below = _notePanel.Visible ? gap + NoteHeight(Tokens.PreviewDocked * Majik.Client.Ui.Layout.PreviewPlacement.LastResort) : 0;
        Majik.Client.Ui.Layout.PreviewSpot? At(List<Majik.Client.Ui.Layout.Box> keep) =>
            Majik.Client.Ui.Layout.PreviewPlacement.Place(window, B(anchor), keep, width, height, Tokens.PreviewDocked, below);
        var found = soft.Count > 0 ? At([.. clear, .. soft]) : null;
        if (found is not { } roomy || roomy.Card.Width < Tokens.PreviewDocked - 0.5f) found = At(clear);
        if (found is not { } spot)
        {
            _card.Visible = false;
            _notePanel.Visible = false;
            return;
        }
        var c = spot.Card;
        _card.MoveTo(new Majik.Client.Ui.Layout.Placement(new Majik.Client.Ui.Layout.Box(c.X - origin.X, c.Y - origin.Y, c.Width, c.Height * CardNode.Canonical.Y / _card.FrameHeight), 0, 0), false);
        if (_notePanel.Visible)
        {
            // The label wraps at the card's width, inside the panel's margins.
            var box = NoteBox;
            var innerWidth = c.Width - box.GetMinimumSize().X;
            var y = box.GetMargin(Side.Top);
            if (_note.Visible)
            {
                _note.CustomMinimumSize = new Vector2(innerWidth, 0);
                _note.Position = new Vector2(box.GetMargin(Side.Left), y);
                _note.Size = new Vector2(innerWidth, 1);
                // The label's own wrap at this width decides its lines.
                _note.Size = new Vector2(innerWidth, _note.GetLineCount() * (_note.GetLineHeight() + _note.GetThemeConstant("line_spacing")));
                y += _note.Size.Y + AddedGap;
            }
            if (_added.Visible)
            {
                _added.CustomMinimumSize = new Vector2(innerWidth, 0);
                _added.Position = new Vector2(box.GetMargin(Side.Left), y);
                _added.Size = new Vector2(innerWidth, 1);
                _added.Size = new Vector2(innerWidth, _added.GetLineCount() * (_added.GetLineHeight() + _added.GetThemeConstant("line_spacing")));
                y += _added.Size.Y;
            }
            else y -= AddedGap;
            var noteHeight = y + box.GetMargin(Side.Bottom);
            _notePanel.Position = new Vector2(c.X - origin.X, c.Bottom + gap * c.Width / width - origin.Y);
            _notePanel.Size = new Vector2(c.Width, noteHeight);
        }
        Changed?.Invoke();
    }
}
