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
            CombatProblemKind.MustBeBlocked => $"Every creature able to block {name} must block it.",
            CombatProblemKind.NotOffered => $"{name} can't be declared that way.",
            _ => "This declaration breaks a combat requirement.",
        };
    }

    /// <summary>The tag on an attacker that needs more than one blocker ("Menace" style), or null.</summary>
    public static string? BlockRuleTag(int minBlockers, bool mustBeBlocked) =>
        mustBeBlocked ? "Must be blocked" : minBlockers > 1 ? $"{minBlockers}+ blockers" : null;

    /// <summary>Whether a card's tag marks it as an attacking creature ("Attacking", or an
    /// attacker's block rule): the board steps it toward the combat line.</summary>
    public static bool MarksAttacker(string? tag) =>
        tag is "Attacking" or "Must be blocked" || tag?.EndsWith("+ blockers", StringComparison.Ordinal) == true;
}
