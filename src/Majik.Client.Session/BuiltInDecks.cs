using System.Collections.Concurrent;
using Majik.Bot.Decks;
using Majik.Bot.Decks.Commander;
using Majik.Client.Session.Decks;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;

namespace Majik.Client.Session;

/// <summary>
/// The built-in decks: the 60-card bot archetypes in <see cref="BotDeckCatalog"/> and the bot's
/// Commander decks in <see cref="BotCommanderDeckCatalog"/> (#188). A deck name is a key of one of
/// the two, and doubles as the bot archetype when the bot plays it.
/// </summary>
public static class BuiltInDecks
{
    /// <summary>The decks a game is dealt, in catalog order: the engine's
    /// <see cref="BotDeckCatalog.Archetypes"/>, only the decks a game plays in full (engine #4886).
    /// Everything that starts a game takes its deck from here.</summary>
    public static IReadOnlyList<string> Names { get; } = BotDeckCatalog.Archetypes.ToList();

    /// <summary>Every built-in deck list, in catalog order, the ones a game does not play yet
    /// included (<see cref="BotDeckCatalog.AllArchetypes"/>). For listing only (deck select shows
    /// the others greyed with the reason, #205): never deal a deck that is not in <see cref="Names"/>.</summary>
    public static IReadOnlyList<string> AllNames { get; } = BotDeckCatalog.AllArchetypes.ToList();

    /// <summary>The Commander decks a game is dealt: the engine's
    /// <see cref="BotCommanderDeckCatalog.Available"/>, legal and playable in full.</summary>
    public static IReadOnlyList<string> CommanderNames => BotCommanderDeckCatalog.Available.Select(d => d.Name).ToList();

    /// <summary>Every built-in Commander list, for listing only, as <see cref="AllNames"/> is.</summary>
    public static IReadOnlyList<string> AllCommanderNames { get; } = BotCommanderDeckCatalog.All.Select(d => d.Name).ToList();

    private static BotCommanderDeck? CommanderDeck(string deckName) =>
        BotCommanderDeckCatalog.All.FirstOrDefault(d => d.Name == deckName);

    private const string BotPrefix = "Bot — ";

    /// <summary>The name the engine gives a bot seat playing the deck ("Bot — Burn").</summary>
    public static string BotName(string deckName) =>
        CommanderDeck(deckName)?.DisplayName ?? BotDeckCatalog.DisplayName(deckName);

    /// <summary>The deck's name for people ("Boros Energy" for <c>BorosEnergy</c>).</summary>
    public static string Label(string deckName) =>
        CommanderDeck(deckName) is { } deck
            ? deck.DisplayName.StartsWith(BotPrefix, StringComparison.Ordinal) ? deck.DisplayName[BotPrefix.Length..] : deck.DisplayName
            : BotDeckCatalog.Label(deckName);

    /// <summary>Card names of the main deck (one entry per copy). A Commander deck's commanders
    /// come first: they are cards of the deck (CR 903.5a).</summary>
    /// <exception cref="ArgumentException">Unknown deck name.</exception>
    public static IReadOnlyList<string> GetCardNames(string deckName) =>
        CommanderDeck(deckName) is { } deck ? [.. deck.Commanders, .. deck.Cards] : BotDeckCatalog.Get(deckName);

    /// <summary>The deck's commander, or partner pair (CR 903.3, 702.124), as named in
    /// <see cref="GetCardNames"/>; empty for a deck that has none.</summary>
    public static IReadOnlyList<string> GetCommanderNames(string deckName) => CommanderDeck(deckName)?.Commanders ?? [];

    /// <summary>Card names of the deck's sideboard (wishboard); empty when it defines none (a
    /// Commander deck has none, CR 903.5e).</summary>
    public static IReadOnlyList<string> GetSideboardNames(string deckName) =>
        CommanderDeck(deckName) != null ? [] : BotDeckCatalog.GetSideboard(deckName);

    /// <summary>A built-in Commander deck as a saved deck would hold it, under the pool's names, to
    /// copy from; the engine's own list is not touched.</summary>
    public static SavedDeck AsSaved(string deckName)
    {
        var commanders = GetCommanderNames(deckName).Select(n => CardNames.Resolve(n) ?? n).ToList();
        var main = GetCardNames(deckName).Select(n => CardNames.Resolve(n) ?? n)
            .GroupBy(n => n, StringComparer.Ordinal).Select(g => new DeckListLine(g.Count(), g.Key)).ToList();
        return new SavedDeck("", Label(deckName), MatchFormat.Commander.Id, commanders, main, []);
    }

    /// <summary>What the engine says is left of the deck once refused cards are taken out
    /// (engine #4886), computed once per deck.</summary>
    /// <exception cref="ArgumentException">Unknown deck name.</exception>
    public static DeckAvailability Availability(string deckName)
    {
        if (CommanderDeck(deckName) is { } commander) return CommanderAvailability.GetOrAdd(commander.Name, _ => Of(commander));
        var a = BotDeckAvailability.Of(deckName);
        return new DeckAvailability(a.Archetype, a.MainDeckCards, a.PlayableCards, a.IsAvailable,
            a.Refused.Select(r => new RefusedDeckCard(r.Name, r.Copies, r.Reason, r.NotProved)).ToList());
    }

    private static readonly ConcurrentDictionary<string, DeckAvailability> CommanderAvailability = new(StringComparer.Ordinal);

    // A Commander deck is exactly its 100 cards (CR 903.5a), so the engine offers it only when no
    // card of it is refused (BotCommanderDeckCatalog.Available).
    private static DeckAvailability Of(BotCommanderDeck deck)
    {
        var names = GetCardNames(deck.Name);
        var copies = names.GroupBy(n => n, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var refused = CardPlayability.RefusedIn(copies.Keys, CardPool.Value)
            .Select(r => new RefusedDeckCard(r.Name, copies[r.Name], r.Reason, CardImplementation.NotProved(r.Name)?.Reason == r.Reason))
            .ToList();
        return new DeckAvailability(deck.Name, names.Count, names.Count - refused.Sum(r => r.Copies),
            BotCommanderDeckCatalog.Available.Contains(deck), refused);
    }

    /// <summary>The <see cref="Availability"/> of every built-in deck of the kind
    /// <paramref name="format"/> (Modern when null) is played with, in catalog order: the Commander
    /// lists for a format with commanders, else the 60-card lists. No deck of that kind is left
    /// out: one the engine marks not available is listed as such, and so is one that is illegal in
    /// the format.</summary>
    public static IReadOnlyList<DeckAvailability> Availabilities(MatchFormat? format = null)
    {
        var chosen = format ?? MatchFormat.Modern;
        return (chosen.HasCommander ? AllCommanderNames : AllNames).Select(name => Availability(name) with
        {
            Illegal = IllegalInFormat.Of(chosen, DeckLegality.OfBuiltIn(name, chosen)),
        }).ToList();
    }

    /// <summary>The card shells of <paramref name="names"/> in order: name →
    /// <see cref="ICardRepository.GetByName"/> → <see cref="DeckCardShellBuilder.Build"/>. Whether
    /// the list is a legal deck is the engine's check (<see cref="DeckLegality"/>).</summary>
    internal static List<ICard> BuildCards(ICardRepository repo, string deckName, IReadOnlyList<string> names)
        => names.Select(n => DeckCardShellBuilder.Build(
                repo.GetByName(n)
                ?? throw new InvalidOperationException($"Deck '{deckName}': card '{n}' is not in the card pool.")))
            .ToList();
}
