using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Presentation.Precons;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Session.Precons;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui;

/// <summary>
/// "Get precon decks" (#355566487): MTGJSON's Commander decks, newest first with the ready ones on
/// top, and "Add" for one. The list is asked for when the box opens and a deck when "Add" is pressed;
/// closing the box, or pressing another "Add", cancels the request before. Downloaded, checked and
/// judged off the main thread. Every downloaded word goes to a plain label or button.
/// </summary>
public partial class PreconDecksModal : ModalShell
{
    private sealed record Row(PreconRow Deck, Control Line, Label Held, Label? Ready);

    private sealed record Got(PreconAnswer<ParsedDeckList> Answer, DeckImportResult? Checked);

    private readonly PreconSource _source;
    private readonly DeckLibrary _library;
    private readonly AddedPrecons _added;
    private readonly int _seats;
    private readonly Action _changed;
    private readonly List<Row> _rows = new();
    private readonly LineEdit _search;
    private readonly Label _say, _none;
    private readonly VBoxContainer _list;
    private readonly Button _close, _again, _cancel, _copy, _open, _choose;
    private CancellationTokenSource _cancelling = new();
    private Task<PreconAnswer<PreconIndex>>? _indexing;
    private Task<Got>? _getting;
    private PreconRow? _wanted;
    private DeckImportResult? _checked;
    private string _note = "";
    private string? _deck;

    /// <summary>Debug (scenarios): a request or a check is running.</summary>
    public bool Busy => _indexing != null || _getting != null;

    /// <param name="seats">The seats of the table an added deck is checked for.</param>
    /// <param name="changed">A deck was added to the library.</param>
    /// <param name="choose">The player chooses the added deck.</param>
    /// <param name="open">The player opens the added deck in the deck builder.</param>
    public PreconDecksModal(Vector2 screen, PreconSource source, DeckLibrary library, AddedPrecons added, int seats,
        Action changed, Action<string> choose, Action<string> open)
    {
        (_source, _library, _added, _seats, _changed) = (source, library, added, seats, changed);
        Name = "PreconDecks"; // as the layout audit names it
        Set("Commander", PreconCopy.Title, PreconCopy.Source);
        PanelWidth = Mathf.Min(760, screen.X - 64);

        _search = new LineEdit { PlaceholderText = PreconCopy.SearchHint, ClearButtonEnabled = true }.MinSize(0, 44).Expand();
        _search.SetMeta("label", "Search precon decks");
        _search.TextChanged += _ => Filter();
        _say = Label("", V.Sub, wrap: true);
        _say.SetMeta("precon_says", true);
        _none = Label(PreconCopy.NoMatch, V.Muted);
        _none.Visible = false;
        _list = VBox(6, _none).Expand();
        Body.AddChild(_search);
        Body.AddChild(_say);
        var rows = Margin(_list, 4, 4, 14, 4).Expand();
        // The list keeps its height while the search narrows it.
        rows.CustomMinimumSize = new Vector2(0, 460);
        SetScrollableBody(rows, 4, 460);

        _close = AddButton("Close", V.Secondary, Close);
        _again = AddButton(PreconCopy.TryAgain, V.Secondary, AskForList);
        _cancel = AddButton("Cancel", V.Secondary, () => { Tell(""); Offer(); _search.GrabFocus(); });
        _copy = AddButton(PreconCopy.AddCopy, V.Primary, Keep);
        _open = AddButton(BuilderCopy.OpenInBuilder, V.Primary, () => { var id = _deck!; Close(); open(id); });
        _choose = AddButton(PreconCopy.Choose, V.Primary, () => { var id = _deck!; Close(); choose(id); });
        Offer();
        TreeExiting += Stop;
    }

    public override void _Ready()
    {
        base._Ready();
        _search.CallDeferred(Control.MethodName.GrabFocus);
        AskForList();
    }

    // The request before is no longer wanted: nothing of it is shown or saved as a deck.
    private void Stop()
    {
        _cancelling.Cancel();
        _cancelling = new CancellationTokenSource();
        _indexing = null;
        _getting = null;
    }

    private void Tell(string text)
    {
        _say.Text = text;
        _say.Visible = text.Length > 0;
    }

    // The footer: Close alone unless said otherwise. A deck is offered to play only when the check
    // has nothing against it; one with something to fix is offered to the deck builder instead.
    private void Offer(bool again = false, bool ask = false, string? deck = null, bool fix = false)
    {
        _deck = deck;
        _close.Visible = !ask;
        _again.Visible = again;
        _cancel.Visible = _copy.Visible = ask;
        _choose.Visible = deck != null && !fix;
        _open.Visible = deck != null && fix;
    }

    private void FocusOffer() => (_choose.Visible ? _choose : _open).CallDeferred(Control.MethodName.GrabFocus);

    private void AskForList()
    {
        Stop();
        Offer();
        Tell(PreconCopy.GettingList);
        _indexing = _source.GetIndexAsync(_cancelling.Token);
    }

    private void Ask(PreconRow row)
    {
        Stop();
        Offer();
        Tell(PreconCopy.Getting(row.Entry.Name));
        _wanted = row;
        var (source, file, seats, token) = (_source, row.Entry.FileName, _seats, _cancelling.Token);
        _getting = Task.Run(async () =>
        {
            var answer = await source.GetDeckAsync(file, token).ConfigureAwait(false);
            return new Got(answer, answer.Value == null ? null : DeckImport.Check(answer.Value, MatchFormat.Commander, seats));
        }, token);
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        // Closed this frame (reduce motion frees it at the frame's end): nothing late is shown or saved.
        if (IsQueuedForDeletion()) return;
        if (_indexing is { IsCompleted: true } index)
        {
            _indexing = null;
            if (index.IsCompletedSuccessfully) ShowList(index.Result);
            else if (index.IsFaulted)
            {
                GD.PushError($"[precons] the list could not be got: {index.Exception}");
                Tell(PreconCopy.NotChecked);
                Offer(again: true);
            }
        }
        if (_getting is { IsCompleted: true } got)
        {
            _getting = null;
            if (got.IsCompletedSuccessfully) Judge(got.Result);
            else if (got.IsFaulted)
            {
                GD.PushError($"[precons] a deck could not be got: {got.Exception}");
                Tell(PreconCopy.NotChecked);
            }
        }
    }

    private void ShowList(PreconAnswer<PreconIndex> answer)
    {
        if (answer.Value is not { } index)
        {
            Tell(PreconCopy.Failed(answer));
            Offer(again: true);
            _again.CallDeferred(Control.MethodName.GrabFocus);
            return;
        }
        var notes = new List<string>();
        if (answer.Failure != null) notes.Add(PreconCopy.Old(answer));
        if (index.LeftOut > 0) notes.Add(PreconCopy.LeftOut(index.LeftOut));
        Tell(string.Join('\n', notes));
        foreach (var old in _rows)
        {
            _list.RemoveChild(old.Line);
            old.Line.QueueFree();
        }
        _rows.Clear();
        var decks = _library.Decks;
        var added = _added.All();
        foreach (var deck in PreconList.Rows(index, PreconList.KnownReady)) AddRow(deck, decks, added);
        Filter();
        _search.GrabFocus();
    }

    private void AddRow(PreconRow deck, IReadOnlyList<SavedDeck> decks, IReadOnlyDictionary<string, string> added)
    {
        var name = Label(deck.Entry.Name, null);
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.Expand();
        name.MouseFilter = MouseFilterEnum.Pass; // a label shows its tooltip only when it takes the pointer
        name.TooltipText = deck.Entry.Name;
        var held = Label(PreconCopy.InMyDecks, V.Muted);
        held.Visible = PreconList.InLibrary(deck.Entry, decks, added);
        var line = HBox(10, name);
        Label? ready = null;
        if (deck.Ready)
        {
            ready = Label(PreconCopy.Ready, V.Eyebrow).Tip(PreconCopy.ReadyHint);
            ready.MouseFilter = MouseFilterEnum.Pass;
            line.AddChild(ready);
        }
        line.AddChild(held);
        line.AddChild(Label(deck.Set, V.Muted));
        var add = Button(PreconCopy.Add, V.Secondary, () => Ask(deck), 44);
        add.SetMeta("label", $"{PreconCopy.Add} {deck.Label}");
        line.AddChild(add);
        _rows.Add(new Row(deck, line, held, ready));
        _list.AddChild(line);
    }

    private void Filter()
    {
        var shown = 0;
        foreach (var row in _rows)
        {
            row.Line.Visible = row.Deck.Matches(_search.Text);
            if (row.Line.Visible) shown++;
        }
        _none.Visible = _rows.Count > 0 && shown == 0;
    }

    private void Judge(Got got)
    {
        _note = got.Answer.Failure == null ? ""
            : (got.Answer.Value == null ? PreconCopy.Failed(got.Answer) : PreconCopy.Old(got.Answer)) + "\n";
        if (got.Checked is not { } list)
        {
            Tell(_note.TrimEnd());
            return;
        }
        _checked = list;
        var entry = _wanted!.Entry;
        // The check is what counts: a deck it refuses is no longer called ready.
        if (!PreconCopy.IsReady(list) && RowOf(entry)?.Ready is { } mark) mark.Visible = false;
        var decision = PreconAdd.Decide(list, _library, entry.Name, _added.DeckFor(entry.FileName));
        switch (decision.Step)
        {
            case PreconStep.Held:
                _added.Remember(entry.FileName, decision.Deck!.Id);
                if (RowOf(entry) is { } there) there.Held.Visible = true;
                Tell(_note + PreconCopy.AlreadyThere(decision.Deck.Name, list, _seats));
                Offer(deck: decision.Deck.Id, fix: !PreconCopy.IsReady(list));
                FocusOffer();
                break;
            case PreconStep.Ask:
                Tell(_note + PreconCopy.Ask(decision.Deck!.Name));
                Offer(ask: true);
                _cancel.CallDeferred(Control.MethodName.GrabFocus);
                break;
            default:
                Keep();
                break;
        }
    }

    private Row? RowOf(PreconEntry entry) => _rows.FirstOrDefault(r => r.Deck.Entry.FileName == entry.FileName);

    // Add the checked list as a new deck: a saved deck is never written over.
    private void Keep()
    {
        var list = _checked!;
        var entry = _wanted!.Entry;
        SavedDeck deck;
        try
        {
            deck = _library.Add(list);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            GD.PushWarning($"[precons] a deck was not saved: {ex.Message}");
            Tell(_note + PreconCopy.NotSaved);
            Offer();
            return;
        }
        _added.Remember(entry.FileName, deck.Id);
        if (RowOf(entry) is { } row) row.Held.Visible = true;
        Tell(_note + PreconCopy.Added(deck.Name, list, _seats));
        Offer(deck: deck.Id, fix: !PreconCopy.IsReady(list));
        FocusOffer();
        _changed();
    }
}
