using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Session;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui;

/// <summary>
/// Import a deck list (#185): paste it on the left, and what was read and what keeps it from being
/// played shows on the right. The list is checked on "Check list", again a moment after an edit,
/// and, for a deck with a commander (#186), after each card marked as the commander. "Use this
/// deck" is on only for the text as it was checked, when it can be held
/// (<see cref="DeckImportResult.CanKeep"/>). "Open in the deck builder" is on for any checked list
/// with a card read, whatever is said against it. The check is <see cref="DeckImport"/> (off the main
/// thread); the words are <see cref="ImportReport"/>.
/// </summary>
public partial class ImportDeckModal : ModalShell
{
    /// <summary>Debug (gallery): the check a scripted screen shows instead of the engine's, so its
    /// picture does not change as cards are proved. Null = the engine's.</summary>
    public static Func<string, DeckImportResult>? ScriptedCheck { get; set; }

    private readonly VBoxContainer _report;
    private readonly Action<DeckImportResult> _used;
    private readonly Action<DeckImportResult> _opened;
    private readonly MatchFormat _format;
    private readonly int _seats;
    private Task<DeckImportResult>? _checking;
    private DeckImportResult? _result;
    private string _checkedText = "";
    // The cards the player marked as the commander; null takes the list's own.
    private IReadOnlyList<string>? _marks;
    // The text they were marked on: a list that says something else of its commander drops them.
    private string _marksOn;
    private CommanderPicker? _picker;
    private string _focus = "";
    // Seconds since the last edit of a text not checked yet; null when there is none.
    private double? _edited;

    /// <summary>The box the list is pasted into.</summary>
    public TextEdit TextBox { get; }

    public Button CheckButton { get; }

    public Button UseButton { get; }

    public Button OpenButton { get; }

    /// <summary>The text on screen has been checked and its report is shown.</summary>
    public bool Checked => _checking == null && _result != null && TextBox.Text == _checkedText;

    /// <summary>Debug (scenarios): a check is running, or an edit is about to start one.</summary>
    public bool Busy => _checking != null || _edited != null;

    /// <summary>The report of the last check, in words (autoplay says why a list was refused).</summary>
    public ImportReport? Report => _result == null ? null : ImportReport.From(_result);

    /// <param name="format">The format the list is checked in (#183).</param>
    /// <param name="text">The text left from the last visit.</param>
    /// <param name="marks">The commander marked on that visit, or null.</param>
    /// <param name="typed">Told every change of the text, so it is kept.</param>
    /// <param name="used">The player takes the checked deck.</param>
    /// <param name="opened">The player opens the checked list in the deck builder.</param>
    /// <param name="seats">The seats of the table it is checked for.</param>
    public ImportDeckModal(Vector2 screen, MatchFormat format, int seats, string text, IReadOnlyList<string>? marks,
        Action<string> typed, Action<DeckImportResult> used, Action<DeckImportResult> opened)
    {
        _used = used;
        _opened = opened;
        _format = format;
        _seats = seats;
        _marks = marks;
        _marksOn = text;
        Set("Deck import", "Import a deck list", format == MatchFormat.Modern
            ? "Paste a list from MTGO, Moxfield or Archidekt, then check it."
            : $"Paste a list from MTGO, Moxfield or Archidekt, then check it for {format.Name}.");
        PanelWidth = Mathf.Min(Tokens.ImportWidth, screen.X - 64);
        var height = Mathf.Min(Tokens.ImportHeight, screen.Y - Tokens.ImportChrome);

        TextBox = new TextEdit
        {
            Text = text,
            PlaceholderText = "4 Lightning Bolt\n4 Goblin Guide\n...\n\nSideboard\n2 Smash to Smithereens",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        }.MinSize(Tokens.ImportBoxWidth, height).Expand(true, true);
        // A text box keeps Tab for itself; here it moves on, as everywhere else.
        TextBox.GuiInput += e =>
        {
            if (e is not InputEventKey { Pressed: true, Keycode: Key.Tab } tab) return;
            TextBox.AcceptEvent();
            (tab.ShiftPressed ? TextBox.FindPrevValidFocus() : TextBox.FindNextValidFocus())?.GrabFocus();
        };
        TextBox.TextChanged += () =>
        {
            typed(TextBox.Text);
            _edited = 0;
            Enable();
        };

        _report = VBox(10).Expand();
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }
            .MinSize(0, height).Expand(true, true);
        scroll.AddChild(Margin(_report, 4, 0, 12, 0).Expand());
        Body.AddChild(HBox(16, TextBox, scroll));

        AddButton("Cancel", V.Secondary, Close);
        CheckButton = AddButton("Check list", V.Secondary, Check);
        OpenButton = AddButton(BuilderCopy.OpenInBuilder, V.Secondary, Open);
        UseButton = AddButton("Use this deck", V.Primary, Use);
        Say("The cards that were read and anything that stops the deck show here.");
        Enable();
    }

    public override void _Ready()
    {
        base._Ready();
        TextBox.CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>Check the text as it stands.</summary>
    public void Check()
    {
        if (_checking != null || string.IsNullOrWhiteSpace(TextBox.Text)) return;
        Say("Checking the list...");
        Run();
    }

    private void Run()
    {
        _edited = null;
        var text = _checkedText = TextBox.Text;
        var scripted = ScriptedCheck;
        var format = _format;
        if (_marks != null && !DeckImport.MarksStand(_marksOn, text)) _marks = null;
        var marks = _marks;
        _result = null;
        // A list with a commander is checked for its own format's table.
        var seats = _seats;
        _checking = Task.Run(() => scripted?.Invoke(text) ?? DeckImport.Check(text, format, marks, seats));
        Enable();
    }

    // The report stays up while a mark is checked, so the clicked card does not jump away.
    private void Mark(IReadOnlyList<string> commanders, string clicked)
    {
        if (!Checked) return;
        _marks = commanders;
        _marksOn = _checkedText;
        _focus = clicked;
        _picker?.Busy();
        Run();
    }

    private void Use()
    {
        if (!Checked || !_result!.CanKeep) return;
        _used(_result);
        Close();
    }

    // The lines that do not go in are said once, before the builder opens without them.
    private void Open()
    {
        if (!Checked || !_result!.CanOpen) return;
        var result = _result;
        void Go()
        {
            Close();
            _opened(result);
        }
        var lost = NotTaken.From(result);
        if (lost.Count == 0) Go();
        else NotTakenModal.Over(this, TextBox, "Deck import", lost, BuilderCopy.OpenTheRest, Go);
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_edited is { } quiet && _checking == null)
        {
            _edited = quiet + delta;
            if (_edited >= Tokens.ImportRecheckSeconds)
            {
                _edited = null;
                if (!string.IsNullOrWhiteSpace(TextBox.Text) && TextBox.Text != _checkedText) Check();
            }
        }
        if (_checking is not { IsCompleted: true } done) return;
        _checking = null;
        if (!done.IsCompletedSuccessfully)
        {
            GD.PushError($"[import] the list could not be checked: {done.Exception}");
            Say("The list could not be checked.");
        }
        else
        {
            _result = done.Result;
            Show(_result);
        }
        Enable();
    }

    private void Enable()
    {
        CheckButton.Disabled = _checking != null || string.IsNullOrWhiteSpace(TextBox.Text);
        UseButton.Disabled = !(Checked && _result!.CanKeep);
        OpenButton.Disabled = !(Checked && _result!.CanOpen);
    }

    private void Clear()
    {
        _picker = null;
        foreach (var child in _report.GetChildren())
        {
            _report.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void Say(string line)
    {
        Clear();
        _report.AddChild(Label(line, V.Sub, wrap: true));
    }

    private void Show(DeckImportResult result)
    {
        var report = ImportReport.From(result);
        Clear();
        var good = result.Deck != null;
        var verdict = Label(report.Verdict, good ? null : V.Warning, wrap: true);
        verdict.SetMeta("import_verdict", report.CanUse);
        var head = VBox(4, Label(report.Counts, V.Muted), verdict);
        if (result.CanOpen && result.Format.Id != MatchFormat.Commander.Id)
            head.AddChild(Label(BuilderCopy.OpensAsCommander(result.Format.Name), V.Warning, wrap: true));
        _report.AddChild(head);
        if (result.Format.HasCommander)
        {
            _picker = new CommanderPicker(result, Mark);
            _report.AddChild(_picker);
            _picker.FocusCard(_focus);
            _focus = "";
        }
        foreach (var section in report.Sections)
            _report.AddChild(VBox(2, Label(section.Heading, null, wrap: true), Label(section.Text, V.Sub, wrap: true)));
        foreach (var note in report.Notes) _report.AddChild(Label(note, V.Muted, wrap: true));
    }
}
