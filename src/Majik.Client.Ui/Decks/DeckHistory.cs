using Majik.Client.Session.Decks;

namespace Majik.Client.Ui.Decks;

/// <summary>Undo and redo of one visit to the deck builder: the deck as it was before each change.
/// Deck values are never changed in place, so holding them is enough.</summary>
public sealed class DeckHistory
{
    public const int Steps = 200;

    private readonly LinkedList<SavedDeck> _done = new();
    private readonly Stack<SavedDeck> _undone = new();

    public bool CanUndo => _done.Count > 0;

    public bool CanRedo => _undone.Count > 0;

    /// <summary>The deck was changed from <paramref name="before"/>; what was undone is gone.</summary>
    public void Changed(SavedDeck before)
    {
        _done.AddLast(before);
        if (_done.Count > Steps) _done.RemoveFirst();
        _undone.Clear();
    }

    /// <summary>The step before <paramref name="now"/>, or null at the start.</summary>
    public SavedDeck? Undo(SavedDeck now)
    {
        if (_done.Last is not { } last) return null;
        _done.RemoveLast();
        _undone.Push(now);
        return last.Value;
    }

    /// <summary>The step undone last, or null when there is none.</summary>
    public SavedDeck? Redo(SavedDeck now)
    {
        if (!_undone.TryPop(out var next)) return null;
        _done.AddLast(now);
        return next;
    }

    /// <summary>The deck now goes by <paramref name="to"/> where it went by
    /// <paramref name="from"/>: a step is not to bring back a name the file has given up.</summary>
    public void Renamed(string from, string to)
    {
        SavedDeck Now(SavedDeck step) => step.Name == from ? step with { Name = to } : step;
        for (var node = _done.First; node != null; node = node.Next) node.Value = Now(node.Value);
        var undone = _undone.Reverse().Select(Now).ToList();
        _undone.Clear();
        foreach (var step in undone) _undone.Push(step);
    }

    public void Forget()
    {
        _done.Clear();
        _undone.Clear();
    }
}
