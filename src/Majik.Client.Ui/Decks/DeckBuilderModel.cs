using Majik.Client.Session;
using Majik.Client.Session.Decks;

namespace Majik.Client.Ui.Decks;

public enum ResultsState
{
    /// <summary>The engine has not answered enough to offer any card.</summary>
    Loading,

    /// <summary>A check stopped and there is nothing to offer (<see cref="DeckBuilderModel.ResultsFailure"/>).</summary>
    Failed,

    Ready,
}

/// <summary>What a click on a card of the list does: add it, or fill one of the deck's slots.</summary>
public enum Picking { Cards, Commander, SecondCommander, Companion }

public enum VerdictState { None, Checking, Ready, NotReady, Failed }

/// <summary>What is said of the deck: a headline and the engine's reasons, unchanged.</summary>
public sealed record BuilderVerdict(VerdictState State, string Headline, IReadOnlyList<string> Reasons);

/// <summary>A line of the deck column.</summary>
/// <param name="Problem">The engine's reason against this card, or null.</param>
public sealed record DeckRow(string Name, int Count, IndexedCard? Card, string? Problem, bool Commander = false,
    bool Sideboard = false);

public sealed record DeckSection(string Title, int Count, IReadOnlyList<DeckRow> Rows)
{
    /// <summary>For a group of cards to fix, the engine's reason against them; else null.</summary>
    public string? Why { get; init; }

    public bool HoldsCommander => Rows.Any(r => r.Commander);
}

/// <summary>What the deck is made of.</summary>
/// <param name="Curve">Nonland cards by mana value, 0 to 7+ as the filters have them.</param>
/// <param name="Colours">How many nonland cards have each colour in their identity (WUBRG order,
/// absent colours left out).</param>
public sealed record DeckStats(IReadOnlyList<int> Curve, IReadOnlyList<(char Colour, int Cards)> Colours,
    int Lands, int Creatures, int Others);

/// <summary>
/// The deck builder without its screen: the deck being built, the search, the verdict and the
/// saving. The screen calls <see cref="Tick"/> every frame and draws what changed
/// (<see cref="Version"/>, <see cref="ResultsVersion"/>). It judges nothing: every offered card,
/// every reason and the deck size are the engine's.
/// </summary>
public sealed class DeckBuilderModel : IDisposable
{
    /// <summary>A deck is saved this long after its last change.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    /// <summary>A card is shown large only after the pointer or the keyboard rests on it this long,
    /// so that moving and scrolling fetch no picture.</summary>
    public static readonly TimeSpan RestDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>"Checking..." is said only for a check that takes longer than this.</summary>
    public static readonly TimeSpan CheckingDelay = TimeSpan.FromMilliseconds(250);

    private readonly DeckLibrary _library;
    private readonly DeckHistory _history = new();
    private readonly IBuilderEngine _engine;
    private readonly TimeProvider _time;
    private readonly Func<SavedDeck, SavedDeck?, SavedDeck> _save;

    private SavedDeck? _was;
    private bool _dirty;
    private bool _saveFailed; // since the last change: not tried again by itself
    private DateTimeOffset _editedAt;
    private Picking _picking = Picking.Cards;
    private string? _replacing; // the commander of a pair being changed

    // The engine's answers for the slots, each cancelled when the player moves on.
    private Task<IReadOnlySet<string>>? _partners;
    private string? _partnersOf;
    private CancellationTokenSource? _partnersCancel;
    private Task<IReadOnlySet<string>>? _companions;
    private bool _companionsIn; // they name the sideboard's card, so their arrival is a change
    private Task<IReadOnlyDictionary<string, string>>? _notAllowedByAny; // whoever commands (banned, not legal)
    private readonly CancellationTokenSource _closed = new();
    private IReadOnlyDictionary<string, string>? _listExcept; // against the rows of the list shown

    private IReadOnlyList<string> _notAllowedFor = [];
    private Task<IReadOnlyDictionary<string, string>>? _notAllowed;
    private (string Text, IReadOnlySet<string>? Among, IReadOnlyDictionary<string, string>? Except, Picking For, CardFilter? Filter) _asked;
    private IReadOnlySet<string>? _askedPlayable; // the set Among was made from
    private IReadOnlySet<string>? _askedSlot;
    private IReadOnlySet<string>? _slotAmong; // the slot's cards that work, made once for both
    private IReadOnlyList<string> _looked = [];
    private IReadOnlyList<string> _askedReasons = [];
    private int _reasonsIn;
    // Cards to add once the engine has said they work.
    private readonly List<(string Name, Action Add)> _waiting = new();
    private Task<IReadOnlyList<string>>? _search;
    private CancellationTokenSource? _cancel;
    private string? _searchFailure;

    private DeckAnswer? _answer;
    private DateTimeOffset? _checkingSince;

    private string? _pointed;
    private DateTimeOffset _pointedAt;

    /// <param name="deck">The saved deck to change, or null for a new one.</param>
    /// <param name="seats">The players of the game it is built for.</param>
    /// <param name="save">How a deck is written; <see cref="DeckLibrary.Save"/> when null.</param>
    public DeckBuilderModel(DeckLibrary library, SavedDeck? deck, int seats, IBuilderEngine engine, TimeProvider time,
        Func<SavedDeck, SavedDeck?, SavedDeck>? save = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(time);
        _library = library;
        _engine = engine;
        _time = time;
        _save = save ?? library.Save;
        _was = deck;
        Deck = deck ?? new SavedDeck("", "", MatchFormat.Commander.Id, [], [], []);
        Seats = seats;
        if (deck != null) Ask();
    }

    public SavedDeck Deck { get; private set; }

    public int Seats { get; }

    /// <summary>Changes when anything but the list of results changes.</summary>
    public int Version { get; private set; }

    public int ResultsVersion { get; private set; }

    /// <summary>Changes when the results answer another question. While it stays, a new list is the
    /// old one without the cards a check took out, and the player keeps their place in it.</summary>
    public int ResultsQuestion { get; private set; }

    public string Query { get; private set; } = "";

    private CardFilter _filter = new();
    private bool _worksOnly = true, _allowedOnly = true;

    public CardFilter Filter { get => _filter; set => Narrow(ref _filter, value); }

    /// <summary>List only the cards that work in the game; otherwise the others too, marked.</summary>
    public bool WorksOnly { get => _worksOnly; set => Narrow(ref _worksOnly, value); }

    /// <summary>List only the cards this commander's deck may hold.</summary>
    public bool AllowedOnly { get => _allowedOnly; set => Narrow(ref _allowedOnly, value); }

    /// <summary>Why the last card asked for did not go in; null after one that did.</summary>
    public string? Refusal { get; private set; }

    public void ClearFilters() => Filter = new CardFilter();

    private void Narrow<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        _pointed = null;
        Refusal = null;
        Version++;
    }

    public IReadOnlyList<string> Results { get; private set; } = [];

    public ResultsState ResultsState { get; private set; } = ResultsState.Loading;

    public string? ResultsFailure { get; private set; }

    /// <summary>Not every offered card is checked as a game builds it yet.</summary>
    public bool Confirming { get; private set; }

    /// <summary>A search is on its way.</summary>
    public bool Searching => _search != null;

    /// <summary>Why the last write failed; null when it did not.</summary>
    public string? SaveError { get; private set; }

    /// <summary>There are changes no file holds.</summary>
    public bool Unsaved => _dirty;

    /// <summary>The deck has a file.</summary>
    public bool HasFile => _was != null;

    /// <summary>Something the player should know of the saving.</summary>
    public string? Notice { get; private set; }

    /// <summary>A card is pointed at and will be shown large when the rest is long enough.</summary>
    public bool Resting => _pointed != null && _pointed != Previewed;

    /// <summary>The card shown large, or null before any was rested on.</summary>
    public string? Previewed { get; private set; }

    public Picking Picking => Deck.Commanders.Count == 0 ? Picking.Commander : _picking;

    public bool ChoosingCommander => Picking == Picking.Commander;

    /// <summary>A card is being chosen for a slot and the choice can be given up.</summary>
    public bool CanCancelPick => Picking != Picking.Cards && Deck.Commanders.Count > 0;

    /// <summary>The commander a second one is chosen for; null when none is.</summary>
    public string? PartnerFor => Picking == Picking.SecondCommander
        ? Deck.Commanders.FirstOrDefault(c => !Same(c, _replacing)) : null;

    /// <summary>The engine takes a card that works beside the one commander.</summary>
    public bool CanAddSecond { get; private set; }

    /// <summary>The companion slot is empty and the engine takes a card that works there.</summary>
    public bool CanAddCompanion { get; private set; }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The index, once built.</summary>
    public CardBrowser? Cards => _engine.Cards.IsCompletedSuccessfully ? _engine.Cards.Result : null;

    public int CardCount => Deck.Main.Sum(l => l.Count);

    /// <summary>"94 / 100": the cards of the deck, of as many as the engine's rules take.</summary>
    public string CountText => $"{CardCount} / {MatchFormat.Commander.DeckSize}";

    public BuilderVerdict Verdict { get; private set; } = new(VerdictState.None, "", []);

    public int Copies(string name) => DeckEdit.Copies(Deck, name);

    public void Search(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _pointed = null; // typing is not resting on a card
        Say(null);
        Query = text;
    }

    /// <summary>One more of the card. A card that does not work in the game is not added.</summary>
    public void Add(string name) => IfItWorks(name, () => Change(DeckEdit.Add(Deck, name)));

    public void RemoveOne(string name) => Change(DeckEdit.RemoveOne(Deck, name));

    /// <summary>False when the count is more than now of a card that does not work.</summary>
    public bool SetCount(string name, int count)
    {
        if (count <= Copies(name))
        {
            Change(DeckEdit.SetCount(Deck, name, count));
            return true;
        }
        return IfItWorks(name, () => Change(DeckEdit.SetCount(Deck, name, count)));
    }

    public void RemoveFromSideboard(string name) => Change(DeckEdit.RemoveOneFromSideboard(Deck, name));

    /// <summary>Add a pasted list's cards to the deck, in one step of undo: the counts add up, the
    /// sideboard's to the sideboard, and the commander stays as it is. Refused and unknown cards go
    /// in too, to be fixed. Returns the cards a deck has no room for, which did not.</summary>
    public IReadOnlyList<DeckListLine> ImportCards(DeckImportResult read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var (next, left) = DeckEdit.AddList(Deck, read.Main, read.Sideboard);
        // A deck with cards needs a name to have a file.
        if (!ReferenceEquals(next, Deck) && next.Name.Length == 0) next = next with { Name = read.Name };
        Change(next);
        return left;
    }

    /// <summary>Take every card of a group to fix out of the deck, in one step of undo.</summary>
    public void RemoveCards(DeckSection group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var next = DeckEdit.Remove(Deck, group.Rows.Where(r => !r.Sideboard).Select(r => r.Name).ToList(),
            group.Rows.Where(r => r.Sideboard).Select(r => r.Name).ToList());
        if (ReferenceEquals(next, Deck)) return;
        var lost = Deck.Commanders.Except(next.Commanders, StringComparer.OrdinalIgnoreCase).ToList();
        if (lost.Count > 0) Reset();
        Change(next);
        Notice = lost.Count > 0 ? BuilderCopy.CommanderRemoved(string.Join(" and ", lost)) : null;
    }

    /// <summary>Search for a card to take this one's place: its types and mana value, among the
    /// cards that work and fit. False for a card nothing is known of.</summary>
    public bool FindReplacement(string name)
    {
        // While a slot is filled the list holds its cards only.
        if (Picking != Picking.Cards || Find(name) is not { } card)
        {
            Say(ChoosingCommander ? BuilderCopy.ChooseCommanderFirst
                : Picking != Picking.Cards ? BuilderCopy.FinishChoosingFirst : BuilderCopy.NothingToSearchBy(name));
            return false;
        }
        Query = "";
        _worksOnly = _allowedOnly = true;
        _filter = new CardFilter(card.Types, ManaValues: 1 << Math.Clamp(card.ManaValue, 0, CardFilter.ManaValueBuckets - 1));
        _pointed = null;
        Refusal = null;
        Version++;
        return true;
    }

    // By the pool's own name too: a deck file may hold a name the card went by.
    private IndexedCard? Find(string name) => Cards is { } cards ? cards.Find(name) ?? cards.Find(DeckImport.PoolName(name)) : null;

    /// <summary>False when the card does not work, so nothing changed.</summary>
    public bool ChooseCommander(string name) => IfItWorks(name, () => Command(name));

    private void Command(string name)
    {
        Reset();
        var next = DeckEdit.SetCommander(Deck, name);
        if (next.Name.Length == 0) next = next with { Name = DeckName.ForCommander(name) };
        Change(next);
        Version++;
    }

    /// <summary>False when the card does not work, so nothing changed.</summary>
    public bool ChooseSecondCommander(string name)
    {
        var replacing = _replacing;
        return IfItWorks(name, () =>
        {
            Reset();
            Change(DeckEdit.SetSecondCommander(Deck, name, replacing));
            Version++;
        });
    }

    /// <summary>False when the card does not work, so nothing changed.</summary>
    public bool ChooseCompanion(string name) => IfItWorks(name, () =>
    {
        Reset();
        Change(DeckEdit.SetCompanion(Deck, name));
        Version++;
    });

    /// <summary>Choose again. With a pair, <paramref name="card"/> is the one to change, and the
    /// cards offered are those that go with the other.</summary>
    public void ChangeCommander(string? card = null)
    {
        if (card != null && Deck.Commanders.Count == 2) Pick(Picking.SecondCommander, card);
        else Pick(Picking.Commander);
    }

    public void AddSecondCommander()
    {
        if (Deck.Commanders.Count == 1) Pick(Picking.SecondCommander);
    }

    public void ChooseACompanion()
    {
        if (Deck.Commanders.Count > 0) Pick(Picking.Companion);
    }

    public void CancelPick()
    {
        if (!CanCancelPick) return;
        Reset();
        Version++;
    }

    private void Pick(Picking what, string? replacing = null)
    {
        (_picking, _replacing, Query, _pointed) = (what, replacing, "", null);
        Version++;
    }

    private void Reset() => (_picking, _replacing, Query) = (Picking.Cards, null, "");

    public bool CanUndo => _history.CanUndo;

    public bool CanRedo => _history.CanRedo;

    /// <summary>The deck as it was before the last change; saved like any other change.</summary>
    public void Undo() => Restore(_history.Undo(Deck));

    public void Redo() => Restore(_history.Redo(Deck));

    /// <summary>False when the name is empty or the same.</summary>
    public bool Rename(string name)
    {
        var clean = DeckName.Clean(name);
        if (clean.Length == 0 || clean == Deck.Name) return false;
        Change(Deck with { Name = clean });
        Notice = null; // it names the deck as it was
        return true;
    }

    /// <summary>A deck can be copied once it has something to save.</summary>
    public bool CanDuplicate => _was != null || Deck.Main.Count > 0;

    /// <summary>Write the deck, then go on with a copy of it in a file of its own. False when
    /// either could not be written.</summary>
    public bool Duplicate()
    {
        if (!Flush() || _was == null) return false;
        try
        {
            Deck = _was = _library.Duplicate(Deck);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = BuilderCopy.NotDuplicated(ex.Message);
            Version++;
            return false;
        }
        _history.Forget();
        _waiting.Clear();
        (_picking, _replacing) = (Picking.Cards, null);
        Refusal = null; // it would hide what is said of the copy
        Notice = BuilderCopy.Duplicated(Deck.Name);
        Ask();
        Version++;
        return true;
    }

    /// <summary>The deck as text to paste elsewhere.</summary>
    public string AsText => DeckListWriter.Write(Deck);

    // The cards, commanders and name of an earlier step; the file stays the one being edited.
    private void Restore(SavedDeck? step)
    {
        if (step == null) return;
        // A card still on its way in belongs to what is being taken back.
        _waiting.Clear();
        var chose = Picking;
        (_picking, _replacing) = (Picking.Cards, null);
        // A deck with a file keeps a name: there is no file without one.
        Put(step with { Id = Deck.Id, Name = step.Name.Length == 0 && HasFile ? Deck.Name : step.Name });
        if (Picking != chose) Query = "";
    }

    /// <summary>Why the card does not work in the game, in the engine's words; null when it works
    /// or the engine has not said.</summary>
    public string? NotWorking(string name) => Judged(name).Why;

    /// <summary>What a row of the card list says against the card, or null.</summary>
    public string? RowProblem(string name) => NotWorking(name)
        ?? _listExcept?.GetValueOrDefault(name);

    /// <summary>The cards on screen: the engine is asked why those that do not work do not.</summary>
    public void Look(IReadOnlyList<string> names) => _looked = names;

    // Known is false while the engine has yet to say.
    private (bool Known, string? Why) Judged(string name)
    {
        if (_engine.TryReason(name, Seats, out var why)) return (true, why);
        var playable = _engine.Playable(Seats);
        if (playable == null) return (false, null);
        // Left out by the card check, and the words are on their way.
        if (!playable.Names.Contains(name)) return (false, BuilderCopy.NotPlayableYet);
        return (playable.Confirmed, null);
    }

    private bool IfItWorks(string name, Action add)
    {
        var (known, why) = Judged(name);
        if (why != null)
        {
            Say(BuilderCopy.CannotAdd(name, why));
            return false;
        }
        Say(null);
        if (known) add();
        else _waiting.Add((name, add));
        return true;
    }

    private void Say(string? refusal)
    {
        if (refusal == Refusal) return;
        Refusal = refusal;
        Version++;
    }

    // Ask about the deck's cards and the ones on screen, and take up what has arrived.
    private void TickReasons()
    {
        var names = Deck.Main.Concat(Deck.Sideboard).Select(l => l.Name).Concat(_looked)
            .Concat(_waiting.Select(w => w.Name)).Distinct(StringComparer.Ordinal).ToList();
        var missing = names.Where(n => !_engine.TryReason(n, Seats, out _)).ToList();
        if (!missing.SequenceEqual(_askedReasons))
        {
            _askedReasons = missing;
            if (missing.Count > 0) _engine.AskReasons(missing, Seats);
        }
        var answered = names.Count - missing.Count;
        if (answered != _reasonsIn)
        {
            _reasonsIn = answered;
            Version++;
        }
        foreach (var waiting in _waiting.ToList())
        {
            var (known, why) = Judged(waiting.Name);
            if (why == null && !known) continue;
            _waiting.Remove(waiting);
            if (why != null) Say(BuilderCopy.CannotAdd(waiting.Name, why));
            else waiting.Add();
        }
    }

    public DeckStats Stats
    {
        get
        {
            // The filters' mana values, so the last bar and the last button say the same.
            var curve = new int[CardFilter.ManaValueBuckets];
            var colours = new int[5];
            int lands = 0, creatures = 0, others = 0;
            foreach (var line in Deck.Main)
            {
                var card = Cards?.Find(line.Name);
                switch (Kind(card))
                {
                    case "Lands": lands += line.Count; continue;
                    case "Creatures": creatures += line.Count; break;
                    default: others += line.Count; break;
                }
                if (card == null) continue;
                curve[Math.Clamp(card.ManaValue, 0, curve.Length - 1)] += line.Count;
                foreach (var colour in card.ColorIdentity) colours["WUBRG".IndexOf(colour)] += line.Count;
            }
            return new DeckStats(curve, "WUBRG".Select((c, i) => (c, colours[i])).Where(c => c.Item2 > 0).ToList(),
                lands, creatures, others);
        }
    }

    /// <summary>The pointer or the keyboard is on this card; null when on none.</summary>
    public void Point(string? name)
    {
        if (name == _pointed) return;
        _pointed = name;
        _pointedAt = _time.GetUtcNow();
    }

    /// <summary>Try again what failed: the write, the check of the cards, the check of the deck.</summary>
    public void Retry()
    {
        if (SaveError != null) Save();
        if (ResultsFailure != null)
        {
            if (_searchFailure != null) (_searchFailure, _asked) = (null, default);
            else if (_notAllowed is { IsFaulted: true }) _notAllowed = null;
            else if (_notAllowedByAny is { IsFaulted: true }) _notAllowedByAny = null;
            else if (_partners is { IsFaulted: true }) (_partners, _partnersOf) = (null, null);
            else if (_companions is { IsFaulted: true }) _companions = null;
            else _engine.Retry(Seats);
            ResultsFailure = null;
        }
        if (Verdict.State == VerdictState.Failed) Ask();
        Version++;
    }

    /// <summary>Write now what has not been written. False when something is left to lose.</summary>
    public bool Flush()
    {
        if (_dirty) Save();
        return !_dirty;
    }

    public void Tick()
    {
        var now = _time.GetUtcNow();
        if (_dirty && !_saveFailed && now - _editedAt >= SaveDelay) Save();
        if (Resting && now - _pointedAt >= RestDelay)
        {
            Previewed = _pointed;
            Version++;
        }
        TickReasons();
        TickSearch();
        TickVerdict(now);
    }

    public void Dispose()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
        _partnersCancel?.Cancel();
        _closed.Cancel();
    }

    private void Change(SavedDeck next)
    {
        if (ReferenceEquals(next, Deck)) return;
        _history.Changed(Deck);
        Put(next);
    }

    private void Put(SavedDeck next)
    {
        Deck = next;
        // The commander being changed, or the one it was to go with, is gone.
        if (_picking == Picking.SecondCommander && (_replacing != null
                ? !Deck.Commanders.Contains(_replacing, StringComparer.OrdinalIgnoreCase) : Deck.Commanders.Count != 1))
            Reset();
        Refusal = null;
        _editedAt = _time.GetUtcNow();
        _dirty = true;
        _saveFailed = false;
        Ask();
        Version++;
    }

    private void Ask()
    {
        _engine.Ask(Deck, Seats);
        _checkingSince = null;
    }

    private void Save()
    {
        // A new deck gets its file with its commander. One that had a commander and lost it before
        // it could be written holds cards, and they are not dropped.
        if (_was == null && Deck.Main.Count == 0)
        {
            _dirty = false;
            // Nothing is left to write, so a write that failed before is not said any more.
            if (SaveError != null) Version++;
            SaveError = null;
            return;
        }
        try
        {
            var saved = _save(Deck, _was);
            if (_was != null && saved.Id != _was.Id) Notice = BuilderCopy.KeptAs(saved.Name);
            // A name the file gave (another run's, or numbered) stands through undo too.
            if (saved.Name != Deck.Name) _history.Renamed(Deck.Name, saved.Name);
            // The same cards: the check of them still stands.
            Deck = saved;
            _was = saved;
            _dirty = false;
            _saveFailed = false;
            SaveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _saveFailed = true;
            SaveError = ex.Message;
        }
        Version++;
    }

    private void TickSearch()
    {
        var cards = _engine.Cards;
        var playable = _engine.Playable(Seats);
        var picking = Picking;
        var commanders = picking == Picking.Commander ? [] : Deck.Commanders;
        if (_notAllowed == null || !commanders.SequenceEqual(_notAllowedFor))
        {
            _notAllowedFor = commanders;
            _notAllowed = _engine.NotAllowedWith(commanders);
            Version++;
        }
        _notAllowedByAny ??= _engine.NotAllowedWith([]);
        TickSlots(picking, playable);
        // A second commander is not held to the first one's colours: the two count together.
        var listExcept = picking == Picking.SecondCommander ? _notAllowedByAny! : _notAllowed;
        var slot = picking switch { Picking.SecondCommander => _partners, Picking.Companion => _companions, _ => null };

        var failure = cards.IsFaulted ? cards.Exception!.GetBaseException().Message
            : _notAllowed.IsFaulted ? _notAllowed.Exception!.GetBaseException().Message
            : listExcept.IsFaulted ? listExcept.Exception!.GetBaseException().Message
            : _partners is { IsFaulted: true } p ? p.Exception!.GetBaseException().Message
            : _companions is { IsFaulted: true } c ? c.Exception!.GetBaseException().Message
            : playable?.Failed ?? _searchFailure;
        if (failure != ResultsFailure)
        {
            ResultsFailure = failure;
            Version++;
        }
        var confirming = playable is { Confirmed: false, Failed: null };
        if (confirming != Confirming)
        {
            Confirming = confirming;
            Version++;
        }

        var slotReady = picking is Picking.Cards or Picking.Commander || slot is { IsCompletedSuccessfully: true };
        if (!cards.IsCompletedSuccessfully || playable == null || !listExcept.IsCompletedSuccessfully || !slotReady
            || (failure != null && playable.Names.Count == 0))
        {
            Show(failure != null ? ResultsState.Failed : ResultsState.Loading, []);
            _cancel?.Cancel();
            _search = null;
            _asked = default;
            _listExcept = null;
            return;
        }

        _listExcept = listExcept.Result;
        IReadOnlySet<string>? among = WorksOnly ? playable.Names : null;
        if (slot != null)
        {
            if (!ReferenceEquals(_askedSlot, slot.Result) || !ReferenceEquals(_askedPlayable, among) || _slotAmong == null)
            {
                (_askedSlot, _askedPlayable) = (slot.Result, among);
                _slotAmong = among == null ? slot.Result : slot.Result.Where(among.Contains).ToHashSet(StringComparer.Ordinal);
            }
            among = _slotAmong;
        }
        var asked = (Query, among, AllowedOnly ? listExcept.Result : null, picking, Filter.Any ? Filter : null);
        if (asked != _asked)
        {
            // The list of another question must not stay under this one.
            if (asked.picking != _asked.For) Show(ResultsState.Loading, []);
            // Fewer cards from the same check are the same question; a switch or a filter is not.
            if (asked.Query != _asked.Text || asked.picking != _asked.For || asked.Item5 != _asked.Filter
                || (asked.Item3 != _asked.Except) || ((asked.among == null) != (_asked.Among == null))) ResultsQuestion++;
            _searchFailure = null;
            _asked = asked;
            _cancel?.Cancel();
            _cancel?.Dispose();
            _cancel = new CancellationTokenSource();
            var (browser, token) = (cards.Result, _cancel.Token);
            var query = new CardQuery(asked.Query, asked.among, asked.Item3, asked.picking == Picking.Commander, asked.Item5);
            _search = Task.Run(() => browser.Search(query, token), token);
        }
        if (_search is { IsCompleted: true } done)
        {
            _search = null;
            if (done.IsCompletedSuccessfully) Show(ResultsState.Ready, done.Result);
            else if (done.IsFaulted)
            {
                _searchFailure = done.Exception.GetBaseException().Message;
                Show(ResultsState.Failed, []);
            }
        }
    }

    // Ask what may fill the slots, and say whether there is anything to offer.
    private void TickSlots(Picking picking, PlayableCards? playable)
    {
        var anchor = picking == Picking.SecondCommander ? PartnerFor
            : picking == Picking.Cards && Deck.Commanders is [var only] ? only : null;
        if (!Same(anchor, _partnersOf) || _partners is { IsCanceled: true })
        {
            _partnersCancel?.Cancel();
            _partnersCancel?.Dispose();
            _partnersCancel = anchor == null ? null : new CancellationTokenSource();
            _partnersOf = anchor;
            _partners = anchor == null ? null : _engine.PartnersOf(anchor, _partnersCancel!.Token);
            Version++;
        }
        if (Deck.Commanders.Count > 0 && (_companions == null || _companions.IsCanceled))
            _companions = _engine.Companions(_closed.Token);
        if (!_companionsIn && _companions is { IsCompletedSuccessfully: true })
        {
            _companionsIn = true;
            Version++;
        }

        var second = picking == Picking.Cards && Deck.Commanders.Count == 1 && Offers(_partners, _notAllowedByAny, playable);
        var companion = picking == Picking.Cards && Deck.Commanders.Count > 0 && Deck.Sideboard.Count == 0
            && Offers(_companions, _notAllowed, playable);
        if (second == CanAddSecond && companion == CanAddCompanion) return;
        (CanAddSecond, CanAddCompanion) = (second, companion);
        Version++;
    }

    // A card of the slot that works and that the deck may hold.
    private static bool Offers(Task<IReadOnlySet<string>>? slot, Task<IReadOnlyDictionary<string, string>>? not, PlayableCards? playable) =>
        slot is { IsCompletedSuccessfully: true } && not is { IsCompletedSuccessfully: true } && playable != null
        && slot.Result.Any(n => playable.Names.Contains(n) && !not.Result.ContainsKey(n));

    private void Show(ResultsState state, IReadOnlyList<string> results)
    {
        if (state == ResultsState && results.SequenceEqual(Results)) return;
        ResultsState = state;
        Results = results;
        ResultsVersion++;
    }

    private void TickVerdict(DateTimeOffset now)
    {
        var latest = _engine.Answer;
        if (latest != _answer)
        {
            _answer = latest;
            Version++;
        }
        var current = latest != null && latest.Seats == Seats && ReferenceEquals(latest.Deck.Main, Deck.Main)
            && ReferenceEquals(latest.Deck.Commanders, Deck.Commanders) && ReferenceEquals(latest.Deck.Sideboard, Deck.Sideboard);
        BuilderVerdict verdict;
        if (current)
        {
            _checkingSince = null;
            verdict = Of(latest!);
        }
        else if (_engine.Checking && now - (_checkingSince ??= now) >= CheckingDelay)
            verdict = new BuilderVerdict(VerdictState.Checking, BuilderCopy.CheckingVerdict, Verdict.Reasons);
        else verdict = Verdict;
        if (verdict.State == Verdict.State && verdict.Headline == Verdict.Headline && verdict.Reasons.SequenceEqual(Verdict.Reasons)) return;
        Verdict = verdict;
        Version++;
    }

    private BuilderVerdict Of(DeckAnswer answer)
    {
        if (answer.Result is not { } result)
            return new BuilderVerdict(VerdictState.Failed, BuilderCopy.CheckFailed, [answer.Failure ?? ""]);
        if (result.Deck != null) return new BuilderVerdict(VerdictState.Ready, BuilderCopy.Ready(Seats), []);
        var reasons = result.Illegalities.Concat(result.Refused.Select(r => $"{r.Copies} {r.Name}: {r.Why}")).ToList();
        return new BuilderVerdict(VerdictState.NotReady, BuilderCopy.NotReady, reasons);
    }

    /// <summary>The deck as the column lists it: the commander, then creatures, spells and lands,
    /// each by mana value and name; a sideboard when the file holds one.</summary>
    public IReadOnlyList<DeckSection> Sections
    {
        get
        {
            var cards = Cards;
            var notAllowed = _notAllowed is { IsCompletedSuccessfully: true } done && !ChoosingCommander ? done.Result : null;
            var refused = _answer?.Result?.Refused.ToDictionary(r => r.Name, r => r.Why, StringComparer.OrdinalIgnoreCase);
            var unknown = _answer?.Result?.Unknown.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            DeckRow Row(DeckListLine l, bool commander = false, bool side = false) => new(l.Name, l.Count, Find(l.Name),
                unknown?.Contains(l.Name) == true ? BuilderCopy.UnknownCard
                : NotWorking(l.Name) ?? refused?.GetValueOrDefault(l.Name) ?? notAllowed?.GetValueOrDefault(l.Name), commander, side);
            bool Commands(DeckListLine l) => Deck.Commanders.Contains(l.Name, StringComparer.OrdinalIgnoreCase);

            var commanders = Deck.Main.Where(Commands).Select(l => Row(l, commander: true)).ToList();
            var others = Deck.Main.Where(l => !Commands(l)).Select(l => Row(l)).ToList();
            var outside = Deck.Sideboard.Select(l => Row(l, side: true)).ToList();
            // The cards to fix come first, and are listed nowhere else.
            var sections = DeckFixes.From(commanders.Concat(others).Concat(outside)).ToList();
            var main = others.Where(r => r.Problem == null).ToList();
            void Section(string title, IEnumerable<DeckRow> rows)
            {
                var list = rows.ToList();
                if (list.Count > 0) sections.Add(new DeckSection(title, list.Sum(r => r.Count), list));
            }
            IEnumerable<DeckRow> Of(string kind) => main.Where(r => Kind(r.Card) == kind)
                .OrderBy(r => r.Card?.ManaValue ?? 0).ThenBy(r => r.Name, StringComparer.Ordinal);

            Section("Commander", commanders.Where(r => r.Problem == null));
            foreach (var kind in new[] { "Creatures", "Spells", "Lands", "Cards" }) Section(kind, Of(kind));
            Section(IsCompanion(Deck.Sideboard) ? BuilderCopy.Companion : "Sideboard", outside.Where(r => r.Problem == null));
            return sections;
        }
    }

    // The one card outside the deck, when the engine takes it as a companion.
    private bool IsCompanion(IReadOnlyList<DeckListLine> outside) =>
        outside is [{ Count: 1 } only] && _companions is { IsCompletedSuccessfully: true } done && done.Result.Contains(only.Name);

    // A card's section, from its type line's first face; "Cards" until the index knows it.
    private static string Kind(IndexedCard? card) => card == null ? "Cards"
        : card.TypeLine.Contains("Land", StringComparison.Ordinal) ? "Lands"
        : card.TypeLine.Contains("Creature", StringComparison.Ordinal) ? "Creatures"
        : "Spells";
}
