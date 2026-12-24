using System.Globalization;
using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui.Builder;

/// <summary>
/// The deck being built: the commander, the cards by kind, and how many of how many. A row has its
/// count in a box to type into, "-" and "+"; by keyboard the column is one stop, the arrows move
/// between rows, "+" and "-" change the count and Delete takes the card out.
/// </summary>
public partial class DeckColumn : VBoxContainer
{
    private readonly VBoxContainer _list = new();
    private readonly ScrollContainer _scroll;
    private readonly Label _count = Label("", V.Heading);
    private readonly Label _hint = Label("", V.Muted);
    private readonly Label _none = Label("", V.Sub, HorizontalAlignment.Center, wrap: true);
    private readonly Dictionary<(string Section, string Name), Row> _rows = new();
    private readonly Dictionary<string, Label> _titles = new();
    private DeckBuilderModel _model = null!;
    private Control? _reveal;
    private int _revealIn;

    public event Action? ChangeCommander;

    public event Action<string?>? Pointed;

    public DeckColumn()
    {
        AddThemeConstantOverride("separation", 8);
        _list.AddThemeConstantOverride("separation", 2);
        _list.Expand();
        _scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }.Expand(true, true);
        _scroll.AddChild(Margin(_list, 6, 4, 10, 4).Expand());
        _hint.Text = BuilderCopy.DeckHint;
        _hint.ClipText = true;
        var frame = Panel(V.Well, _scroll).Expand(true, true);
        AddChild(frame);
        var foot = HBox(12, _count, _hint);
        _hint.Expand();
        _hint.HorizontalAlignment = HorizontalAlignment.Right;
        AddChild(foot);
    }

    public void Use(DeckBuilderModel model) => _model = model;

    /// <summary>The controls the keyboard stops at, one a row, in order.</summary>
    public IReadOnlyList<Control> Stops => _list.GetChildren().OfType<Row>().Select(r => r.Stop).ToList();

    /// <summary>Take a count that is typed and not entered yet, before the deck is written.</summary>
    public void CommitTyped()
    {
        foreach (var row in _rows.Values.ToList()) row.Commit();
    }

    /// <summary>The control is a text box with typing of its own to take back: a count box only
    /// while what it holds is not entered yet.</summary>
    public bool Typing(Control owner) => _rows.Values.All(r => !r.Stop.Equals(owner) || r.Typed);

    /// <summary>Put back the count being typed over; false when none is.</summary>
    public bool GiveUpTyping() => _rows.Values.Any(r => r.GiveUp());

    /// <summary>Draw the deck as it is now. A count being typed is left alone.</summary>
    public void Refresh()
    {
        var sections = _model.Sections;
        _count.Text = _model.CountText;
        var wanted = sections.SelectMany(s => s.Rows.Select(r => (s.Title, r.Name))).ToHashSet();
        var focused = GetViewport()?.GuiGetFocusOwner();
        Row? lost = null;
        var at = 0;
        foreach (var (key, row) in _rows.Where(r => !wanted.Contains(r.Key)).ToList())
        {
            if (focused != null && row.IsAncestorOf(focused)) { lost = row; at = row.GetIndex(); }
            _rows.Remove(key);
            _list.RemoveChild(row);
            row.QueueFree();
        }
        foreach (var (title, label) in _titles.Where(t => sections.All(s => s.Title != t.Key)).ToList())
        {
            _titles.Remove(title);
            _list.RemoveChild(label);
            label.QueueFree();
        }

        // The one card just added or counted up is scrolled to, so the player sees it went in.
        var had = _rows.Count > 0;
        var grown = new List<Row>();
        var index = 0;
        foreach (var section in sections)
        {
            if (!_titles.TryGetValue(section.Title, out var header))
            {
                header = _titles[section.Title] = Label("", V.Eyebrow);
                _list.AddChild(header);
            }
            header.Text = $"{section.Title}  {section.Count}";
            _list.MoveChild(header, index++);
            foreach (var line in section.Rows)
            {
                var key = (section.Title, line.Name);
                if (!_rows.TryGetValue(key, out var row))
                {
                    row = _rows[key] = new Row(this, section.Title, line.Name);
                    _list.AddChild(row);
                }
                if (line.Count > row.Copies) grown.Add(row);
                row.Show(line);
                _list.MoveChild(row, index++);
            }
        }
        if (had && grown is [var added]) (_reveal, _revealIn) = (added, 2);
        if (_none.GetParent() == null) _list.AddChild(_none);
        _none.Text = sections.Count == 0 ? BuilderCopy.ChooseCommander : "";
        _none.Visible = sections.Count == 0;
        // The row under the keyboard went: its neighbour takes its place.
        if (lost != null)
        {
            var rows = _list.GetChildren().OfType<Row>().ToList();
            var next = rows.FirstOrDefault(r => r.GetIndex() >= at) ?? rows.LastOrDefault();
            next?.Stop.CallDeferred(Control.MethodName.GrabFocus);
        }
    }

    // Two frames on: the list and then the scroll bar have their new sizes.
    public override void _Process(double delta)
    {
        if (_reveal == null || --_revealIn > 0) return;
        if (IsInstanceValid(_reveal) && _reveal.IsInsideTree()) _scroll.EnsureControlVisible(_reveal);
        _reveal = null;
    }

    private void Move(Row from, int step)
    {
        var rows = _list.GetChildren().OfType<Row>().ToList();
        var at = rows.IndexOf(from) + step;
        if (at >= 0 && at < rows.Count) rows[at].Stop.GrabFocus();
    }

    /// <summary>One card of the deck.</summary>
    private sealed partial class Row : VBoxContainer
    {
        private readonly DeckColumn _column;
        private readonly string _section, _card;
        private readonly LineEdit? _box;
        private readonly Button? _name;
        private readonly ManaPips _cost = new() { PipSize = Tokens.BuilderPip };
        private readonly Label _problem = UiKit.Label("", V.Warning, wrap: true);
        private int _copies;

        public int Copies => _copies;

        public Control Stop => (Control?)_box ?? _name!;

        /// <summary>The count box holds something not entered.</summary>
        public bool Typed => _box != null && _box.Text != _box.GetMeta("shown", "").AsString();

        public Row(DeckColumn column, string section, string card)
        {
            (_column, _section, _card) = (column, section, card);
            AddThemeConstantOverride("separation", 0);
            var commander = section == "Commander";
            var side = section == "Sideboard";
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 6);
            if (commander)
            {
                _name = UiKit.Button(card, V.Chip, () => _column.ChangeCommander?.Invoke(), 40).Expand();
                _name.ClipText = true;
                _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                _name.SetMeta("label", "Commander " + card);
                _name.Tip(BuilderCopy.ChangeCommander);
                _name.GuiInput += Keys;
                _name.MouseEntered += () => _column.Pointed?.Invoke(card);
                line.AddChild(_name);
            }
            else
            {
                if (!side)
                {
                    _box = new LineEdit { MaxLength = 4, Alignment = HorizontalAlignment.Center, ContextMenuEnabled = false, SelectAllOnFocus = true,
                        ThemeTypeVariation = V.Count, SizeFlagsVertical = SizeFlags.ShrinkCenter }
                        .MinSize(Tokens.BuilderCountWidth, Tokens.BuilderCountHeight);
                    _box.SetMeta("label", "Count " + card);
                    _box.TextSubmitted += _ => Commit();
                    _box.FocusExited += Commit;
                    // Reached by the arrows, a box takes digits at once, the old count selected.
                    _box.FocusEntered += () => Callable.From(() => { if (GodotObject.IsInstanceValid(_box) && _box.HasFocus()) { _box.Edit(); _box.SelectAll(); } }).CallDeferred();
                    _box.GuiInput += Keys;
                    line.AddChild(_box);
                }
                var name = UiKit.Label(card, null).Expand();
                name.ClipText = true;
                name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                name.MouseFilter = MouseFilterEnum.Pass;
                name.MouseEntered += () => _column.Pointed?.Invoke(card);
                line.AddChild(name);
            }
            _cost.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            line.AddChild(_cost);
            line.AddChild(Small("−", "Remove one " + card, () =>
            {
                if (side) _column._model.RemoveFromSideboard(card);
                else _column._model.RemoveOne(card);
            }));
            if (!side && !commander) line.AddChild(Small("+", "Add one " + card, () => _column._model.Add(card)));
            AddChild(line);
            AddChild(Margin(_problem, commander || side ? 8 : Tokens.BuilderCountWidth + 6, 0, 8, 4));
        }

        private static Button Small(string text, string label, Action press)
        {
            var b = UiKit.Button(text, V.Icon, press);
            b.FocusMode = FocusModeEnum.None;
            b.CustomMinimumSize = new Vector2(32, 32);
            b.SetMeta("label", label);
            return b;
        }

        public void Show(DeckRow line)
        {
            _copies = line.Count;
            var text = line.Count.ToString(CultureInfo.InvariantCulture);
            // What is being typed stays until it is committed.
            // Setting a box's text drops its selection, so only a changed count is written.
            if (_box != null && _box.Text != text && (!_box.HasFocus() || _box.Text == _box.GetMeta("shown", "").AsString())) _box.Text = text;
            _box?.SetMeta("shown", text);
            _cost.SetCost(line.Card?.ManaCost);
            _problem.Text = line.Problem ?? "";
            _problem.GetParent<Control>().Visible = line.Problem != null;
        }

        public bool GiveUp()
        {
            if (_box == null || !_box.HasFocus() || _box.Text == _box.GetMeta("shown", "").AsString()) return false;
            _box.Text = _copies.ToString(CultureInfo.InvariantCulture);
            _box.SelectAll();
            return true;
        }

        public void Commit()
        {
            if (_box == null || IsQueuedForDeletion() || _box.Text == _box.GetMeta("shown", "").AsString()) return;
            // A count refused is not left in the box.
            if (!int.TryParse(_box.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                || !_column._model.SetCount(_card, count))
                _box.Text = _copies.ToString(CultureInfo.InvariantCulture);
        }

        private void Keys(InputEvent e)
        {
            if (e is not InputEventKey { Pressed: true } key) return;
            var typed = key.Unicode == 0 ? "" : char.ConvertFromUtf32((int)key.Unicode);
            var side = _section == "Sideboard";
            if (key.Keycode == Key.Up) _column.Move(this, -1);
            else if (key.Keycode == Key.Down) _column.Move(this, 1);
            else if (key.Keycode == Key.Delete)
            {
                if (side) _column._model.RemoveFromSideboard(_card);
                else _column._model.SetCount(_card, 0);
            }
            else if ((typed == "+" || key.Keycode == Key.KpAdd) && !side) _column._model.Add(_card);
            else if (typed == "-" || key.Keycode == Key.KpSubtract)
            {
                if (side) _column._model.RemoveFromSideboard(_card);
                else _column._model.RemoveOne(_card);
            }
            else return;
            GetViewport().SetInputAsHandled();
        }
    }
}
