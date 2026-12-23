namespace Majik.Client.Session.Decks;

/// <summary>The engine's checks of saved decks, asked once for each deck, format and seat count
/// and run off the caller's thread, one after another. One that failed is asked again the next
/// time.</summary>
public sealed class SavedDeckChecks
{
    private readonly Dictionary<(SavedDeck Deck, string Format, int Seats), Task<DeckImportResult>> _checks = new();
    private readonly object _gate = new();
    private readonly Func<SavedDeck, MatchFormat, int, DeckImportResult> _check;
    private Task _last = Task.CompletedTask;

    public SavedDeckChecks() : this((deck, format, seats) => DeckImport.Check(deck, format, seats)) { }

    internal SavedDeckChecks(Func<SavedDeck, MatchFormat, int, DeckImportResult> check) => _check = check;

    /// <summary>Debug (gallery): what a scripted screen shows instead of the engine's answer. Null =
    /// the engine's.</summary>
    public Func<SavedDeck, DeckImportResult>? Scripted { get; set; }

    public Task<DeckImportResult> Of(SavedDeck deck, MatchFormat format, int seats)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(format);
        var scripted = Scripted;
        if (scripted != null) return Task.FromResult(scripted(deck));
        lock (_gate)
        {
            var key = (deck, format.Id, seats);
            if (_checks.TryGetValue(key, out var known) && !known.IsFaulted) return known;
            // Each waits for the one before without holding a thread: there may be many decks.
            var check = _last.ContinueWith(_ => _check(deck, format, seats), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            _last = check;
            return _checks[key] = check;
        }
    }
}
