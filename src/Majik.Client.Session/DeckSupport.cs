using System.Collections.Concurrent;
using Majik.Core.Api;

namespace Majik.Client.Session;

/// <summary>A card of a deck that a game would refuse to cast or play (#52).</summary>
/// <param name="Why">What is missing, in the engine's plain words ("Dash is not supported yet.").</param>
public sealed record UnsupportedCard(string Name, string Why);

/// <summary>
/// Which cards of a deck list the engine refuses, before a game starts (#52; feeds deck select and
/// the deck import flow, #185). The verdict is the engine's own deck check
/// (<see cref="CardPlayability.RefusedIn"/>, the cards built as a game builds them), so it is the
/// one a game gives; the client judges no card. Verdicts are kept per name for the process: the
/// card pool does not change while it runs.
/// </summary>
public static class DeckSupport
{
    // (Name, seats) → what is missing; null for a card a game accepts.
    private static readonly ConcurrentDictionary<(string Name, int Seats), string?> Verdicts = new();

    /// <summary>The distinct cards of <paramref name="cardNames"/> a game would refuse, by name.
    /// A name that is not in the card pool is reported too, and each card under the name the list
    /// gives it. Safe to call off the main thread.</summary>
    /// <param name="seats">The seats of the game (#4817).</param>
    public static IReadOnlyList<UnsupportedCard> Unsupported(IEnumerable<string> cardNames, int seats = 2)
    {
        ArgumentNullException.ThrowIfNull(cardNames);
        var names = cardNames.Distinct(StringComparer.Ordinal).ToList();
        var unknown = names.Where(n => !Verdicts.ContainsKey((n, seats))).ToList();
        if (unknown.Count > 0)
        {
            var refused = CardPlayability.RefusedIn(unknown, CardPool.Value, seats);
            // The engine answers under the name asked for (a reprint's name, a two-faced card's front
            // face or "Front // Back"), so any deck list finds its own lines.
            var why = refused.ToDictionary(r => r.Name, r => r.Summary, StringComparer.Ordinal);
            foreach (var name in unknown) Verdicts[(name, seats)] = why.GetValueOrDefault(name);
        }
        return names.Where(n => Verdicts[(n, seats)] != null).Select(n => new UnsupportedCard(n, Verdicts[(n, seats)]!))
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
    }
}
