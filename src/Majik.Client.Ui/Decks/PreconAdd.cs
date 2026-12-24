using Majik.Client.Session;
using Majik.Client.Session.Decks;

namespace Majik.Client.Ui.Decks;

/// <summary>What "Add" does with a checked precon.</summary>
public enum PreconStep
{
    /// <summary>A saved deck holds exactly these cards: nothing is written.</summary>
    Held,

    /// <summary>The player has a deck of this precon or of its name, with other cards or another
    /// name: a second one only when they say so. A saved deck is never written over.</summary>
    Ask,

    Add,
}

/// <param name="Deck">The saved deck that was found; null for <see cref="PreconStep.Add"/>.</param>
public sealed record PreconDecision(PreconStep Step, SavedDeck? Deck);

public static class PreconAdd
{
    /// <param name="indexName">The deck's name in the index, which may differ from its file's.</param>
    /// <param name="addedId">The id of the deck last added from this precon, or null.</param>
    public static PreconDecision Decide(DeckImportResult checkedList, DeckLibrary library, string indexName, string? addedId)
    {
        ArgumentNullException.ThrowIfNull(checkedList);
        ArgumentNullException.ThrowIfNull(library);
        if (library.Held(checkedList) is { } held) return new(PreconStep.Held, held);
        // A saved name is at most 40 characters: both names are compared as they would be saved.
        var names = new[] { checkedList.Name, DeckName.Shorten(indexName) };
        var same = library.Find(addedId)
            ?? library.Decks.FirstOrDefault(d => names.Contains(d.Name, StringComparer.OrdinalIgnoreCase));
        return same != null ? new(PreconStep.Ask, same) : new(PreconStep.Add, null);
    }
}
