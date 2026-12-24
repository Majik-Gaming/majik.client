using Majik.Client.Session.Prompts;

namespace Majik.Client.Ui.Interaction;

/// <summary>Short reasons for a combat declaration the engine would refuse (engine #3702), shown
/// while the confirm button is disabled. Names come from the screen.</summary>
public static class CombatCopy
{
    public static string Reason(CombatProblem problem, Func<Guid, string> nameOf)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(nameOf);
        var name = problem.Subject == Guid.Empty ? "" : nameOf(problem.Subject);
        return problem.Kind switch
        {
            CombatProblemKind.CantAttackAlone => $"{name} can't attack alone.",
            CombatProblemKind.MustAttack => $"{name} must attack this combat.",
            CombatProblemKind.CantBlockAlone => $"{name} can't block alone.",
            CombatProblemKind.DuplicateBlock => $"{name} can't block the same attacker twice.",
            CombatProblemKind.TooManyBlocks => $"{name} can block at most {problem.Count} {(problem.Count == 1 ? "attacker" : "attackers")}.",
            CombatProblemKind.TooFewBlockers => $"{name} can't be blocked except by {problem.Count} or more creatures.",
            CombatProblemKind.TooManyBlockers => $"{name} can be blocked by at most {problem.Count} {(problem.Count == 1 ? "creature" : "creatures")}.",
            CombatProblemKind.MustBeBlocked => $"Every creature able to block {name} must block it.",
            CombatProblemKind.NotOffered => $"{name} can't be declared that way.",
            CombatProblemKind.Requirements when name.Length > 0 => $"{name} must attack a different player.",
            _ => "This declaration breaks a combat requirement.",
        };
    }

    /// <summary>The tag describing an attacker's restriction or requirement, or null.</summary>
    public static string? BlockRuleTag(int minBlockers, bool mustBeBlocked, int? maxBlockers = null)
    {
        if (maxBlockers is not { } maximum)
            return mustBeBlocked ? "Must be blocked" : minBlockers > 1 ? $"{minBlockers}+ blockers" : null;
        if (maximum < minBlockers) return "Can't be blocked";
        if (minBlockers > 1) return minBlockers == maximum ? $"{maximum} blockers" : $"{minBlockers}–{maximum} blockers";
        return maximum == 1 ? "1 blocker max" : $"{maximum} blockers max";
    }

    /// <summary>Whether a card's tag marks it as an attacking creature ("Attacking", or an
    /// attacker's block rule): the board steps it toward the combat line.</summary>
    public static bool MarksAttacker(string? tag) =>
        tag?.StartsWith("→ ", StringComparison.Ordinal) == true
        || tag is "Attacking" or "Must be blocked" or "Can't be blocked" or "1 blocker max"
        || tag?.EndsWith(" blockers", StringComparison.Ordinal) == true
        || tag?.EndsWith(" blockers max", StringComparison.Ordinal) == true;
}
