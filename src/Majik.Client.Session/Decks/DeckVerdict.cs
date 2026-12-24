namespace Majik.Client.Session.Decks;

/// <summary>What the engine said of one version of the deck being built.</summary>
/// <param name="Deck">The deck value that was checked.</param>
/// <param name="Result">The check's answer; null when it failed.</param>
/// <param name="Failure">Why there is no answer.</param>
public sealed record DeckAnswer(SavedDeck Deck, int Seats, DeckImportResult? Result, string? Failure);

/// <summary>
/// The check of the deck being built (<see cref="DeckImport.Check(SavedDeck, MatchFormat, int, IReadOnlyList{string}?)"/>),
/// run off the caller's thread. One check runs and at most one waits, the newest; an answer for a
/// deck that has been asked about anew since is dropped. The screen polls
/// <see cref="Latest"/> and <see cref="Checking"/>.
/// </summary>
public sealed class DeckVerdict
{
    private sealed record Question(SavedDeck Deck, MatchFormat Format, int Seats);

    private readonly object _gate = new();
    private readonly Func<SavedDeck, MatchFormat, int, DeckImportResult> _check;
    private Question? _newest;
    private Question? _waiting;
    private bool _running;
    private DeckAnswer? _latest;
    private Task _worker = Task.CompletedTask;

    public DeckVerdict() : this((deck, format, seats) => DeckImport.Check(deck, format, seats)) { }

    internal DeckVerdict(Func<SavedDeck, MatchFormat, int, DeckImportResult> check) => _check = check;

    /// <summary>The last answer published: the screen keeps showing it until the next one.</summary>
    public DeckAnswer? Latest { get { lock (_gate) return _latest; } }

    /// <summary>A newer answer than <see cref="Latest"/> is on the way.</summary>
    public bool Checking { get { lock (_gate) return _running; } }

    /// <summary>Completes when nothing runs or waits.</summary>
    internal Task Idle { get { lock (_gate) return _worker; } }

    /// <summary>Ask about this deck. The same question again is not asked twice, unless its check
    /// failed.</summary>
    public void Ask(SavedDeck deck, MatchFormat format, int seats)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(format);
        lock (_gate)
        {
            var question = new Question(deck, format, seats);
            if (question == _newest && (_running || _latest?.Failure == null)) return;
            _newest = _waiting = question;
            if (_running) return;
            _running = true;
            _worker = Task.Run(Work);
        }
    }

    private void Work()
    {
        while (true)
        {
            Question question;
            lock (_gate)
            {
                if (_waiting == null)
                {
                    _running = false;
                    return;
                }
                (question, _waiting) = (_waiting, null);
            }

            DeckImportResult? result = null;
            string? failure = null;
            try { result = _check(question.Deck, question.Format, question.Seats); }
            // Said on the screen: a faulted worker would leave the builder checking for ever.
            catch (Exception ex) { failure = ex.Message; }

            lock (_gate)
            {
                if (_waiting == null) _latest = new DeckAnswer(question.Deck, question.Seats, result, failure);
            }
        }
    }
}
