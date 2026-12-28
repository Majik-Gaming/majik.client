using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Prompts;

/// <summary>
/// Maps a <see cref="PromptDto"/> to its <see cref="PromptModel"/>. <c>PromptDto</c> has no kind
/// field: a prompt is its <c>ExpectedKinds</c> (command type names) plus whichever view fields are
/// set, so classification is by command kind, checked in a fixed order. Anything unrecognised, or
/// missing the data its model needs, becomes <see cref="UnknownPrompt"/>: never a dead end.
/// </summary>
public static class PromptClassifier
{
    // Engine #5576 adds a per-recipient floor. Keep the client buildable on engine main.
    private static readonly System.Reflection.PropertyInfo? DamageMinimum =
        typeof(DamageDivisionTargetDto).GetProperty("MinimumAmount");

    /// <summary>Classify <paramref name="prompt"/>. Never throws for a well-formed DTO.</summary>
    public static PromptModel Classify(PromptDto prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var kinds = prompt.ExpectedKinds ?? [];
        bool Has(string kind) => kinds.Contains(kind);

        if (Has(nameof(MulliganCommand))) return new MulliganPrompt(prompt);
        if (Has(nameof(ChooseCardsToBottomCommand)))
            return prompt.BottomCount is int count
                ? new BottomCardsPrompt(prompt, count)
                : new UnknownPrompt(prompt, "bottom-cards prompt without BottomCount");
        // Priority: PassPriorityCommand plus any of land / cast / activate.
        if (Has(nameof(PassPriorityCommand)))
        {
            var legal = prompt.LegalActions;
            return new PriorityPrompt(prompt,
                legal?.PlayableLandIds ?? [],
                legal?.CastableCardIds ?? [],
                legal?.ActivatableAbilities ?? [],
                HasActionList: legal != null,
                CastOptions: legal?.CastOptions ?? [],
                Unavailable: legal?.UnavailableAbilities,
                TurnUpOptions: legal?.TurnFaceUpOptions ?? []);
        }
        if (Has(nameof(ChooseManaCommand))) return new PayManaPrompt(prompt, CanCancel: Has(nameof(CancelCastCommand)));
        if (Has(nameof(ChooseTargetsCommand)))
            return new TargetsPrompt(prompt, prompt.Label, prompt.Candidates ?? [], prompt.PlayerCandidates ?? [], prompt.StackCandidates ?? []);
        if (Has(nameof(ChooseXCommand))) return new ChooseXPrompt(prompt, prompt.MinX ?? 0, prompt.MaxX);
        if (Has(nameof(ChooseModeCommand)))
            return new ModePrompt(prompt, prompt.ModeOptions ?? [], prompt.MinModes ?? 1, prompt.MaxModes ?? 1);
        if (Has(nameof(OrderTriggersCommand))) return new OrderTriggersPrompt(prompt, prompt.TriggerOptions ?? []);
        if (Has(nameof(DeclareAttackersCommand))) return new AttackersPrompt(prompt, prompt.EligibleAttackerIds ?? []);
        if (Has(nameof(DeclareBlockersCommand)))
            return new BlockersPrompt(prompt, prompt.AttackerIds ?? [], prompt.EligibleBlockerIds ?? []);
        if (Has(nameof(ChooseScryCommand)))
            return prompt.ScryView is { } scry ? new ScryPrompt(prompt, scry) : new UnknownPrompt(prompt, "scry prompt without ScryView");
        if (Has(nameof(ChooseSurveilCommand)))
            return prompt.SurveilView is { } surveil ? new SurveilPrompt(prompt, surveil) : new UnknownPrompt(prompt, "surveil prompt without SurveilView");
        if (Has(nameof(ChooseLibraryPickCommand)))
            return new LibraryPickPrompt(prompt, prompt.Label, prompt.Candidates ?? [], prompt.LibraryView ?? prompt.Candidates ?? []);
        if (Has(nameof(ChooseFromRevealedCommand)))
            return prompt.RevealView is { } reveal
                ? new RevealPrompt(prompt, reveal.Label, reveal.Revealed, reveal.EligibleInstanceIds, reveal.Optional)
                : new UnknownPrompt(prompt, "reveal prompt without RevealView");
        if (Has(nameof(ChooseCardNameCommand)))
            return prompt.CardNameView is { } name
                ? new CardNamePrompt(prompt, name.Label, name.Suggested, name.NonlandOnly, name.SourceCardName)
                : new UnknownPrompt(prompt, "card-name prompt without CardNameView");
        if (Has(nameof(ChooseYesNoCommand)))
        {
            var view = prompt.YesNoView;
            return new YesNoPrompt(prompt, view?.Question ?? prompt.Label ?? "Yes or no?",
                view?.YesLabel ?? "Yes", view?.NoLabel ?? "No", view?.SourceCardName);
        }
        if (Has(nameof(ChoiceCommand)))
            return prompt.ChoiceView is { } choice
                ? new ChoicePrompt(prompt, choice.Kind, choice.Min, choice.Max, prompt.Label, prompt.ChoiceOptions ?? [], prompt.Candidates ?? [])
                {
                    // A modal spell choosing several modes (CR 700.2): the modes are the options.
                    Modes = prompt.ModeOptions ?? [],
                }
                : new UnknownPrompt(prompt, "choice prompt without ChoiceView");
        if (Has(nameof(ChooseDamageDivisionCommand)))
            return prompt.DamageDivisionView is { } division
                ? new DamageDivisionPrompt(prompt, division.SourceCardName, division.TotalDamage,
                    division.Targets.Select(target => new DamageDivisionTarget(
                        target.TargetId, target.Name,
                        (int?)DamageMinimum?.GetValue(target) ?? division.MinimumPerTarget,
                        target.SuggestedAmount)).ToArray())
                : new UnknownPrompt(prompt, "damage-division prompt without DamageDivisionView");

        return new UnknownPrompt(prompt, $"no prompt model for [{string.Join(", ", kinds)}]");
    }
}
