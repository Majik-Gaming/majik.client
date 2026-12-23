using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Prompts;

/// <summary>What is wrong with a combat declaration, read only from the prompt's own legality
/// fields (engine #3702: <see cref="PromptDto.AttackOptions"/>, <see cref="PromptDto.BlockOptions"/>,
/// <see cref="PromptDto.AttackerBlockRules"/>, <see cref="PromptDto.RequirementsToObey"/>). The
/// engine stays the judge: this only lets a screen keep its confirm button disabled with a reason,
/// and lets the scripted player send a declaration the engine will accept.</summary>
public enum CombatProblemKind
{
    /// <summary>The creature is not offered (not in the options, or not for that attacker / defender).</summary>
    NotOffered,

    /// <summary>CR 506.5: it can't attack alone and is the only attacker.</summary>
    CantAttackAlone,

    /// <summary>CR 508.1d: a creature that must attack is not attacking (fewer requirements obeyed than the prompt says).</summary>
    MustAttack,

    /// <summary>CR 506.5: it can't block alone and is the only blocker.</summary>
    CantBlockAlone,

    /// <summary>CR 509.1b: a blocked attacker has fewer blockers than its minimum (menace and the like).</summary>
    TooFewBlockers,

    /// <summary>CR 509.1c: fewer creatures block an attacker that all able creatures must block than the prompt says.</summary>
    MustBeBlocked,

    /// <summary>The declaration misses the prompt's requirement score without a more specific reason.</summary>
    Requirements,
    DuplicateBlock,
    TooManyBlocks,

    /// <summary>CR 509.1b: a blocked attacker has more blockers than its maximum.</summary>
    TooManyBlockers,
}

/// <param name="Subject">The creature the problem is about.</param>
/// <param name="Count">The minimum or maximum blockers for an attacker, or the maximum attackers per blocker.</param>
public sealed record CombatProblem(CombatProblemKind Kind, Guid Subject, int Count = 0);

/// <summary>Checks a declaration against the prompt's combat fields, as the engine documents them on
/// <see cref="PromptDto"/>. A prompt without the fields (an older engine) has nothing to check: every
/// declaration passes here and the engine decides.</summary>
public static class CombatChecks
{
    /// <summary>The first problem with attacking as <paramref name="declared"/>, or null.</summary>
    public static CombatProblem? Attack(IReadOnlyList<AttackOptionDto>? options, int? requirements,
        IReadOnlyList<AttackerDeclarationDto> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);
        if (options == null) return null;
        var byId = options.ToDictionary(o => o.AttackerId);
        foreach (var d in declared)
            if (!byId.TryGetValue(d.AttackerInstanceId, out var o) || !o.DefenderIds.Contains(d.DefenderId))
                return new CombatProblem(CombatProblemKind.NotOffered, d.AttackerInstanceId);
        if (declared.Count == 1 && byId[declared[0].AttackerInstanceId].CantAttackAlone)
            return new CombatProblem(CombatProblemKind.CantAttackAlone, declared[0].AttackerInstanceId);
        // CR 508.1d: the declaration obeys at least as many requirements as the engine asks. One
        // creature can obey several, and how many depends on what it attacks (CR 701.15b, goad).
        var obeyed = declared.Sum(d => Weight(byId[d.AttackerInstanceId], d.DefenderId));
        if (obeyed >= (requirements ?? 0)) return null;
        var attacking = declared.Select(d => d.AttackerInstanceId).ToHashSet();
        if (options.FirstOrDefault(o => o.MustAttack && !attacking.Contains(o.AttackerId)) is { } idle)
            return new CombatProblem(CombatProblemKind.MustAttack, idle.AttackerId);
        var elsewhere = declared.FirstOrDefault(d => Weight(byId[d.AttackerInstanceId], d.DefenderId) < Most(byId[d.AttackerInstanceId]));
        return new CombatProblem(CombatProblemKind.Requirements, elsewhere?.AttackerInstanceId ?? Guid.Empty);
    }

    /// <summary>The requirements an attacker obeys by attacking <paramref name="defender"/>.</summary>
    private static int Weight(AttackOptionDto option, Guid defender)
    {
        if (option.RequirementsByDefender is not { } counts) return option.MustAttack ? 1 : 0;
        for (var i = 0; i < option.DefenderIds.Count && i < counts.Count; i++)
            if (option.DefenderIds[i] == defender) return counts[i];
        return 0;
    }

    private static int Most(AttackOptionDto option) => option.DefenderIds.Select(d => Weight(option, d)).DefaultIfEmpty(0).Max();

    /// <summary>The first problem with blocking as <paramref name="declared"/>, or null.</summary>
    public static CombatProblem? Block(IReadOnlyList<BlockOptionDto>? options, IReadOnlyList<AttackerBlockRuleDto>? rules,
        int? requirements, IReadOnlyList<BlockerDeclarationDto> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);
        if (options == null) return null;
        var rule = (rules ?? []).ToDictionary(r => r.AttackerId);
        var byId = options.ToDictionary(o => o.BlockerId, o => (Option: o, Weights: EdgeWeights(o)));

        var pairs = new HashSet<BlockerDeclarationDto>();
        var counts = new Dictionary<Guid, int>();
        var obeyed = 0;
        foreach (var d in declared)
        {
            var blocker = d.BlockerInstanceId;
            if (!byId.TryGetValue(blocker, out var entry) || !entry.Weights.TryGetValue(d.AttackerInstanceId, out var weight))
                return new CombatProblem(CombatProblemKind.NotOffered, blocker);
            if (!pairs.Add(d))
                return new CombatProblem(CombatProblemKind.DuplicateBlock, blocker);
            var count = counts.GetValueOrDefault(blocker) + 1;
            var capacity = entry.Option.MaxAttackers;
            if (count > capacity)
                return new CombatProblem(CombatProblemKind.TooManyBlocks, blocker, capacity);
            counts[blocker] = count;
            // CR 509.1c: the engine computes the free maximum, and a chosen taxed pair can obey requirements.
            obeyed += weight;
        }

        // Each pair is unique, so a group for one attacker counts distinct blockers.
        foreach (var group in declared.GroupBy(d => d.AttackerInstanceId))
        {
            if (!rule.TryGetValue(group.Key, out var r)) continue;
            var count = group.Count();
            if (count < r.MinBlockers)
                return new CombatProblem(CombatProblemKind.TooFewBlockers, group.Key, r.MinBlockers);
            if (r.MaxBlockers is { } maximum && count > maximum)
                return new CombatProblem(CombatProblemKind.TooManyBlockers, group.Key, maximum);
        }
        if (counts.Count == 1 && byId[declared[0].BlockerInstanceId].Option.CantBlockAlone)
            return new CombatProblem(CombatProblemKind.CantBlockAlone, declared[0].BlockerInstanceId);
        if (obeyed >= (requirements ?? 0)) return null;
        if (options.All(o => o.RequirementWeights == null) &&
            (rules ?? []).FirstOrDefault(r => r.MustBeBlockedByAllAble) is { } lure)
            return new CombatProblem(CombatProblemKind.MustBeBlocked, lure.AttackerId);
        return new CombatProblem(CombatProblemKind.Requirements, Guid.Empty);

        Dictionary<Guid, int> EdgeWeights(BlockOptionDto option)
        {
            var weights = new Dictionary<Guid, int>(option.AttackerIds.Count);
            for (var i = 0; i < option.AttackerIds.Count; i++)
            {
                var attacker = option.AttackerIds[i];
                weights.Add(attacker, option.RequirementWeights?[i] ??
                    (rule.TryGetValue(attacker, out var r) && r.MustBeBlockedByAllAble ? 1 : 0));
            }
            return weights;
        }
    }

    /// <summary>The defender an attacker attacks unless told otherwise: among those where it obeys
    /// the most requirements (CR 508.1d), the defending player when offered, else the first listed.</summary>
    public static Guid DefaultDefender(AttackOptionDto option, Guid defendingPlayerId)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (option.DefenderIds.Count == 0) return defendingPlayerId;
        var most = Most(option);
        var best = option.DefenderIds.Where(d => Weight(option, d) == most).ToList();
        return best.Contains(defendingPlayerId) ? defendingPlayerId : best[0];
    }

    /// <summary>A legal attack (scripted player): the declaration closest to <paramref name="wanted"/>
    /// attackers (all of them first, then fewer), each at its default defender; with no fields, the
    /// wanted attackers as they are. Null when no declaration of the offered creatures is legal.</summary>
    public static IReadOnlyList<AttackerDeclarationDto>? LegalAttack(PromptDto prompt, Guid defendingPlayerId, IReadOnlyList<Guid> wanted)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(wanted);
        var options = prompt.AttackOptions;
        if (options == null) return wanted.Select(id => new AttackerDeclarationDto(id, defendingPlayerId)).ToList();
        var pool = options.Where(o => wanted.Contains(o.AttackerId)).Concat(options.Where(o => !wanted.Contains(o.AttackerId))).ToList();
        AttackerDeclarationDto Decl(AttackOptionDto o) => new(o.AttackerId, DefaultDefender(o, defendingPlayerId));
        bool Legal(IReadOnlyList<AttackerDeclarationDto> d) => Attack(options, prompt.RequirementsToObey, d) == null;
        var all = options.Where(o => wanted.Contains(o.AttackerId)).Select(Decl).ToList();
        if (Legal(all)) return all;
        // Smallest change first: subsets of the pool in order of how many creatures they leave out
        // of (or add to) the wanted set, bounded so a huge board stays quick.
        var n = Math.Min(pool.Count, 12);
        var best = (Cost: int.MaxValue, Decl: (IReadOnlyList<AttackerDeclarationDto>?)null);
        for (var mask = 0; mask < 1 << n; mask++)
        {
            var chosen = Enumerable.Range(0, n).Where(i => (mask & (1 << i)) != 0).Select(i => pool[i]).ToList();
            var cost = chosen.Count(o => !wanted.Contains(o.AttackerId)) + options.Count(o => wanted.Contains(o.AttackerId) && !chosen.Contains(o));
            if (cost >= best.Cost) continue;
            var d = chosen.Select(Decl).ToList();
            if (Legal(d)) best = (cost, d);
        }
        return best.Decl;
    }
}
