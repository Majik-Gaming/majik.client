using System.Collections.Concurrent;

namespace Majik.Client.Session.Decks;

/// <summary>The engine's checks of saved decks, asked once for each deck, format and seat count
/// and run off the caller's thread, one at a time.</summary>
public sealed class SavedDeckChecks
{
    private readonly ConcurrentDictionary<(SavedDeck Deck, string Format, int Seats), Task<DeckImportResult>> _checks = new();
    private readonly object _oneAtATime = new();

    /// <summary>Debug (gallery): what a scripted screen shows instead of the engine's answer. Null =
    /// the engine's.</summary>
    public Func<SavedDeck, DeckImportResult>? Scripted { get; set; }

    public Task<DeckImportResult> Of(SavedDeck deck, MatchFormat format, int seats)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(format);
        var scripted = Scripted;
        if (scripted != null) return Task.FromResult(scripted(deck));
        return _checks.GetOrAdd((deck, format.Id, seats), _ => Task.Run(() =>
        {
            lock (_oneAtATime) return DeckImport.Check(deck, format, seats);
        }));
    }
}
