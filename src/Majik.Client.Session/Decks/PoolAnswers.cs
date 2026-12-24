using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Client.Session.Decks;

/// <summary>The cards of the pool a game of some number of seats takes, as far as known. A value:
/// it never changes under its reader.</summary>
/// <param name="Confirmed">Every name has been checked as a game builds it; until then the names
/// are those no name-only rule refuses.</param>
/// <param name="Failed">Why the check stopped, when it did.</param>
public sealed record PlayableCards(IReadOnlySet<string> Names, bool Confirmed, string? Failed = null);

/// <summary>
/// The engine's answers about the whole card pool for the deck builder, kept for the process and
/// worked out below normal priority. The client judges no card and compares no colours.
/// </summary>
public sealed class PoolAnswers
{
    private const int Chunk = 200;

    private sealed class Table
    {
        public PlayableCards? Cards;
        public Task Work = Task.CompletedTask;
    }

    private static readonly Lazy<PoolAnswers> Process = new(() => new PoolAnswers(
        () => CardPool.Value.Search(null, implementedOnly: false, int.MaxValue).Select(c => c.Name).ToList(),
        name => CardImplementation.RefusalOf(name) != null,
        DeckSupport.Unsupported));

    public static PoolAnswers Shared => Process.Value;

    private static IReadOnlyList<DeckProblem> RealCheck(IReadOnlyList<DeckListEntry> main, IReadOnlyList<DeckListEntry> outside) =>
        DeckValidator.Check(main, outside, MatchFormat.Commander.Engine, CardPool.Value);

    // A card with a legendary face: the only ones asked about as a second commander.
    private static bool RealLegendary(string name) =>
        CardPool.Value.GetByName(name)?.TypeLine?.Contains("Legendary", StringComparison.Ordinal) == true;

    private readonly Func<IReadOnlyList<string>> _pool;
    private readonly Func<IReadOnlyList<string>, int, IReadOnlyList<UnsupportedCard>> _refused;
    private readonly Lazy<IReadOnlyList<string>> _named;
    private readonly object _gate = new();
    private readonly Dictionary<int, Table> _tables = new();
    private readonly Dictionary<string, Task<IReadOnlyDictionary<string, string>>> _notAllowed =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<IReadOnlySet<string>>> _partners = new(StringComparer.OrdinalIgnoreCase);
    private Task<IReadOnlySet<string>>? _companions;
    private readonly Func<IReadOnlyList<DeckListEntry>, IReadOnlyList<DeckListEntry>, IReadOnlyList<DeckProblem>> _check;
    private readonly Func<string, bool> _legendary;

    /// <param name="pool">Every card name.</param>
    /// <param name="refusedByName">What the name alone says a game refuses.</param>
    /// <param name="refusedIn">What a game of that many seats refuses of these names
    /// (<see cref="DeckSupport.Unsupported"/>, which keeps the answers).</param>
    internal PoolAnswers(Func<IReadOnlyList<string>> pool, Func<string, bool> refusedByName,
        Func<IReadOnlyList<string>, int, IReadOnlyList<UnsupportedCard>> refusedIn,
        Func<IReadOnlyList<DeckListEntry>, IReadOnlyList<DeckListEntry>, IReadOnlyList<DeckProblem>>? check = null,
        Func<string, bool>? legendary = null)
    {
        _check = check ?? RealCheck;
        _legendary = legendary ?? RealLegendary;
        _pool = pool;
        _refused = refusedIn;
        _named = new(() => _pool().Where(n => !refusedByName(n)).ToList(), LazyThreadSafetyMode.PublicationOnly);
    }

    /// <summary>The playable cards at that many seats, or null before the first answer. The first
    /// call starts the work; no call waits.</summary>
    public PlayableCards? Playable(int seats)
    {
        lock (_gate)
        {
            if (!_tables.TryGetValue(seats, out var table)) table = Start(seats);
            return table.Cards;
        }
    }

    /// <summary>Completes when every name is checked at that many seats; starts the work, again
    /// when it failed.</summary>
    public Task Confirmation(int seats)
    {
        lock (_gate)
        {
            return _tables.TryGetValue(seats, out var table) && table.Cards?.Failed == null ? table.Work : Start(seats).Work;
        }
    }

    // Under the gate.
    private Table Start(int seats)
    {
        var table = new Table();
        _tables[seats] = table;
        table.Work = Below(() =>
        {
            Confirm(table, seats);
            return true;
        });
        return table;
    }

    private void Confirm(Table table, int seats)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var named = _named.Value;
            names.UnionWith(named);
            Publish(table, new PlayableCards(new HashSet<string>(names, StringComparer.Ordinal), false));
            foreach (var chunk in named.Chunk(Chunk))
            {
                var refused = _refused(chunk, seats);
                if (refused.Count == 0) continue;
                foreach (var card in refused) names.Remove(card.Name);
                Publish(table, new PlayableCards(new HashSet<string>(names, StringComparer.Ordinal), false));
            }
            Publish(table, new PlayableCards(names, true));
        }
        // Said in the answer (the screen shows it), and asked again by Confirmation.
        catch (Exception ex)
        {
            Publish(table, new PlayableCards(names, false, ex.Message));
        }
    }

    private void Publish(Table table, PlayableCards cards)
    {
        lock (_gate) table.Cards = cards;
    }

    /// <summary>The cards a Commander deck with this commander, or this pair (CR 702.124: their
    /// colours count together), may not hold, each with the engine's reason: one deck check of the
    /// whole pool, one copy each, the commanders marked. None for no commander yet. That answer and the newest commander's are kept; one is some 25,000 messages
    /// (7 to 9 MB), too much to keep for every commander looked at.</summary>
    public Task<IReadOnlyDictionary<string, string>> NotAllowedWith(params IReadOnlyList<string> commanders)
    {
        ArgumentNullException.ThrowIfNull(commanders);
        var key = string.Join('\n', commanders);
        lock (_gate)
        {
            if (_notAllowed.TryGetValue(key, out var known) && !known.IsFaulted) return known;
            foreach (var older in _notAllowed.Keys.Where(k => k.Length > 0).ToList()) _notAllowed.Remove(older);
            return _notAllowed[key] = Below(() => NotAllowed(commanders));
        }
    }

    private IReadOnlyDictionary<string, string> NotAllowed(IReadOnlyList<string> commanders)
    {
        var deck = _pool().Select(n => new DeckListEntry(n, 1, commanders.Contains(n, StringComparer.OrdinalIgnoreCase))).ToList();
        var not = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var problem in DeckValidator.Check(deck, [], MatchFormat.Commander.Engine, CardPool.Value))
        {
            // The other kinds are about the made-up deck itself.
            if (problem.CardName is { } card && problem.Kind is DeckProblemKind.ColorIdentity or DeckProblemKind.Banned
                    or DeckProblemKind.NotLegal or DeckProblemKind.NotADeckCard)
                not.TryAdd(card, problem.Message);
        }
        return not;
    }

    /// <summary>The legendary cards the engine takes as a second commander beside this one: one deck
    /// check of the two marked cards each, and a card fits when nothing is said against the two
    /// (CR 702.124; the colours of the pair then count together, so they are not a reason here).
    /// Kept per commander. A cancelled look is forgotten and asked again.</summary>
    public Task<IReadOnlySet<string>> PartnersOf(string commander, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commander);
        lock (_gate)
        {
            if (_partners.TryGetValue(commander, out var known) && !known.IsFaulted && !known.IsCanceled) return known;
            // Of a commander the engine does not know, its check says nothing about the pair.
            return _partners[commander] = Below(() => _check([new(commander, 1, true)], [])
                .Any(p => p.Kind == DeckProblemKind.UnknownCard)
                ? new HashSet<string>()
                : Among(_legendary, name => !_check([new(commander, 1, true), new(name, 1, true)], [])
                    // InvalidEntry, TooManyCopies: the same card twice, under one name or two.
                    .Any(p => p.Kind is DeckProblemKind.Commander or DeckProblemKind.PartnerPair
                        or DeckProblemKind.InvalidEntry or DeckProblemKind.TooManyCopies), cancel), cancel);
        }
    }

    /// <summary>The cards that may be the one card outside a Commander deck: those the engine gives
    /// no <c>Sideboard</c> problem when set there (CR 702.139, 903.11a). Kept for the process.</summary>
    public Task<IReadOnlySet<string>> Companions(CancellationToken cancel = default)
    {
        lock (_gate)
        {
            if (_companions is { IsFaulted: false, IsCanceled: false } known) return known;
            return _companions = Below(() => Among(_ => true, name => !_check([], [new(name, 1)])
                .Any(p => p.Kind == DeckProblemKind.Sideboard), cancel), cancel);
        }
    }

    private IReadOnlySet<string> Among(Func<string, bool> asked, Func<string, bool> fits, CancellationToken cancel)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in _pool())
        {
            cancel.ThrowIfCancellationRequested();
            if (asked(name) && fits(name)) found.Add(name);
        }
        return found;
    }

    // A thread of its own, so that a long check holds no pool thread and yields to the game.
    private static Task<T> Below<T>(Func<T> work, CancellationToken cancel = default)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { done.SetCanceled(cancel); }
            catch (Exception ex)
            {
                done.SetException(ex);
                // Read by whoever asks; one nobody reads must not look like a fault of the game.
                _ = done.Task.Exception;
            }
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "deck builder" }.Start();
        return done.Task;
    }
}
