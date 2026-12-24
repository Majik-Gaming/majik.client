using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui;

/// <summary>"Import cards" of the deck builder: paste a list and its cards are added to the open
/// deck (<see cref="DeckBuilderModel.ImportCards"/>). The list is read off the main thread; what
/// of it does not go in is named before anything is added.</summary>
public partial class ImportCardsModal : ModalShell
{
    private readonly DeckBuilderModel _model;
    private readonly Button _add;
    private Task<DeckImportResult>? _reading;

    /// <summary>The box the list is pasted into.</summary>
    public TextEdit TextBox { get; }

    /// <summary>Debug (scenarios): a list is being read.</summary>
    public bool Busy => _reading != null;

    public ImportCardsModal(Vector2 screen, DeckBuilderModel model)
    {
        _model = model;
        Set("Deck builder", BuilderCopy.ImportCards, BuilderCopy.ImportCardsHint);
        PanelWidth = Mathf.Min(Tokens.NotTakenWidth, screen.X - 64);
        TextBox = new TextEdit
        {
            PlaceholderText = "1 Sol Ring\n1 Arcane Signet\n...",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        }.MinSize(0, Mathf.Min(Tokens.NotTakenHeight, screen.Y - Tokens.ImportChrome)).Expand(true, true);
        // A text box keeps Tab for itself; here it moves on, as everywhere else.
        TextBox.GuiInput += e =>
        {
            if (e is not InputEventKey { Pressed: true, Keycode: Key.Tab } tab) return;
            TextBox.AcceptEvent();
            (tab.ShiftPressed ? TextBox.FindPrevValidFocus() : TextBox.FindNextValidFocus())?.GrabFocus();
        };
        TextBox.TextChanged += Enable;
        Body.AddChild(TextBox);
        AddButton("Cancel", V.Secondary, Close);
        _add = AddButton(BuilderCopy.AddToDeck, V.Primary, Read);
        Enable();
    }

    public override void _Ready()
    {
        base._Ready();
        TextBox.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void Enable() => _add.Disabled = _reading != null || string.IsNullOrWhiteSpace(TextBox.Text);

    private void Read()
    {
        if (_reading != null) return;
        var text = TextBox.Text;
        _reading = Task.Run(() => DeckImport.Check(text));
        TextBox.Editable = false;
        Enable();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_reading is not { IsCompleted: true } done) return;
        _reading = null;
        TextBox.Editable = true;
        Enable();
        if (!done.IsCompletedSuccessfully)
        {
            GD.PushError($"[import] the list could not be read: {done.Exception}");
            Set("Deck builder", BuilderCopy.ImportCards, "The list could not be read.");
            return;
        }
        var read = done.Result;
        void Add()
        {
            Close();
            _model.ImportCards(read);
        }
        var lost = NotTaken.From(read, DeckEdit.AddList(_model.Deck, read.Main, read.Sideboard).Left);
        if (lost.Count == 0 && !read.CanOpen) Set("Deck builder", BuilderCopy.ImportCards, BuilderCopy.NoCardsRead);
        else if (lost.Count == 0) Add();
        else NotTakenModal.Over(this, TextBox, "Deck builder", lost, BuilderCopy.AddTheRest, Add);
    }
}
