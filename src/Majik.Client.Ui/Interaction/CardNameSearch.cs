using Majik.Core.Api;

namespace Majik.Client.Ui.Interaction;

/// <summary>The catalog matches and the message for the card-name search field.</summary>
public sealed record CardNameSearch(IReadOnlyList<string> Names, string? Message, string? FirstChoice)
{
    /// <summary>Build the engine's name index ahead of the first search. Call on a worker.</summary>
    public static void Prepare() => GameFacade.SearchCardNames(null, limit: 1);

    // Call on a worker: the engine lazily builds the index on its first search.
    public static CardNameSearch Run(string query, bool nonlandOnly)
    {
        var names = GameFacade.SearchCardNames(query, nonlandOnly);
        bool Exact(string name) => string.Equals(name, query, StringComparison.OrdinalIgnoreCase);
        var exact = names.FirstOrDefault(Exact);
        if (nonlandOnly && exact == null && GameFacade.SearchCardNames(query).FirstOrDefault(Exact) is { } land)
            return new CardNameSearch(names, $"{land} is a land. Choose a nonland card name.", null);
        return new CardNameSearch(names, names.Count == 0 ? "No card has that name." : null,
            exact ?? names.FirstOrDefault());
    }
}
