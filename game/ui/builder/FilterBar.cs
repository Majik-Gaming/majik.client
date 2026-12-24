using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui.Builder;

/// <summary>
/// The filters under the search box: card types; colours and mana values; the two switches and
/// "Clear filters". By keyboard each of the three is one stop, the left and right arrows move
/// within it and Enter or Space turns a filter on or off.
/// </summary>
public partial class FilterBar : VBoxContainer
{
    private readonly List<(Button Button, FilterChip Chip)> _chips = new();
    private readonly List<List<Button>> _groups = new();
    private readonly Button _works, _allowed, _clear;
    private DeckBuilderModel _model = null!;

    public FilterBar()
    {
        AddThemeConstantOverride("separation", 4);
        Group(Flow(), BuilderFilters.Types);

        var second = Flow();
        var colours = Group(second, BuilderFilters.Colours);
        var label = Label(BuilderCopy.ManaValue, V.Small);
        label.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        second.AddChild(label);
        colours.AddRange(Group(second, BuilderFilters.ManaValues, add: false));

        var third = Flow();
        _works = Toggle(third, BuilderCopy.WorksOnly, BuilderCopy.WorksOnly, on => _model.WorksOnly = on);
        _allowed = Toggle(third, BuilderCopy.AllowedOnly, BuilderCopy.AllowedOnly, on => _model.AllowedOnly = on);
        _clear = Button(BuilderCopy.ClearFilters, V.Secondary, () => _model.ClearFilters(), 44);
        _clear.SetMeta("label", BuilderCopy.ClearFilters);
        third.AddChild(_clear);
        _groups.Add([_works, _allowed, _clear]);
        foreach (var group in _groups) Arrows(group);
    }

    public void Use(DeckBuilderModel model) => _model = model;

    /// <summary>One control of each group, for the Tab ring: the one in use, else the first.</summary>
    public IEnumerable<Control> Stops(Control? focused) =>
        _groups.Select(g => g.FirstOrDefault(b => b == focused) ?? g.First(b => b.Visible));

    /// <summary>The controls of each group.</summary>
    public IEnumerable<IEnumerable<Control>> Groups => _groups;

    public void Refresh()
    {
        foreach (var (button, chip) in _chips) button.SetPressedNoSignal(chip.IsOn(_model.Filter));
        Switch(_works, _model.WorksOnly, BuilderCopy.WorksOnly);
        Switch(_allowed, _model.AllowedOnly, BuilderCopy.AllowedOnly);
        var hadFocus = _clear.HasFocus();
        _clear.Visible = _model.Filter.Any;
        if (hadFocus && !_clear.Visible) _works.GrabFocus();
    }

    // A switch says by a mark that it is on, not by its outline alone.
    private static void Switch(Button button, bool on, string words)
    {
        button.SetPressedNoSignal(on);
        button.Text = on ? $"✓ {words}" : words;
    }

    private HFlowContainer Flow()
    {
        var flow = new HFlowContainer();
        flow.AddThemeConstantOverride("h_separation", 4);
        flow.AddThemeConstantOverride("v_separation", 4);
        AddChild(flow);
        return flow;
    }

    private List<Button> Group(Container into, IReadOnlyList<FilterChip> chips, bool add = true)
    {
        var group = new List<Button>();
        foreach (var chip in chips)
        {
            var button = Toggle(into, chip.Text, chip.Label, _ => _model.Filter = chip.Toggle(_model.Filter));
            _chips.Add((button, chip));
            group.Add(button);
        }
        if (add) _groups.Add(group);
        return group;
    }

    private static Button Toggle(Container into, string text, string label, Action<bool> turned)
    {
        var button = Button(text, V.Filter, () => { }, 44);
        button.ToggleMode = true;
        button.CustomMinimumSize = new Vector2(Tokens.BuilderChipWidth, 44);
        button.SetMeta("label", label);
        button.Toggled += on => turned(on);
        into.AddChild(button);
        return button;
    }

    private static void Arrows(List<Button> group)
    {
        foreach (var button in group)
        {
            button.GuiInput += e =>
            {
                if (e is not InputEventKey { Pressed: true } key || key.Keycode is not (Key.Left or Key.Right)) return;
                var shown = group.Where(b => b.Visible).ToList();
                var next = shown.IndexOf(button) + (key.Keycode == Key.Left ? -1 : 1);
                shown[(next + shown.Count) % shown.Count].GrabFocus();
                button.AcceptEvent();
            };
        }
    }
}
