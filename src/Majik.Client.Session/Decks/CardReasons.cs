namespace Majik.Client.Session.Decks;

/// <summary>
/// Why a card does not work at a table of some seats, asked of the engine's deck check only for
/// the cards on screen (about 1 ms a card) on a thread below normal priority. Answers are kept for
/// the process. A new question replaces the cards not yet asked about, so scrolling fast leaves
/// nothing to work through.
/// </summary>
public sealed class CardReasons
{
    // Small, so that a newer question is taken up almost at once.
    private const int Chunk = 8;

    private static readonly Lazy<CardReasons> Process = new(() => new CardReasons(DeckSupport.Unsupported));

    public static CardReasons Shared => Process.Value;

    private readonly Func<IReadOnlyList<string>, int, IReadOnlyList<UnsupportedCard>> _refused;
    private readonly object _gate = new();
    private readonly Dictionary<(string Name, int Seats), string?> _known = new();
    private List<(string Name, int Seats)> _waiting = [];
    private bool _working;

    /// <param name="refused">What a game of that many seats refuses of these names
    /// (<see cref="DeckSupport.Unsupported"/>).</param>
    internal CardReasons(Func<IReadOnlyList<string>, int, IReadOnlyList<UnsupportedCard>> refused) => _refused = refused;

    /// <summary>Whether the engine has answered for the card; <paramref name="why"/> is what it is
    /// missing, in the engine's words, null for a card that works.</summary>
    public bool TryGet(string name, int seats, out string? why)
    {
        lock (_gate) return _known.TryGetValue((name, seats), out why);
    }

    /// <summary>Ask about these cards, in place of any still waiting. Never waits.</summary>
    public void Ask(IReadOnlyList<string> names, int seats)
    {
        ArgumentNullException.ThrowIfNull(names);
        lock (_gate)
        {
            _waiting = names.Select(n => (n, seats)).Where(k => !_known.ContainsKey(k)).Distinct().ToList();
            if (_working || _waiting.Count == 0) return;
            _working = true;
        }
        new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "deck builder reasons" }.Start();
    }

    private void Work()
    {
        while (true)
        {
            List<string> names;
            int seats;
            lock (_gate)
            {
                _waiting.RemoveAll(k => _known.ContainsKey(k));
                if (_waiting.Count == 0)
                {
                    _working = false;
                    return;
                }
                seats = _waiting[0].Seats;
                names = _waiting.Take(Chunk).Select(k => k.Name).ToList();
            }
            Dictionary<string, string> why;
            try
            {
                why = _refused(names, seats).ToDictionary(r => r.Name, r => r.Why, StringComparer.Ordinal);
            }
            // A card that could not be checked is not taken for one that works.
            catch (Exception ex)
            {
                why = names.ToDictionary(n => n, _ => $"This card could not be checked: {ex.Message}", StringComparer.Ordinal);
            }
            lock (_gate)
                foreach (var name in names) _known[(name, seats)] = why.GetValueOrDefault(name);
        }
    }
}
