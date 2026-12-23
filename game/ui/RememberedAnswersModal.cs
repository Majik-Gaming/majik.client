using Godot;
using Majik.Client.Ui.Interaction;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui;

/// <summary>"Always choose this": the answers in force in this game, each with a switch that turns
/// it off.</summary>
public partial class RememberedAnswersModal : ModalShell
{
    private readonly AlwaysChoose _always;
    private readonly Action _changed;
    // Scrolls between the heading and Close: a game can gather more answers than the window holds.
    private readonly VBoxContainer _rows = VBox(12).Expand();

    public RememberedAnswersModal(AlwaysChoose always, Action changed)
    {
        _always = always;
        _changed = changed;
        PanelWidth = 690;
        Set("", "Answers given for you", "For the rest of this game. Switch one off and it asks again.");
        SetScrollableBody(_rows, 8);
        Fill();
        AddButton("Close", V.Primary, Close);
        Ready += FocusFirstButton;
    }

    private void Fill()
    {
        foreach (var row in _rows.GetChildren())
        {
            _rows.RemoveChild(row);
            row.QueueFree();
        }
        if (_always.All.Count == 0)
        {
            _rows.AddChild(Label("None. Every question is asked.", V.Muted, HorizontalAlignment.Center));
            return;
        }
        foreach (var answer in _always.All)
        {
            var words = Label($"{answer.Card}: {answer.Question}  Answer: {answer.Words}", wrap: true);
            words.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var off = Button("Switch off", V.Secondary, () =>
            {
                _always.Forget(answer.Key);
                Fill();
                _changed();
                FocusFirstButton();
            }, 38);
            off.SetMeta(Table.Prompts.ModalController.AnswerMeta, "off:" + answer.Card);
            _rows.AddChild(HBox(12, words, off));
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } key) return;
        if (key.Keycode == Key.Escape) Close();
        // Space and Enter belong to the focused button; none of them reaches the game behind.
        if (key.Keycode is Key.Escape or Key.Space or Key.Enter or Key.KpEnter or Key.R or Key.F6)
            GetViewport().SetInputAsHandled();
    }
}
