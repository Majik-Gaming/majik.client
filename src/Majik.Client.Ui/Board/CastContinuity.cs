using Majik.Client.Presentation.Match;

namespace Majik.Client.Ui.Board;

/// <summary>
/// One continuous object from hand to stack and back: a spell being cast appears on the stack
/// under its stack id while its card leaves the hand under its card id (CR 601.2a); a cancelled
/// cast (CR 734) puts the card back. The board re-keys the one node instead of fading one out and
/// another in. Paired only by ids the engine gives (<see cref="StackItemView.SourceCardId"/>),
/// never by name, so two copies of a card in hand never swap. Visual only.
/// </summary>
public static class CastContinuity
{
    /// <summary>A node the board still shows but no longer wants under its key.</summary>
    /// <param name="Key">Its current key: a card id in the hand, a stack id on the stack.</param>
    /// <param name="SourceCardId">For a stack node of a spell being cast: its card id.</param>
    public readonly record struct Orphan(Guid Key, bool InHand, bool WasBeingCast, Guid? SourceCardId);

    /// <summary>New key → old key of each node to carry over. <paramref name="newStack"/> are the
    /// stack items that just appeared; <paramref name="newHand"/> the hand card ids that just
    /// appeared. Only the viewer's own casts are paired.</summary>
    public static IReadOnlyDictionary<Guid, Guid> Pair(IEnumerable<Orphan> orphans, IEnumerable<StackItemView> newStack,
        IEnumerable<Guid> newHand, Guid viewerId)
    {
        var list = orphans.ToList();
        var result = new Dictionary<Guid, Guid>();
        var used = new HashSet<Guid>();
        foreach (var item in newStack)
        {
            if (!item.IsBeingCast || item.ControllerId != viewerId || item.SourceCardId is not Guid card) continue;
            var from = list.FirstOrDefault(o => o.InHand && o.Key == card && !used.Contains(o.Key));
            if (from.Key == Guid.Empty) continue;
            used.Add(from.Key);
            result[item.Id] = from.Key;
        }
        foreach (var card in newHand)
        {
            var from = list.FirstOrDefault(o => !o.InHand && o.WasBeingCast && o.SourceCardId == card && !used.Contains(o.Key));
            if (from.Key == Guid.Empty) continue;
            used.Add(from.Key);
            result[card] = from.Key;
        }
        return result;
    }
}
