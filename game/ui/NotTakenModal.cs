using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui;

/// <summary>Said before a pasted list is opened or added: every line and card of it that does not
/// go in (<see cref="NotTaken"/>), scrolled when long.</summary>
public partial class NotTakenModal : ModalShell
{
    /// <param name="behind">The box the list is in: out of sight while this is up, and back when
    /// this one is left.</param>
    /// <param name="action">The words of the button that goes on without them.</param>
    /// <param name="go">What that button does.</param>
    private NotTakenModal(Vector2 screen, string eyebrow, IReadOnlyList<ImportSection> sections, string action, Action go)
    {
        Set(eyebrow, "Not all of this list goes into the deck");
        PanelWidth = Mathf.Min(Tokens.NotTakenWidth, screen.X - 64);
        var list = VBox(12).Expand();
        foreach (var section in sections)
            list.AddChild(VBox(2, Label(section.Heading, V.Warning, wrap: true), Label(section.Text, V.Sub, wrap: true)));
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }
            .MinSize(0, Mathf.Min(Tokens.NotTakenHeight, screen.Y - Tokens.ImportChrome)).Expand(true, true);
        scroll.AddChild(Margin(list, 4, 0, 12, 0).Expand());
        Body.AddChild(scroll);
        AddButton("Back", V.Secondary, Close);
        AddButton(action, V.Primary, () =>
        {
            Close();
            go();
        });
    }

    /// <param name="back">What takes the keyboard there again.</param>
    public static void Over(ModalShell behind, Control back, string eyebrow, IReadOnlyList<ImportSection> sections, string action, Action go)
    {
        var modal = new NotTakenModal(behind.GetViewportRect().Size, eyebrow, sections, action, go);
        behind.Visible = false;
        // Left by its button or by Escape, the box with the list is there again.
        // Said again as a closed modal is freed, when the box behind may be gone.
        modal.TreeExiting += () =>
        {
            if (!IsInstanceValid(behind) || behind.HasMeta(ClosingMeta) || behind.IsQueuedForDeletion()) return;
            behind.Visible = true;
            back.CallDeferred(Control.MethodName.GrabFocus);
        };
        behind.GetParent().AddChild(modal);
    }

    public override void _Ready()
    {
        base._Ready();
        FocusFirstButton();
    }
}
