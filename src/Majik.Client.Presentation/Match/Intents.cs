using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>
/// Gesture → <see cref="GameCommand"/>. Godot scripts never construct commands by hand; they call
/// these with ids taken from the view or the prompt model. Nothing is validated here (that is the
/// engine's job): a refused command comes back as <see cref="MatchViewModel.LastRejection"/> with
/// the same prompt still answerable. <see cref="GameCommand.PlayerId"/> is left empty; the session
/// stamps the viewer.
/// </summary>
public static class Intents
{
    // ── Priority ──────────────────────────────────────────────────────────

    public static GameCommand Pass() => new PassPriorityCommand();

    public static GameCommand PlayLand(Guid landInstanceId) => new PlayLandCommand(landInstanceId);

    /// <summary>Cast a card. Targets, X, modes and payment are asked for by later prompts.
    /// <paramref name="castOptionId"/> echoes a <see cref="CastOptionDto.Id"/> from the prompt (the
    /// way to cast it: flashback, a pitch cost, ...); null casts it from hand for its printed cost.</summary>
    public static GameCommand Cast(Guid cardInstanceId, string? castOptionId = null) =>
        new CastSpellCommand(cardInstanceId, [], null, null, castOptionId);

    /// <summary>Activate an ability from <see cref="PriorityPrompt.Abilities"/> /
    /// <see cref="CardView.Activatable"/>. A <c>"Mana"</c> entry needs the colour when the
    /// permanent has several mana abilities ("W", "U", "B", "R", "G", "C"); "" picks its only one.</summary>
    /// <exception cref="ArgumentException">An ability kind the engine does not define.</exception>
    public static GameCommand Activate(AbilityRefDto ability, string manaColor = "")
    {
        ArgumentNullException.ThrowIfNull(ability);
        return ability.Kind switch
        {
            "Mana" => new ActivateManaAbilityCommand(ability.PermanentInstanceId, manaColor ?? ""),
            "Activated" => new ActivateAbilityCommand(ability.PermanentInstanceId, ability.AbilityId),
            "Loyalty" => new ActivateLoyaltyAbilityCommand(ability.PermanentInstanceId, ability.AbilityId),
            _ => throw new ArgumentException($"Unknown ability kind '{ability.Kind}'.", nameof(ability)),
        };
    }

    /// <summary>Turn a face-down permanent face up (CR 116.2b, 708.7): a special action, answered with the
    /// option the prompt offered for it (<see cref="PriorityPrompt.TurnUpOptions"/>), never an ability. The
    /// engine takes its price (a payment prompt may follow, which can be cancelled); nothing goes on the stack.</summary>
    public static GameCommand TurnFaceUp(TurnFaceUpOptionDto option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return new TurnFaceUpCommand(option.PermanentInstanceId, option.Id);
    }

    // ── Opening hand ──────────────────────────────────────────────────────

    public static GameCommand Keep() => new MulliganCommand(Keep: true);

    public static GameCommand Mulligan() => new MulliganCommand(Keep: false);

    public static GameCommand PutOnBottom(IEnumerable<Guid> handCardIds) => new ChooseCardsToBottomCommand(handCardIds.ToList());

    // ── Casting ───────────────────────────────────────────────────────────

    /// <summary>Answer a targets prompt with the chosen ids (cards, players or spells), in order.</summary>
    public static GameCommand Targets(IEnumerable<Guid> targetIds) => new ChooseTargetsCommand(targetIds.ToList());

    public static GameCommand ChooseX(int x) => new ChooseXCommand(x);

    /// <summary>Choose <paramref name="mode"/> (its <see cref="ModeOptionDto.Index"/> is what the engine accepts).</summary>
    public static GameCommand ChooseMode(ModeOptionDto mode) => new ChooseModeCommand(mode.Index);

    /// <summary>Let the engine pick the mana sources.</summary>
    /// <summary>Engine auto-pay for the mana; <paramref name="lifePips"/> are the Phyrexian pips
    /// (by index) paid with 2 life each (CR 107.4f).</summary>
    public static GameCommand AutoPayMana(IReadOnlyList<int>? lifePips = null) => new ChooseManaCommand([], lifePips);

    public static GameCommand PayMana(IEnumerable<Guid> sourceInstanceIds, IReadOnlyList<int>? lifePips = null) => new ChooseManaCommand(sourceInstanceIds.ToList(), lifePips);

    /// <summary>Pay from the floating mana with the units named (CR 601.2h), at a prompt with a
    /// <see cref="PayManaPrompt.FloatingChoice"/>; no source is activated.</summary>
    public static GameCommand PayFloating(IReadOnlyList<UnitAssignmentDto> assignments) =>
        new ChooseManaCommand([], Plan: new PaymentPlanDto([], assignments));

    /// <summary>Back out of a cast at the payment step (only when <see cref="PayManaPrompt.CanCancel"/>).</summary>
    public static GameCommand CancelCast() => new CancelCastCommand();

    /// <summary>Every trigger id of <see cref="OrderTriggersPrompt.Triggers"/>, first = put on the stack first.</summary>
    public static GameCommand OrderTriggers(IEnumerable<Guid> triggerIdsInOrder) => new OrderTriggersCommand(triggerIdsInOrder.ToList());

    // ── Combat ────────────────────────────────────────────────────────────

    public static GameCommand NoAttack() => new DeclareAttackersCommand([]);

    /// <summary>Attack <paramref name="defenderId"/> (a player or planeswalker) with each of <paramref name="attackerIds"/>.</summary>
    public static GameCommand Attack(IEnumerable<Guid> attackerIds, Guid defenderId) =>
        new DeclareAttackersCommand(attackerIds.Select(a => new AttackerDeclarationDto(a, defenderId)).ToList());

    /// <summary>Attack with per-attacker defenders.</summary>
    public static GameCommand Attack(IEnumerable<AttackerDeclarationDto> declarations) => new DeclareAttackersCommand(declarations.ToList());

    public static GameCommand NoBlock() => new DeclareBlockersCommand([]);

    /// <summary>Blocks; several blockers on one attacker are listed in damage-assignment order.</summary>
    public static GameCommand Block(IEnumerable<BlockerDeclarationDto> blocks) => new DeclareBlockersCommand(blocks.ToList());

    // ── Library and revealed cards ────────────────────────────────────────

    /// <summary>Scry: every shown card exactly once, either to the bottom or in <paramref name="topOrder"/> (first = new top).</summary>
    public static GameCommand Scry(IEnumerable<Guid> toBottom, IEnumerable<Guid> topOrder) => new ChooseScryCommand(toBottom.ToList(), topOrder.ToList());

    /// <summary>Surveil: every shown card exactly once, either to the graveyard or in <paramref name="topOrder"/>.</summary>
    public static GameCommand Surveil(IEnumerable<Guid> toGraveyard, IEnumerable<Guid> topOrder) => new ChooseSurveilCommand(toGraveyard.ToList(), topOrder.ToList());

    /// <summary>Library search: a candidate's id, or null to find nothing.</summary>
    public static GameCommand LibraryPick(Guid? candidateId) => new ChooseLibraryPickCommand(candidateId);

    /// <summary>Reveal-and-choose: an eligible card's id, or null to decline (when <see cref="RevealPrompt.CanDecline"/>).</summary>
    public static GameCommand Reveal(Guid? instanceId) => new ChooseFromRevealedCommand(instanceId);

    // ── Questions and choices ─────────────────────────────────────────────

    public static GameCommand YesNo(bool answer) => new ChooseYesNoCommand(answer);

    /// <summary>Submit the catalog name selected by the player (CR 201.3).</summary>
    public static GameCommand ChooseCardName(string name) => new ChooseCardNameCommand(name);

    /// <summary>Answer a choice prompt with option ids from <see cref="ChoicePrompt.Options"/>, in order.</summary>
    public static GameCommand Choose(ChoicePrompt prompt, IEnumerable<Guid> optionIds)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return new ChoiceCommand(prompt.Kind, optionIds.ToList());
    }

    /// <summary>Answer a yes/no choice prompt (<see cref="ChoicePrompt.IsYesNo"/>).</summary>
    public static GameCommand ChooseYesNo(ChoicePrompt prompt, bool yes)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return new ChoiceCommand(prompt.Kind, [], YesNo: yes);
    }

    /// <summary>Damage per target id of <see cref="DamageDivisionPrompt.Targets"/>.</summary>
    public static GameCommand DivideDamage(IEnumerable<DamageDivisionAllocationDto> allocations) =>
        new ChooseDamageDivisionCommand(allocations.ToList());
}
