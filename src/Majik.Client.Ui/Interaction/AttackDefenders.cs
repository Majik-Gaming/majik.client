using Majik.Client.Presentation.Match;

namespace Majik.Client.Ui.Interaction;

/// <summary>Something that can be attacked (CR 508.1b), with the name a button or a tag uses.</summary>
public sealed record AttackDefender(Guid Id, string Name, bool IsPlayer);

public static class AttackDefenders
{
    /// <summary>The players in turn order, then their planeswalkers and battles.</summary>
    public static IReadOnlyList<AttackDefender> List(IReadOnlySet<Guid> legal, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(legal);
        ArgumentNullException.ThrowIfNull(view);
        var players = view.Others.Where(p => legal.Contains(p.Id)).Select(p => new AttackDefender(p.Id, p.ShortName, true));
        var permanents = view.Others.Append(view.You).SelectMany(p => p.Battlefield
            .Where(c => legal.Contains(c.InstanceId))
            // Say whose it is only where that is a question.
            .Select(c => new AttackDefender(c.InstanceId,
                view.Others.Count > 1 && p.Id != view.ViewerId ? $"{Short(c.Name)} ({p.ShortName})" : Short(c.Name), false)));
        return players.Concat(permanents).ToList();
    }

    // "Chandra, Torch of Defiance" → "Chandra": it has to fit a button and a card's tag.
    private static string Short(string name) => name.Split(',')[0];
}
