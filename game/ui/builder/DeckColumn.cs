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
/// between rows, "+" and "-" change the count and Delete takes the card out. Cards to fix come
/// first, in groups of the engine's reason, each with a button that removes the group; a click on
/// the name of one asks for a card to take its place.
/// </summary>
public partial class DeckColumn : VBoxContainer
{
    private readonly VBoxContainer _list = new();
    private readonly ScrollContainer _scroll;
    private readonly Label _count = Label("", V.Heading);
    private readonly Label _hint = Label("", V.Muted);
    private readonly Label _none = Label("", V.Sub, HorizontalAlignment.Center, wrap: true);
    private readonly Dictionary<(string Section, string Name, bool Sideboard, bool Commander), Row> _rows = new();
    private readonly Dictionary<string, Header> _titles = new();
    private readonly Button _second, _addCompanion;
    private readonly VBoxContainer _companionSlot = new();
    private DeckBuilderModel _model = null!;
    private Control? _reveal;
    private int _revealIn;

    /// <summary>A commander's row is clicked: another card is wanted there.</summary>
    public event Action<string>? ChangeCommander;

    public event Action? AddSecondCommander;

    /// <summary>The companion slot, empty or filled, is clicked.</summary>
    public event Action? ChooseCompanion;

    /// <summary>The buttons of the slots that can be filled, in order.</summary>
    public IReadOnlyList<Control> Slots => new Control[] { _second, _addCompanion }.Where(b => b.IsVisibleInTree()).ToList();

    public event Action<string?>? Pointed;

    /// <summary>A card to fix is clicked: one is wanted in its place.</summary>
    public event Action<string>? Replace;

    /// <summary>The buttons that remove a group of cards to fix, in order.</summary>
    public IReadOnlyList<Control> Removers => _list.GetChildren().OfType<Header>().Where(h => h.Remover != null)
        .Select(h => (Control)h.Remover!).ToList();

    public DeckColumn()
    {
        AddThemeConstantOverride("separation", 8);
        _list.AddThemeConstantOverride("separation", 2);
        _list.Expand();
        _scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }.Expand(true, true);
        _scroll.AddChild(Margin(_list, 6, 4, 10, 4).Expand());
        _hint.Text = BuilderCopy.DeckHint;
        _hint.ClipText = true;
        _second = UiKit.Button(BuilderCopy.AddSecondCommander, V.Secondary, () => AddSecondCommander?.Invoke(), 36);
        _addCompanion = UiKit.Button(BuilderCopy.AddCompanion, V.Secondary, () => ChooseCompanion?.Invoke(), 36);
        _second.SizeFlagsHorizontal = _addCompanion.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _companionSlot.AddThemeConstantOverride("separation", 2);
        _companionSlot.AddChild(Label(BuilderCopy.Companion, V.Eyebrow));
        _companionSlot.AddChild(_addCompanion);
        _list.AddChild(_second);
        _list.AddChild(_companionSlot);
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
        var wanted = sections.SelectMany(s => s.Rows.Select(r => (KeyOf(s), r.Name, r.Sideboard, r.Commander))).ToHashSet();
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
        foreach (var (title, header) in _titles.Where(t => sections.All(s => KeyOf(s) != t.Key)).ToList())
        {
            if (header.Remover != null && header.Remover == focused) lost ??= _list.GetChildren().OfType<Row>().FirstOrDefault();
            _titles.Remove(title);
            _list.RemoveChild(header);
            header.QueueFree();
        }

        // The one card just added or counted up is scrolled to, so the player sees it went in.
        var had = _rows.Count > 0;
        var grown = new List<Row>();
        var index = 0;
        foreach (var section in sections)
        {
            if (!_titles.TryGetValue(KeyOf(section), out var header))
            {
                header = _titles[KeyOf(section)] = new Header(this, KeyOf(section), section.Why);
                _list.AddChild(header);
            }
            header.Show(section);
            _list.MoveChild(header, index++);
            foreach (var line in section.Rows)
            {
                // A commander's row has other controls: one that stops or starts being it is another row.
                var key = (KeyOf(section), line.Name, line.Sideboard, line.Commander);
                if (!_rows.TryGetValue(key, out var row))
                {
                    row = _rows[key] = new Row(this, line, section.Why != null, section.Title == BuilderCopy.Companion);
                    _list.AddChild(row);
                }
                if (line.Count > row.Copies) grown.Add(row);
                row.Show(line);
                _list.MoveChild(row, index++);
            }
        }
        // Under the commander's row, the button for a second; last, the empty companion slot.
        _second.Visible = _model.CanAddSecond;
        var under = _list.GetChildren().OfType<Row>().LastOrDefault(r => r.Commander)?.GetIndex() + 1 ?? 0;
        _list.MoveChild(_second, under > _second.GetIndex() ? under - 1 : under);
        _companionSlot.Visible = _model.CanAddCompanion;
        _list.MoveChild(_companionSlot, _list.GetChildCount() - 1);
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

    private static string KeyOf(DeckSection section) => section.Why is { } why ? "fix " + why : section.Title;

    private void RemoveGroup(string key)
    {
        if (_model.Sections.FirstOrDefault(s => KeyOf(s) == key) is { } group) _model.RemoveCards(group);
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

    /// <summary>The words over a section; over cards to fix, the engine's reason and the button
    /// that removes them.</summary>
    private sealed partial class Header : VBoxContainer
    {
        private readonly Label _title = UiKit.Label("", V.Eyebrow);

        public Button? Remover { get; }

        public Header(DeckColumn column, string key, string? why)
        {
            AddThemeConstantOverride("separation", 2);
            AddChild(_title);
            if (why == null) return;
            AddChild(UiKit.Label(why, V.Warning, wrap: true));
            Remover = UiKit.Button("", V.Secondary, () => column.RemoveGroup(key), 36);
            Remover.SetMeta("label", "Remove " + why);
            Remover.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
            AddChild(Remover);
        }

        public void Show(DeckSection section)
        {
            _title.Text = $"{section.Title}  {section.Count}";
            if (Remover != null) Remover.Text = BuilderCopy.RemoveThese(section.Count, section.HoldsCommander);
        }
    }

    /// <summary>One card of the deck.</summary>
    private sealed partial class Row : VBoxContainer
    {
        private readonly DeckColumn _column;
        private readonly string _card;
        private readonly bool _side, _fix;
        private readonly LineEdit? _box;
        private readonly Button? _name;
        private readonly ManaPips _cost = new() { PipSize = Tokens.BuilderPip };
        private readonly Label _problem = UiKit.Label("", V.Warning, wrap: true);
        private int _copies;

        public int Copies => _copies;

        public bool Commander { get; }

        public Control Stop => (Control?)_box ?? _name!;

        /// <summary>The count box holds something not entered.</summary>
        public bool Typed => _box != null && _box.Text != _box.GetMeta("shown", "").AsString();

        public Row(DeckColumn column, DeckRow card_, bool fix, bool companion)
        {
            var (card, commander, side) = (card_.Name, card_.Commander, card_.Sideboard);
            (_column, _card, _side, _fix) = (column, card, side, fix);
            Commander = commander;
            AddThemeConstantOverride("separation", 0);
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 6);
            if (commander)
            {
                _name = UiKit.Button(card, V.Chip, () => _column.ChangeCommander?.Invoke(card), 40).Expand();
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
                    // Enter on the count of a card to fix, with nothing typed, asks for another card.
                    _box.TextSubmitted += _ =>
                    {
                        if (fix && !Typed) _column.Replace?.Invoke(card);
                        else Commit();
                    };
                    _box.FocusExited += Commit;
                    // Reached by the arrows, a box takes digits at once, the old count selected.
                    _box.FocusEntered += () => Callable.From(() => { if (GodotObject.IsInstanceValid(_box) && _box.HasFocus()) { _box.Edit(); _box.SelectAll(); } }).CallDeferred();
                    _box.GuiInput += Keys;
                    line.AddChild(_box);
                }
                if (fix)
                {
                    var replace = UiKit.Button(card, V.Chip, () => _column.Replace?.Invoke(card), 32).Expand();
                    replace.ClipText = true;
                    replace.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    replace.SetMeta("label", "Replace " + card);
                    replace.Tip(BuilderCopy.FindReplacementHint);
                    replace.MouseEntered += () => _column.Pointed?.Invoke(card);
                    // In the sideboard, which has no count box, this is the row's keyboard stop.
                    if (side) { replace.GuiInput += Keys; _name = replace; }
                    else replace.FocusMode = FocusModeEnum.None;
                    line.AddChild(replace);
                }
                else if (side)
                {
                    // A sideboard card has no count box: its name is the row's keyboard stop.
                    _name = UiKit.Button(card, V.Chip, () => { if (companion) _column.ChooseCompanion?.Invoke(); }, 32).Expand();
                    _name.ClipText = true;
                    _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    _name.SetMeta("label", (companion ? "Companion " : "Sideboard ") + card);
                    if (companion) _name.Tip(BuilderCopy.ChangeCommander);
                    _name.GuiInput += Keys;
                    _name.MouseEntered += () => _column.Pointed?.Invoke(card);
                    line.AddChild(_name);
                }
                else
                {
                    var name = UiKit.Label(card, null).Expand();
                    name.ClipText = true;
                    name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    name.MouseFilter = MouseFilterEnum.Pass;
                    name.MouseEntered += () => _column.Pointed?.Invoke(card);
                    line.AddChild(name);
                }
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
            // A group to fix says its reason once, over its cards.
            _problem.Text = line.Problem ?? "";
            _problem.GetParent<Control>().Visible = line.Problem != null && !_fix;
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
            var side = _side;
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
