using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Game.Ui;
using Majik.Client.Game.Ui.Builder;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using static Majik.Client.Game.Theme.UiKit;
using MatchScreen = Majik.Client.Game.Scenes.Match;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table.Prompts;

public sealed class CardNameController(MatchScreen screen, CardNamePrompt prompt) : ModalController(screen, prompt)
{
    public const string SearchTag = "card-name-search";
    public const string ChooseTag = "choose-card-name";

    private CardSearchBox _search = null!;
    private CardResults _results = null!;
    private BuilderCardPreview _preview = null!;
    private Label _heading = null!;
    private Label _feedback = null!;
    private Button _choose = null!;
    private Button _fold = null!;
    private SceneTree? _tree;
    private string _query = "";
    private string? _message;
    private string? _rejection;
    private string? _selection;
    private (string Query, Task<CardNameSearch> Work)? _searching;
    private (string Name, Task<CardFace> Work)? _painting;
    private bool _compact;

    internal void DebugQuery(string query)
    {
        _search.Text = query;
        _search.CaretColumn = query.Length;
        SearchFor(query);
    }

    internal bool Settled => _searching == null && _painting == null;
    public bool SearchHasFocus => _search.HasFocus();

    public override void Enter()
    {
        base.Enter();
        _search.CallDeferred(Control.MethodName.GrabFocus);
        // The engine builds its name index on the first search (seconds): start it while the player reads.
        _ = Task.Run(CardNameSearch.Prepare);
        _tree = Screen.GetTree();
        _tree.ProcessFrame += ReceiveResults;
    }

    public override void Exit()
    {
        StopReceiving();
        base.Exit();
    }

    private void StopReceiving()
    {
        if (_tree != null) _tree.ProcessFrame -= ReceiveResults;
        _tree = null;
    }

    protected override void Build(ModalShell shell)
    {
        shell.TreeExiting += StopReceiving;
        shell.PanelWidth = Tokens.CardNameModalWidth;
        shell.Set("", prompt.Text);
        _search = Tagged(new CardSearchBox { PlaceholderText = "Search card names" }, SearchTag);
        _search.TextChanged += SearchFor;
        _search.GuiInput += SearchKeys;
        _heading = Label("", V.Heading);
        _feedback = Label("", V.Warning, wrap: true);
        _feedback.SetMeta("label", "Card name feedback");
        _results = new CardResults(selectOnClick: true)
            .MinSize(0, Tokens.CardNameListHeight).Expand(true, true);
        _results.Highlighted += Highlight;
        _results.Chosen += Choose;
        _results.BackToSearch += typed =>
        {
            _search.GrabFocus();
            _search.CaretColumn = _search.Text.Length;
            if (typed == null) return;
            _search.InsertTextAtCaret(typed);
            SearchFor(_search.Text);
        };
        _preview = new BuilderCardPreview
        {
            PreviewHeight = Tokens.CardNamePreviewHeight,
            Hint = "Select a name to preview the card.",
        };
        shell.Body.AddChild(_search);
        shell.Body.AddChild(HBox(16, VBox(8, _heading, _results, _feedback).Expand(true, true), _preview));
        _choose = Tagged(shell.AddButton("Choose", V.Primary, ChooseSelected), ChooseTag);
        _choose.CustomMinimumSize = new Vector2(Tokens.CardNameChooseWidth, _choose.CustomMinimumSize.Y);
        _choose.AddThemeFontSizeOverride("font_size", Tokens.CardNameChooseFontSize);
        _choose.ClipText = true;
        _choose.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _fold = shell.AddButton("Show table", V.Secondary, Fold);
        ShowSuggestions();
    }

    public override void Refresh()
    {
        _rejection = Screen.Rejection;
        UpdateFeedback();
        UpdateChoose();
    }

    public override void Cancel()
    {
        _search.Clear();
        SearchFor("");
        if (!_compact) _search.GrabFocus();
    }

    // Space never submits this mandatory choice. Enter belongs to the focused editor or list.
    public override void Primary() { }

    private void Fold()
    {
        _compact = !_compact;
        if (Shell is not { } shell) return;
        shell.SetCompact(_compact, Tokens.CardNameCompactBand);
        _choose.Visible = !_compact;
        _fold.Text = _compact ? "Return to choice" : "Show table";
        (_compact ? (Control)_fold : _search).GrabFocus();
    }

    private void SearchKeys(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true } key) return;
        switch (key.Keycode)
        {
            case Key.Up or Key.Down or Key.Pageup or Key.Pagedown:
                _results.MoveSelection(key.Keycode);
                break;
            case Key.Enter or Key.KpEnter:
                if (!key.Echo) ChooseSelected();
                break;
            case Key.Escape:
                Cancel();
                break;
            default:
                return;
        }
        _search.AcceptEvent();
    }

    private void SearchFor(string text)
    {
        var query = text.Trim();
        if (_query == query) return;
        _query = query;
        _rejection = null;
        if (_query.Length == 0)
        {
            ShowSuggestions();
            return;
        }
        ShowNames("Search results", [], "Searching…", null, null);
        // At most one search in flight. While it runs, the field can keep changing.
        if (_searching == null) StartSearch();
    }

    private void StartSearch()
    {
        var query = _query;
        _searching = (query, Task.Run(() => CardNameSearch.Run(query, prompt.NonlandOnly)));
    }

    private void ReceiveResults()
    {
        if (_searching is { Work.IsCompleted: true } search)
        {
            _searching = null;
            if (search.Query == _query)
            {
                if (search.Work.IsCompletedSuccessfully)
                {
                    var results = search.Work.Result;
                    ShowNames("Search results", results.Names, "", results.Message, results.FirstChoice);
                }
                else
                {
                    GD.PushError($"Card name search failed: {search.Work.Exception?.GetBaseException().Message}");
                    ShowNames("Search results", [], "", "Could not search for card names. Try again.", null);
                }
            }
            else
            {
                _ = search.Work.Exception;
                if (_query.Length > 0) StartSearch();
            }
        }
        if (_painting is not { Work.IsCompleted: true } preview) return;
        _painting = null;
        if (preview.Name == _selection && preview.Work.IsCompletedSuccessfully)
            _preview.ShowFace(preview.Work.Result);
        else
        {
            if (preview.Work.Exception is { } error) GD.PushError($"Card name preview failed: {error.GetBaseException().Message}");
            if (preview.Name != _selection && _selection != null) StartPreview(_selection);
        }
    }

    private void ShowSuggestions() => ShowNames("Names seen in this game", prompt.Suggested,
        "No names seen yet. Search for a card.", null, prompt.Suggested.FirstOrDefault());

    private void ShowNames(string heading, IReadOnlyList<string> names, string empty, string? message, string? selected)
    {
        _heading.Text = heading;
        _message = message;
        _results.Show(names, empty, keep: false);
        _results.Select(selected);
        if (selected == null) Highlight(null);
        UpdateFeedback();
    }

    private void Highlight(string? name)
    {
        if (_selection != name)
        {
            _selection = name;
            _preview.ShowFace(null);
            if (_painting == null && name != null) StartPreview(name);
        }
        UpdateChoose();
    }

    private void StartPreview(string name)
    {
        var cards = Cards;
        _painting = (name, Task.Run(() => CardFace.ForChosenName(name, cards)));
    }

    private void UpdateFeedback()
    {
        _feedback.Text = _rejection ?? _message ?? "";
        _feedback.Visible = _feedback.Text.Length > 0;
    }

    private void UpdateChoose()
    {
        _choose.Text = _selection is { } name ? $"Choose {name}" : "Choose";
        _choose.TooltipText = _choose.Text;
        _choose.Disabled = _selection == null || Vm.IsSubmitting;
    }

    private void ChooseSelected()
    {
        if (_selection is { } name) Choose(name);
    }

    private void Choose(string name) => Submit(Intents.ChooseCardName(name));
}
