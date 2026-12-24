using System.Text.RegularExpressions;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;

namespace Majik.Client.Ui.Interaction;

/// <summary>
/// #115: the words of a choice a player may decline ("you may", CR 603.5, 608.2c; an optional search,
/// CR 701.19b; "up to one"). The owner activated Grist's −2 and pressed "No" to "Sacrifice a creature?"
/// taking it for Cancel: the ability resolved doing nothing, and Grist could not activate again that
/// turn (CR 606.3). So each answer says what it does ("Sacrifice a creature" / "Don't sacrifice"), the
/// prompt says what is resolving, and Cancel / Esc are offered only where the engine lists
/// <c>CancelCastCommand</c> (casting or activating, CR 601.2, 602.2). Display only: the answer sent is
/// the same yes / no / nothing.
/// </summary>
public static partial class OptionalChoice
{
    public const string FindNothing = "Find nothing";
    public const string TakeNothing = "Take nothing";

    /// <summary>The longest action shown whole on a button; a longer one shows its verb.</summary>
    public const int MaxActionLength = 32;

    // Words that start a question but are not an action the player takes ("Have X deal 2 damage
    // to you?" is the source acting, "Is this ...?" is not an action).
    private static readonly HashSet<string> NotActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Is", "Are", "Am", "Do", "Does", "Did", "Will", "Would", "Should", "Shall", "Can", "Could", "May", "Might", "Must",
        "Have", "Has", "Had", "Let", "The", "A", "An", "This", "That", "These", "Those", "It", "Its", "Your", "Their",
        "Yes", "No", "Which", "What", "Who", "Whom", "Whose", "When", "Where", "Why", "How", "If", "Choose",
    };

    // An action ends at the first connective: "Pay 2 life| for Overgrown Tomb to enter untapped",
    // "Search your library| for a basic land card", "Pay {2}{B}| or lose the game".
    [GeneratedRegex(@"\s(?:to|so|for|or lose|from|onto|into|on|in|with|without|as|and|then|when|until|unless|instead|by)\s|\s\(|,|;|\.",
        RegexOptions.IgnoreCase)]
    private static partial Regex Connective();

    // "You may ", "Do you want to ", "Would you like to " before the action.
    [GeneratedRegex(@"^(?:you may|do you want to|would you like to)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Asking();

    /// <summary>The two answers to a yes / no question: the engine's own words when it gave any (not
    /// "Yes" / "No"), else the action the question asks about and "Don't" with its verb ("Sacrifice a
    /// creature?" → "Sacrifice a creature" / "Don't sacrifice"), else "Yes" / "No".</summary>
    public static (string Yes, string No) Answers(string? question, string yesLabel = "Yes", string noLabel = "No")
    {
        if (yesLabel != "Yes" || noLabel != "No") return (yesLabel, noLabel);
        if (CommandZone(question) is { } commander) return commander;
        if (Action(question) is not { } action) return ("Yes", "No");
        var verb = action.Split(' ')[0];
        var yes = action.Length <= MaxActionLength ? action : verb;
        return (yes, "Don't " + verb.ToLowerInvariant());
    }

    // CR 903.9a/b, the engine's two wordings (its buttons are plain Yes / No until engine #5088):
    // "Put X into the command zone from your graveyard?" / "... instead of your hand?".
    [GeneratedRegex(@"^Put .+ into the command zone (from|instead of) (your graveyard|exile|your hand|your library)\?$")]
    private static partial Regex CommandZoneQuestion();

    // Both answers say where the card ends up.
    private static (string Yes, string No)? CommandZone(string? question)
    {
        if (question == null || CommandZoneQuestion().Match(question) is not { Success: true } m) return null;
        var zone = m.Groups[2].Value.Replace("your ", "", StringComparison.Ordinal);
        return ("To the command zone", m.Groups[1].Value == "from" ? $"Leave it in {zone}" : $"Put it in {zone}");
    }

    /// <summary>The action a question asks about ("Sacrifice a creature"), or null when it is not one.</summary>
    private static string? Action(string? question)
    {
        if (string.IsNullOrWhiteSpace(question)) return null;
        var mark = question.IndexOf('?', StringComparison.Ordinal);
        if (mark <= 0) return null;
        var phrase = question[..mark].Trim();
        // "Overgrown Tomb: pay 2 life", "Cascade: cast X": the source, then the action.
        // "Survival — search your library ...", "Landfall — you may ...": an ability word, then the action.
        var colon = phrase.IndexOf(": ", StringComparison.Ordinal);
        var dash = phrase.IndexOf(" — ", StringComparison.Ordinal);
        if (dash > 0 && (colon < 0 || dash < colon) && dash + 3 < phrase.Length && char.IsLower(phrase[dash + 3])) phrase = phrase[(dash + 3)..];
        else if (colon > 0 && colon + 2 < phrase.Length && char.IsLower(phrase[colon + 2])) phrase = phrase[(colon + 2)..];
        phrase = Asking().Replace(phrase, "");
        var cut = Connective().Match(phrase);
        if (cut.Success && cut.Index > 0) phrase = phrase[..cut.Index];
        phrase = phrase.Trim();
        if (phrase.Length == 0) return null;
        var first = phrase.Split(' ')[0];
        if (!first.All(char.IsLetter) || NotActions.Contains(first)) return null;
        return char.ToUpperInvariant(phrase[0]) + phrase[1..];
    }

    /// <summary>The answers of a yes / no prompt (a <see cref="YesNoPrompt"/> or a yes / no
    /// <see cref="ChoicePrompt"/>), or null for any other prompt.</summary>
    public static (string Yes, string No)? AnswersOf(PromptModel prompt) => prompt switch
    {
        YesNoPrompt q => Answers(q.Question, q.YesLabel, q.NoLabel),
        ChoicePrompt { IsYesNo: true } c => Answers(c.Text),
        _ => null,
    };

    /// <summary>The words of the control that declines <paramref name="prompt"/> (answers no, or picks
    /// nothing), or null when it cannot be declined. Never "Cancel": declining answers the question.</summary>
    public static string? Decline(PromptModel prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return prompt switch
        {
            YesNoPrompt or ChoicePrompt { IsYesNo: true } => AnswersOf(prompt)!.Value.No,
            RevealPrompt { CanDecline: true } => TakeNothing,
            // CR 701.19b: a search for a card with a stated quality may find nothing.
            LibraryPickPrompt { CanDecline: true, IsSearch: true } => FindNothing,
            // CR 701.20e: cards only looked at were not searched for.
            LibraryPickPrompt { CanDecline: true } => TakeNothing,
            ChoicePrompt { Min: 0, IsOrderAll: false, IsModes: false } c => None(c),
            _ => null,
        };
    }

    /// <summary>The confirm button of an "up to" choice with nothing picked: "Discard none", "Choose none".</summary>
    public static string None(ChoicePrompt prompt) => HandPick.Verb(prompt) == "Discard" ? "Discard none" : "Choose none";

    /// <summary>"Cancel cast  ·  Esc" when the engine lets the cast or activation be taken back at this
    /// prompt (<c>CancelCastCommand</c>), else null: no Cancel and no Esc.</summary>
    public static string? CancelLabel(PromptModel prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return prompt.CanCancelCast ? "Cancel cast  ·  Esc" : null;
    }

    /// <summary>The modal's eyebrow for a question: "Resolving · Grist, the Hunger Tide" while
    /// something resolves (the question's card, else the resolving object's), else the card's name,
    /// else "Question".</summary>
    public static string Eyebrow(string? sourceCardName, ResolvingObject? resolving)
    {
        var source = string.IsNullOrWhiteSpace(sourceCardName) ? null : sourceCardName;
        if (resolving is null) return source ?? "Question";
        source ??= Source(resolving);
        return source.Length == 0 ? "Resolving" : $"Resolving · {source}";
    }

    /// <summary>The card a resolving object comes from: a spell's name; an ability's source
    /// ("Grist, the Hunger Tide: You may ..." → "Grist, the Hunger Tide", "Young Wolf trigger" →
    /// "Young Wolf").</summary>
    public static string Source(ResolvingObject resolving)
    {
        ArgumentNullException.ThrowIfNull(resolving);
        var d = resolving.Description;
        if (resolving.IsSpell) return d;
        foreach (var end in new[] { " trigger", " ability" })
            if (d.EndsWith(end, StringComparison.Ordinal)) return d[..^end.Length];
        var colon = d.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? d[..colon] : d;
    }

    /// <summary>What is resolving, in one line: "Your Grist, the Hunger Tide ability is resolving. It
    /// can't be taken back now." / "Bot's Browbeat is resolving."; null when nothing is.</summary>
    public static string? Resolving(ResolvingObject? resolving, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (resolving is null) return null;
        var yours = resolving.ControllerId == view.ViewerId;
        var whose = yours ? "Your" : view.OtherName(resolving.ControllerId) is { } name ? $"{name}'s" : "The";
        var line = $"{whose} {Name(resolving)} is resolving.";
        // CR 608.2: once it resolves, the cast or activation (its costs paid) cannot be reversed.
        return yours ? line + " It can't be taken back now." : line;
    }

    // "Grist, the Hunger Tide: You may ..." → "Grist, the Hunger Tide ability"; "Young Wolf trigger"
    // and a spell's name stay as they are.
    private static string Name(ResolvingObject o) =>
        o.IsSpell ? o.Description : $"{Source(o)} {(o.Kind == "TriggeredAbility" || o.Description.EndsWith(" trigger", StringComparison.Ordinal) ? "trigger" : "ability")}";
}
