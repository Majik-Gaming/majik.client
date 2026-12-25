using Godot;
using Majik.Client.Game.Autoload;
using Majik.Client.Game.Theme;
using Majik.Client.Game.Ui;
using Majik.Client.Game.Ui.Builder;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Scenes;

/// <summary>
/// The deck builder (Commander: one commander or two, and a companion): the cards that work and fit on the left, the deck
/// in the middle, the card rested on and the engine's verdict on the right. All of it is
/// <see cref="DeckBuilderModel"/>'s; this draws it and passes on what the player does. The deck
/// saves itself, and nothing is lost by leaving or closing the window: a write that fails is said,
/// and leaving then asks.
/// </summary>
public partial class DeckBuilder : Control
{
    private DeckBuilderModel _model = null!;
    private LineEdit _search = null!;
    private CardResults _results = null!;
    private DeckColumn _deck = null!;
    private CardSide _side = null!;
    private FilterBar _filters = null!;
    private Button _back = null!, _keep = null!, _retrySave = null!, _retryCards = null!;
    private Button _rename = null!, _undo = null!, _redo = null!, _duplicate = null!, _copy = null!, _paste = null!;
    private LineEdit _nameBox = null!;
    private string? _copied; // the text copied, while the deck still reads as it
    private Label _name = null!, _players = null!, _status = null!, _found = null!, _cardsHint = null!, _prompt = null!, _promptHint = null!, _notice = null!;
    private Control _chooser = null!;
    private int _version = -1, _resultsVersion = -1, _resultsQuestion = -1;
    private MatchFormat _formatBefore = MatchFormat.Commander;

    /// <summary>Debug (gallery): the engine's answers by script, so pictures do not change as cards
    /// are proved. Null = the engine's.</summary>
    public static Func<IBuilderEngine>? ScriptedEngine { get; set; }

    /// <summary>Debug (gallery): how a deck is written, to show a write that fails.</summary>
    public static Func<SavedDeck, SavedDeck?, SavedDeck>? ScriptedSave { get; set; }

    private static SessionHost Host => SessionHost.Instance;

    /// <summary>Debug (gallery, scenarios).</summary>
    public DeckBuilderModel Model => _model;

    /// <summary>Debug (scenarios): everything asked for has arrived and is drawn.</summary>
    public bool Settled => _model.ResultsState != ResultsState.Loading && !_model.Searching && !_model.Resting
        && _model.Verdict.State != VerdictState.Checking && _version == _model.Version && _resultsVersion == _model.ResultsVersion;

    /// <summary>Debug (scenarios): the rows the card list holds.</summary>
    public int RowsAlive => _results.RowsAlive;

    /// <summary>Debug (gallery): as typing in the search box.</summary>
    public void DebugSearch(string text)
    {
        _search.Text = text;
        _model.Search(text);
    }

    /// <summary>Debug (gallery): as the Rename button.</summary>
    public void DebugRename() => StartRename();

    public override void _Ready()
    {
        // The builder is for a Commander game: deck select has that format when it is left with a
        // deck, and the one it had when nothing was built.
        var format = MatchFormat.Commander;
        (_formatBefore, Host.Format) = (Host.Format, format);
        _model = new DeckBuilderModel(Host.Library, Host.Library.Find(Host.BuilderDeck), SavedDeckOffer.Seats(format, Host.TableSize),
            ScriptedEngine?.Invoke() ?? new BuilderEngine(), TimeProvider.System, ScriptedSave);

        AddChild(new TableBackground(Tokens.TableCentre, 0.5f, 0.4f).Full());

        _back = Button("‹  " + BuilderCopy.Back, V.Secondary, () => Leave(ToDeckSelect), 44);
        _back.SetMeta("label", BuilderCopy.Back);
        _name = Label("", V.ModalTitle).Expand();
        _name.ClipText = true;
        _name.MouseFilter = MouseFilterEnum.Pass; // a shortened name is read in its tooltip
        _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _players = Label(BuilderCopy.Title(_model.Seats), V.Eyebrow);
        _nameBox = new LineEdit { MaxLength = DeckLibrary.MaxNameLength, Visible = false }.MinSize(0, 44).Expand();
        _nameBox.SetMeta("label", "Deck name");
        _nameBox.TextSubmitted += _ => EndRename(keep: true, refocus: true);
        _nameBox.FocusExited += () => EndRename(keep: true);
        _rename = Button(BuilderCopy.Rename, V.Secondary, StartRename, 44).Tip("F2");
        _undo = Button(BuilderCopy.Undo, V.Secondary, () => Step(_model.Undo), 44).Tip("Ctrl+Z");
        _redo = Button(BuilderCopy.Redo, V.Secondary, () => Step(_model.Redo), 44).Tip("Ctrl+Y");
        _duplicate = Button(BuilderCopy.Duplicate, V.Secondary, () => { WriteTyped(); _model.Duplicate(); }, 44);
        _copy = Button(BuilderCopy.CopyText, V.Secondary, CopyText, 44);
        // Wide enough for either of its words, so the header does not move.
        _copy.CustomMinimumSize = new Vector2(Tokens.BuilderCopyWidth, 44);
        _paste = Button(BuilderCopy.ImportCards, V.Secondary, ImportCards, 44);
        _status = Label("", V.Muted, HorizontalAlignment.Right);
        _retrySave = Button(BuilderCopy.TryAgain, V.Secondary, () => _model.Retry(), 44);
        _retrySave.Visible = false;
        _retrySave.SetMeta("label", "Save again");
        var header = HBox(12, _back, _name, _nameBox, _rename, _players, _status, _retrySave, _undo, _redo);

        _notice = Label("", V.Warning, wrap: true);

        _prompt = Label(BuilderCopy.ChooseCommander, V.Heading);
        _promptHint = Label(BuilderCopy.ChooseCommanderHint, V.Sub, wrap: true);
        _keep = Button(BuilderCopy.KeepCommander, V.Secondary, () => _model.CancelPick(), 44);
        _chooser = HBox(12, VBox(2, _prompt, _promptHint).Expand(), _keep);
        _search = new LineEdit { ClearButtonEnabled = true, MaxLength = 500 }.MinSize(0, 44).Expand();
        _search.SetMeta("label", "Search cards");
        _search.TextChanged += text => _model.Search(text);
        _search.GuiInput += e =>
        {
            if (e is InputEventKey { Pressed: true, Keycode: Key.Down or Key.Enter or Key.KpEnter })
            {
                _results.GrabFocus();
                _search.AcceptEvent();
            }
        };
        _found = Label("", V.Small).Expand();
        _found.ClipText = true;
        _found.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _retryCards = Button(BuilderCopy.TryAgain, V.Secondary, () => _model.Retry(), 44);
        _retryCards.Visible = false;
        _results = new CardResults().Expand(true, true);
        _results.SetSources(name => _model.Cards?.Find(name), name => _model.Copies(name), name => _model.RowProblem(name));
        _results.Looked += names => _model.Look(names);
        _results.Chosen += Choose;
        _results.Removed += name => { if (_model.Picking == Picking.Cards) _model.RemoveOne(name); };
        _results.Pointed += name => _model.Point(name);
        _results.BackToSearch += typed =>
        {
            _search.GrabFocus();
            _search.CaretColumn = _search.Text.Length;
            if (typed == null) return;
            _search.InsertTextAtCaret(typed);
            _model.Search(_search.Text);
        };
        _cardsHint = Label(BuilderCopy.CardsHint, V.Small);
        _filters = new FilterBar();
        _filters.Use(_model);
        var left = VBox(10, _chooser, _search, _filters, HBox(12, _found, _retryCards, _cardsHint), _results).Expand(true, true);

        _deck = new DeckColumn().MinSize(Tokens.BuilderDeckWidth, 0);
        _deck.Use(_model);
        _deck.ChangeCommander += card => Slot(() => _model.ChangeCommander(card));
        _deck.AddSecondCommander += () => Slot(_model.AddSecondCommander);
        _deck.ChooseCompanion += () => Slot(_model.ChooseACompanion);
        _deck.Pointed += name => _model.Point(name);
        _deck.Replace += name =>
        {
            WriteTyped();
            if (!_model.FindReplacement(name)) return;
            _search.Text = "";
            _results.CallDeferred(Control.MethodName.GrabFocus);
        };

        _side = new CardSide(() => Leave(ToDeckSelect)).MinSize(Tokens.BuilderSideWidth, 0);
        _side.Done.SetMeta("label", BuilderCopy.Done);

        // Under the deck, what is done with the whole of it.
        _deck.Expand(false, true);
        var middle = VBox(8, _deck, HBox(8, _duplicate.Expand(), _paste, _copy)).MinSize(Tokens.BuilderDeckWidth, 0);
        var columns = HBox(Tokens.BuilderGap, left, middle, _side).Expand(true, true);
        AddChild(Margin(VBox(10, header, _notice, columns), Tokens.BuilderMargin, 14, Tokens.BuilderMargin, 16).Full());
        Apply();
        _search.CallDeferred(Control.MethodName.GrabFocus);
    }

    public override void _Process(double delta)
    {
        _model.Tick();
        if (_model.ResultsVersion != _resultsVersion)
        {
            _resultsVersion = _model.ResultsVersion;
            _results.Show(_model.Results, EmptyText(), keep: _model.ResultsQuestion == _resultsQuestion);
            _resultsQuestion = _model.ResultsQuestion;
            _version = -1;
        }
        if (_model.Version != _version) Apply();
    }

    private string EmptyText() => _model.ResultsState switch
    {
        ResultsState.Loading => BuilderCopy.Loading,
        ResultsState.Failed => BuilderCopy.ChecksStopped(_model.ResultsFailure ?? ""),
        _ when _model.Filter.Any => $"{BuilderCopy.NoResults}\n{BuilderCopy.FilteredResultsWhy}",
        _ => $"{BuilderCopy.NoResults}\n{_model.Picking switch
        {
            Picking.SecondCommander => BuilderCopy.NoSecondResultsWhy,
            Picking.Companion => BuilderCopy.NoCompanionResultsWhy,
            _ => BuilderCopy.NoResultsBecause(_model.ChoosingCommander, _model.WorksOnly, _model.AllowedOnly),
        }}",
    };

    private string CountOfResults() => _model.Picking switch
    {
        Picking.Commander => BuilderCopy.Commanders(_model.Results.Count),
        Picking.SecondCommander => BuilderCopy.SecondCommanders(_model.Results.Count),
        Picking.Companion => BuilderCopy.Companions(_model.Results.Count),
        _ => BuilderCopy.Found(_model.Results.Count),
    };

    // A slot of the deck column is to be filled: the list turns to its cards.
    private void Slot(Action pick)
    {
        WriteTyped();
        pick();
        _search.Text = "";
        _search.GrabFocus();
    }

    private void Apply()
    {
        _version = _model.Version;
        var picking = _model.Picking;
        var choosing = picking != Picking.Cards;
        _chooser.Visible = choosing;
        _keep.Visible = _model.CanCancelPick;
        _keep.Text = picking == Picking.Commander ? BuilderCopy.KeepCommander : BuilderCopy.Cancel;
        (_prompt.Text, _promptHint.Text, _search.PlaceholderText) = picking switch
        {
            Picking.SecondCommander => (BuilderCopy.ChooseSecondCommander, BuilderCopy.SecondBeside(_model.PartnerFor ?? ""),
                BuilderCopy.SearchSecondCommanders),
            Picking.Companion => (BuilderCopy.ChooseCompanion, BuilderCopy.CompanionHint, BuilderCopy.SearchCompanions),
            Picking.Commander => (BuilderCopy.ChooseCommander, BuilderCopy.ChooseCommanderHint, BuilderCopy.SearchCommanders),
            _ => (_prompt.Text, _promptHint.Text, BuilderCopy.SearchCards),
        };
        _cardsHint.Text = choosing ? BuilderCopy.CommanderCardsHint : BuilderCopy.CardsHint;
        _name.Text = _model.Deck.Name.Length > 0 ? _model.Deck.Name : BuilderCopy.NewDeck;
        _name.TooltipText = _name.Text;
        _undo.Disabled = !_model.CanUndo;
        _redo.Disabled = !_model.CanRedo;
        _duplicate.Disabled = !_model.CanDuplicate;
        _copy.Disabled = _model.Deck.Main.Count == 0 && _model.Deck.Sideboard.Count == 0;
        if (_copied != null && _copied != _model.AsText) _copied = null;
        _copy.Text = _copied != null ? BuilderCopy.CopiedText : BuilderCopy.CopyText;
        _status.Text = _model.SaveError != null ? BuilderCopy.NotSaved
            : _model.Unsaved ? BuilderCopy.Saving
            : _model.HasFile ? BuilderCopy.Saved : BuilderCopy.NotSavedYet;
        _status.ThemeTypeVariation = _model.SaveError != null ? V.Warning : V.Muted;
        _retrySave.Visible = _model.SaveError != null;
        // Why a write failed has the whole width: the header keeps its room for the deck's name.
        _notice.Text = _model.SaveError is { } why ? $"{BuilderCopy.NotSaved}: {why}" : _model.Refusal ?? _model.Notice ?? "";
        _notice.Visible = _notice.Text.Length > 0;
        _filters.Refresh();
        _found.Text = _model.ResultsState switch
        {
            ResultsState.Loading => BuilderCopy.Loading,
            ResultsState.Failed => BuilderCopy.ChecksStopped(_model.ResultsFailure ?? ""),
            _ when _model.ResultsFailure != null => BuilderCopy.ChecksStopped(_model.ResultsFailure),
            _ when _model.Confirming => $"{CountOfResults()} · {BuilderCopy.Confirming}",
            _ => CountOfResults(),
        };
        _found.TooltipText = _found.Text;
        _retryCards.Visible = _model.ResultsFailure != null;
        _results.Refresh();
        _deck.Refresh();
        _side.ShowCard(_model.Previewed);
        _side.ShowStats(_model.Stats);
        _side.ShowVerdict(_model.Verdict);
        LinkTabRing();
    }

    private void StartRename()
    {
        WriteTyped();
        _nameBox.Text = _model.Deck.Name;
        _nameBox.Visible = true;
        _name.Visible = _rename.Visible = false;
        _nameBox.GrabFocus();
        _nameBox.Edit();
        _nameBox.SelectAll();
        LinkTabRing();
    }

    // Enter and leaving the box keep the name; Escape does not. An empty one changes nothing.
    private void EndRename(bool keep, bool refocus = false)
    {
        if (!_nameBox.Visible) return;
        var typed = _nameBox.Text;
        _nameBox.Visible = false;
        _name.Visible = _rename.Visible = true;
        if (keep) _model.Rename(typed);
        if (refocus) _rename.GrabFocus();
        LinkTabRing();
    }

    // A count or a name still being typed belongs to the deck before anything is done with it.
    private void WriteTyped()
    {
        _deck.CommitTyped();
        EndRename(keep: true);
    }

    private void Step(Action step)
    {
        WriteTyped();
        step();
        if (_search.Text != _model.Query) _search.Text = _model.Query;
    }

    private void CopyText()
    {
        WriteTyped();
        ClipboardText.Copy(_copied = _model.AsText);
        Apply();
    }

    // A pasted list's cards into this deck: what does not go in is named first.
    private void ImportCards()
    {
        WriteTyped();
        AddChild(new ImportCardsModal(GetViewportRect().Size, _model));
    }

    // A text box takes Ctrl+Z and Ctrl+Y for its own typing.
    private bool TypingInABox() => GetViewport().GuiGetFocusOwner() switch
    {
        TextEdit => true,
        LineEdit box => _deck.Typing(box),
        _ => false,
    };

    private void Choose(string name)
    {
        var picking = _model.Picking;
        if (picking == Picking.Cards)
        {
            _model.Add(name);
            return;
        }
        var taken = picking switch
        {
            Picking.SecondCommander => _model.ChooseSecondCommander(name),
            Picking.Companion => _model.ChooseCompanion(name),
            _ => _model.ChooseCommander(name),
        };
        if (!taken) return;
        _search.Text = "";
        _search.CallDeferred(Control.MethodName.GrabFocus);
    }

    // Tab: back, the chooser's button, search, the cards, the deck (one stop), the reasons, Done.
    private void LinkTabRing()
    {
        if (!IsInsideTree()) return;
        var stops = _deck.Stops;
        var owner = GetViewport().GuiGetFocusOwner();
        var deckStop = owner != null && stops.Contains(owner) ? owner : stops.FirstOrDefault();
        var ring = new List<Control> { _back, _nameBox, _rename, _retrySave, _undo, _redo, _keep, _search };
        ring.AddRange(_filters.Stops(owner));
        ring.AddRange([_retryCards, _results]);
        if (deckStop != null) ring.Add(deckStop);
        ring.AddRange(_deck.Slots);
        ring.AddRange(_deck.Removers);
        ring.Add(_duplicate);
        ring.Add(_paste);
        ring.Add(_copy);
        ring.Add(_side.Reasons);
        ring.Add(_side.Done);
        ring.RemoveAll(c => !c.IsVisibleInTree() || c.FocusMode == FocusModeEnum.None || c is Button { Disabled: true });
        for (var i = 0; i < ring.Count; i++)
        {
            ring[i].FocusNext = ring[i].GetPathTo(ring[(i + 1) % ring.Count]);
            ring[i].FocusPrevious = ring[i].GetPathTo(ring[(i - 1 + ring.Count) % ring.Count]);
        }
        // Tab from anywhere in a filter group goes where it does from the group's stop.
        foreach (var group in _filters.Groups)
        {
            // While another screen takes this one away, some of it shows no longer.
            if (group.FirstOrDefault(ring.Contains) is not { } stop) continue;
            var at = ring.IndexOf(stop);
            foreach (var button in group.Where(b => b != stop))
            {
                button.FocusNext = button.GetPathTo(ring[(at + 1) % ring.Count]);
                button.FocusPrevious = button.GetPathTo(ring[(at - 1 + ring.Count) % ring.Count]);
            }
        }
        foreach (var stop in stops.Where(s => s != deckStop))
        {
            if (_deck.Slots.Concat(_deck.Removers).Concat([_duplicate, _paste, _copy, _side.Reasons, _side.Done]).FirstOrDefault(ring.Contains) is { } next)
                stop.FocusNext = stop.GetPathTo(next);
            stop.FocusPrevious = stop.GetPathTo(_results);
        }
    }

    private void ToDeckSelect()
    {
        // The deck just built is the one chosen for you; any bot can be given it there.
        if (_model.HasFile) Host.ChosenSaved = _model.Deck.Id;
        else Host.Format = _formatBefore;
        Host.GoTo(Screens.DeckSelect);
    }

    /// <summary>Write what is unwritten, then <paramref name="go"/>; when the write fails, ask
    /// first.</summary>
    private void Leave(Action go)
    {
        if (WriteNow())
        {
            go();
            return;
        }
        if (Modal() != null) return;
        var modal = new ModalShell().Set(BuilderCopy.NotSaved, BuilderCopy.LeaveTitle);
        modal.PanelWidth = 560;
        modal.Body.AddChild(Label(_model.SaveError ?? "", V.Sub, wrap: true));
        modal.AddButton(BuilderCopy.Stay, V.Secondary, modal.Close);
        modal.AddButton(BuilderCopy.Leave, V.Primary, () =>
        {
            modal.Close();
            _abandoned = true;
            go();
        });
        AddChild(modal);
        modal.FocusFirstButton();
    }

    private bool _abandoned;

    private ModalShell? Modal() => GetChildren().OfType<ModalShell>().LastOrDefault(m => !m.IsQueuedForDeletion() && !m.HasMeta(ModalShell.ClosingMeta));

    /// <summary>Write everything done so far, a count still being typed included. False when it
    /// could not be written.</summary>
    public bool WriteNow()
    {
        WriteTyped();
        return _model.Flush();
    }

    /// <summary>The window is closing. False when the deck cannot be written: the player is asked,
    /// and <paramref name="quit"/> runs if they leave anyway.</summary>
    public bool MayQuit(Action quit)
    {
        if (_abandoned || WriteNow()) return true;
        Leave(quit);
        return false;
    }

    // Whatever takes the screen away, what was done is written.
    public override void _ExitTree()
    {
        if (!_abandoned) _model.Flush();
        _model.Dispose();
    }

    public override void _Input(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } key) return;
        var modal = Modal();
        if (key.Keycode == Key.Escape)
        {
            if (modal != null) modal.Close();
            else if (_nameBox.Visible) EndRename(keep: false, refocus: true);
            else if (_deck.GiveUpTyping()) { }
            else if (_search.Text.Length > 0)
            {
                _search.Text = "";
                _model.Search("");
                _search.GrabFocus();
            }
            else if (_model.CanCancelPick) _model.CancelPick();
            else Leave(ToDeckSelect);
            GetViewport().SetInputAsHandled();
        }
        else if (modal == null && key.CtrlPressed && key.Keycode is Key.Z or Key.Y && !TypingInABox())
        {
            Step(key.Keycode == Key.Y || key.ShiftPressed ? _model.Redo : _model.Undo);
            GetViewport().SetInputAsHandled();
        }
        else if (modal == null && key.Keycode == Key.F2)
        {
            StartRename();
            GetViewport().SetInputAsHandled();
        }
        else if (modal == null && key.Keycode == Key.F && key.CtrlPressed)
        {
            _search.GrabFocus();
            _search.SelectAll();
            GetViewport().SetInputAsHandled();
        }
        else if (key.Keycode == Key.Tab && modal != null && GetViewport().GuiGetFocusOwner() is { } owner && !modal.IsAncestorOf(owner))
        {
            modal.FocusWrap(!key.ShiftPressed);
            GetViewport().SetInputAsHandled();
        }
    }
}
