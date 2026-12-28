using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui.Builder;

/// <summary>
/// The builder's list of cards, thousands long: it owns only the rows in view, whole rows, and
/// hands them other cards as it scrolls. One focus stop: the arrows move a highlight, Enter adds,
/// "-" takes one away, and typing goes back to the search box. Rows have no pictures.
/// </summary>
public partial class CardResults : Control
{
    private readonly List<CardRow> _rows = new();
    private readonly VScrollBar _bar = new() { Step = 1, FocusMode = FocusModeEnum.None };
    private readonly Label _empty = Label("", null, HorizontalAlignment.Center, wrap: true);
    private IReadOnlyList<string> _names = [];
    private int _first;
    private int _selected = -1;
    private Func<string, IndexedCard?> _card = _ => null;
    private Func<string, int> _copies = _ => 0;
    private Func<string, string?> _problem = _ => null;

    /// <summary>A card was clicked, or Enter pressed on it.</summary>
    public event Action<string>? Chosen;

    /// <summary>"-" or Delete on a card.</summary>
    public event Action<string>? Removed;

    /// <summary>The pointer or the highlight is on this card (null: on none).</summary>
    public event Action<string?>? Pointed;

    /// <summary>The cards the rows now show.</summary>
    public event Action<IReadOnlyList<string>>? Looked;

    /// <summary>A letter typed into the list, or "up" from its first row (null).</summary>
    public event Action<string?>? BackToSearch;

    private readonly bool _selectOnClick;
    private readonly string? _rowTagPrefix;

    /// <summary>A selection made by mouse or keyboard, independent of pointer hover.</summary>
    public event Action<string>? Highlighted;

    public CardResults(bool selectOnClick = false, string? rowTagPrefix = null)
    {
        _selectOnClick = selectOnClick;
        _rowTagPrefix = rowTagPrefix;
        ClipContents = true;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Pass;
        AddChild(_bar);
        _bar.ValueChanged += v => { _first = (int)v; Pointed?.Invoke(null); Lay(rebind: true); };
        AddChild(_empty);
        _empty.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        _empty.Position = new Vector2(0, 48);
        Resized += () => Lay(rebind: true);
        FocusEntered += () =>
        {
            if (_selected < 0 && _names.Count > 0) Select(_first);
            else Lay(rebind: false);
        };
        FocusExited += () => Lay(rebind: false);
    }

    /// <summary>Rows that exist (tests: never more than fit).</summary>
    public int RowsAlive => _rows.Count;

    public string? Selected => _selected >= 0 && _selected < _names.Count ? _names[_selected] : null;

    public void SetSources(Func<string, IndexedCard?> card, Func<string, int> copies, Func<string, string?> problem) =>
        (_card, _copies, _problem) = (card, copies, problem);

    /// <summary>Another list, from its top; with <paramref name="keep"/> the same one with some
    /// cards gone, at the place and the highlight it had.</summary>
    public void Show(IReadOnlyList<string> names, string empty, bool keep)
    {
        var top = keep && _first < _names.Count ? At(_names[_first], _first) : 0;
        _selected = keep && Selected is { } held ? At(held, _selected) : HasFocus() && names.Count > 0 ? 0 : -1;
        _names = names;
        _first = top;

        // Where the card is now; one that is gone leaves its place to the next.
        int At(string name, int was)
        {
            for (var i = Math.Min(was, names.Count - 1); i >= 0; i--)
                if (names[i] == name) return i;
            return Math.Min(was, names.Count - 1);
        }
        _empty.Text = names.Count == 0 ? empty : "";
        Lay(rebind: true);
    }

    /// <summary>The same list with other counts in the deck.</summary>
    public void Refresh() => Lay(rebind: true);

    private int Fitting => Math.Max(1, (int)(Size.Y / Tokens.BuilderRow));

    private void Lay(bool rebind)
    {
        var fit = Fitting;
        var scrolls = _names.Count > fit;
        _bar.Visible = scrolls;
        _bar.Position = new Vector2(Size.X - Tokens.BuilderScrollBar, 0);
        _bar.Size = new Vector2(Tokens.BuilderScrollBar, fit * Tokens.BuilderRow);
        _first = Math.Clamp(_first, 0, Math.Max(0, _names.Count - fit));
        _bar.MaxValue = Math.Max(1, _names.Count);
        _bar.Page = Math.Min(fit, Math.Max(1, _names.Count));
        _bar.SetValueNoSignal(_first);
        var shown = Math.Min(fit, _names.Count - _first);
        while (_rows.Count < shown) AddRow();
        while (_rows.Count > fit)
        {
            var spare = _rows[^1];
            _rows.RemoveAt(_rows.Count - 1);
            RemoveChild(spare);
            spare.QueueFree();
        }
        var width = Size.X - (scrolls ? Tokens.BuilderScrollBar + 6 : 0);
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            row.Visible = i < shown;
            if (!row.Visible) continue;
            row.Position = new Vector2(0, i * Tokens.BuilderRow);
            row.Size = new Vector2(width, Tokens.BuilderRow - 2);
            var name = _names[_first + i];
            if (rebind || row.Card != name)
            {
                row.Fill(name, _card(name), _copies(name), _problem(name));
                if (_rowTagPrefix != null) row.SetMeta("answer", _rowTagPrefix + name);
            }
            row.SetPressedNoSignal((_selectOnClick || HasFocus()) && _first + i == _selected);
        }
        Looked?.Invoke(_names.Skip(_first).Take(shown).ToList());
    }

    private void AddRow()
    {
        var row = new CardRow();
        row.Pressed += () =>
        {
            // A toggle only shows the highlight; a press adds the card.
            var at = _first + _rows.IndexOf(row);
            if (_selectOnClick)
            {
                Select(at);
                return;
            }
            if (at < _names.Count) _selected = at;
            row.SetPressedNoSignal(HasFocus());
            Chosen?.Invoke(row.Card);
        };
        row.GuiInput += e =>
        {
            if (_selectOnClick && e is InputEventMouseButton
                { ButtonIndex: MouseButton.Left, Pressed: true, DoubleClick: true } && row.Visible)
            {
                Select(_first + _rows.IndexOf(row));
                Chosen?.Invoke(row.Card);
                row.AcceptEvent();
            }
            else if (e is InputEventMouseMotion && row.Visible) Pointed?.Invoke(row.Card);
        };
        _rows.Add(row);
        AddChild(row);
    }

    public void Select(string? name)
    {
        if (name != null)
        {
            for (var i = 0; i < _names.Count; i++)
            {
                if (_names[i] != name) continue;
                Select(i);
                return;
            }
        }
        _selected = -1;
        Lay(rebind: false);
    }

    public void MoveSelection(Key key)
    {
        var next = key switch
        {
            Key.Up => _selected - 1,
            Key.Down => _selected + 1,
            Key.Pageup => _selected - Fitting,
            Key.Pagedown => _selected + Fitting,
            _ => _selected,
        };
        Select(next);
    }

    private void Select(int at)
    {
        if (_names.Count == 0) return;
        _selected = Math.Clamp(at, 0, _names.Count - 1);
        if (_selected < _first) _first = _selected;
        else if (_selected >= _first + Fitting) _first = _selected - Fitting + 1;
        Lay(rebind: false);
        Pointed?.Invoke(_names[_selected]);
        Highlighted?.Invoke(_names[_selected]);
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton { Pressed: true } wheel && wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            _bar.Value += (wheel.ButtonIndex == MouseButton.WheelUp ? -3 : 3);
            AcceptEvent();
            return;
        }
        if (e is not InputEventKey { Pressed: true } key) return;
        switch (key.Keycode)
        {
            case Key.Up when !_selectOnClick && _selected <= 0: BackToSearch?.Invoke(null); break;
            case Key.Up: Select(_selected - 1); break;
            case Key.Down: Select(_selected + 1); break;
            case Key.Pageup: Select(_selected - Fitting); break;
            case Key.Pagedown: Select(_selected + Fitting); break;
            case Key.Home: Select(0); break;
            case Key.End: Select(_names.Count - 1); break;
            case Key.Enter or Key.KpEnter: if (Selected is { } add) Chosen?.Invoke(add); break;
            case Key.Delete: if (Selected is { } gone) Removed?.Invoke(gone); break;
            case Key.Tab or Key.Escape: return;
            case Key.Space when _selectOnClick: break;
            default:
                var typed = key.Unicode == 0 ? "" : char.ConvertFromUtf32((int)key.Unicode);
                if (typed == "+" || key.Keycode == Key.KpAdd) { if (Selected is { } more) Chosen?.Invoke(more); }
                else if (typed == "-" || key.Keycode == Key.KpSubtract) { if (Selected is { } less) Removed?.Invoke(less); }
                else if (typed.Length > 0 && !key.CtrlPressed && !key.AltPressed) BackToSearch?.Invoke(typed);
                else return;
                break;
        }
        AcceptEvent();
    }
}

/// <summary>One card of the list: its name over its type, how many the deck holds and its cost. A
/// card the deck can't use is grey, with the engine's reason in place of the type.</summary>
public partial class CardRow : Button
{
    private readonly Label _name = UiKit.Label("", null);
    private readonly Label _held = UiKit.Label("", V.Added);
    private readonly Label _type = UiKit.Label("", V.Small);
    private readonly ManaPips _cost = new() { PipSize = Tokens.BuilderPip };

    public string Card { get; private set; } = "";

    public CardRow()
    {
        ThemeTypeVariation = V.Row;
        ToggleMode = true;
        FocusMode = FocusModeEnum.None;
        MouseFilter = MouseFilterEnum.Pass;
        foreach (var label in new[] { _name, _type })
        {
            label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        }
        _cost.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        // The type under the name: both get the row's width.
        var words = VBox(0, _name, _type).Expand();
        words.Alignment = BoxContainer.AlignmentMode.Center;
        var row = HBox(10, words, _held, _cost);
        row.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(Margin(row, 14, 0, 14, 0).Full());
    }

    public void Fill(string name, IndexedCard? card, int copies, string? problem)
    {
        Card = name;
        SetMeta("label", "Card " + name);
        _name.Text = name;
        _held.Text = copies > 0 ? BuilderCopy.InDeck(copies) : "";
        _name.ThemeTypeVariation = problem != null ? V.Muted : "";
        _type.Text = problem ?? card?.TypeLine ?? "";
        _type.ThemeTypeVariation = problem != null ? V.Warning : V.Small;
        TooltipText = problem ?? "";
        _cost.SetCost(card?.ManaCost);
    }
}
