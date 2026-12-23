using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Session;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui;

/// <summary>
/// The deck view of a deck with a commander (#186): the commander first with its colour identity,
/// then everything the engine says against the deck (each reason names its card), the cards a
/// game refuses, and the rest of the list. Marking another card checks the deck again with the
/// engine (off the main thread) and tells the screen.
/// </summary>
public partial class CommanderDeckModal : ModalShell
{
    private readonly VBoxContainer _list;
    private readonly Action<DeckImportResult> _changed;
    private readonly Func<IReadOnlyList<string>, DeckImportResult> _recheck;
    private DeckImportResult _deck;
    private CommanderPicker? _picker;
    private Task<DeckImportResult>? _checking;
    private string _focus = "";

    /// <param name="recheck">The check of the same deck with other commanders marked.</param>
    /// <param name="changed">The deck as marked anew.</param>
    public CommanderDeckModal(Vector2 screen, DeckImportResult deck,
        Func<IReadOnlyList<string>, DeckImportResult> recheck, Action<DeckImportResult> changed)
    {
        (_deck, _recheck, _changed) = (deck, recheck, changed);
        PanelWidth = Mathf.Min(Tokens.CommanderDeckWidth, screen.X - 64);
        _list = VBox(14).Expand();
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }
            .MinSize(0, Mathf.Min(Tokens.ImportHeight, screen.Y - Tokens.ImportChrome));
        scroll.AddChild(Margin(_list, 4, 4, 12, 4).Expand());
        Body.AddChild(scroll);
        AddButton("Close", V.Secondary, Close);
        Build();
    }

    /// <summary>Debug (scenarios): a mark is being checked.</summary>
    public bool Busy => _checking != null;

    public override void _Ready()
    {
        base._Ready();
        FocusFirstButton();
    }

    private void Build()
    {
        Set("Deck list", _deck.Name, ImportReport.From(_deck).Counts);
        foreach (var child in _list.GetChildren())
        {
            _list.RemoveChild(child);
            child.QueueFree();
        }
        _picker = new CommanderPicker(_deck, Mark);
        _list.AddChild(_picker);
        var report = ImportReport.From(_deck);
        var verdict = Label(report.Verdict, _deck.Deck != null ? null : V.Warning, wrap: true);
        verdict.SetMeta("import_verdict", _deck.Deck != null);
        _list.AddChild(verdict);
        foreach (var section in report.Sections)
            _list.AddChild(VBox(2, Label(section.Heading, null, wrap: true), Label(section.Text, V.Sub, wrap: true)).Expand());

        var commanders = _deck.Commanders.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var lines = _deck.Main.Where(l => commanders.Contains(l.Name))
            .Concat(_deck.Main.Where(l => !commanders.Contains(l.Name)).OrderBy(l => l.Name, StringComparer.Ordinal))
            .Select(l => $"{l.Count}  {l.Name}").ToList();
        if (_deck.Sideboard.Count > 0)
            lines.AddRange(new[] { "", "Outside the deck" }.Concat(_deck.Sideboard.Select(l => $"{l.Count}  {l.Name}")));
        var text = new RichTextLabel { BbcodeEnabled = false, FitContent = true, SelectionEnabled = true, Text = string.Join("\n", lines) };
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _list.AddChild(new HSeparator());
        _list.AddChild(text);
    }

    private void Mark(IReadOnlyList<string> commanders, string clicked)
    {
        if (_checking != null) return;
        var recheck = _recheck;
        _focus = clicked;
        _picker?.Busy();
        _checking = Task.Run(() => recheck(commanders));
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_checking is not { IsCompleted: true } done) return;
        _checking = null;
        if (done.IsCompletedSuccessfully) _deck = done.Result;
        else GD.PushError($"[decks] the deck could not be checked: {done.Exception}");
        Build();
        _picker?.FocusCard(_focus);
        if (done.IsCompletedSuccessfully) _changed(_deck);
    }
}
