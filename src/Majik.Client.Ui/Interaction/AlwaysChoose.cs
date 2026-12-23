using Majik.Client.Presentation.Prompts;

namespace Majik.Client.Ui.Interaction;

/// <summary>One answer in force: <paramref name="Key"/> is the engine's name for the ability,
/// <paramref name="Card"/> the card asking, <paramref name="Question"/> what it asks and
/// <paramref name="Words"/> the answer as its button says it.</summary>
public sealed record RememberedAnswer(string Key, string Card, string Question, string Words, bool Yes)
{
    /// <summary>What the game log says when this answer is given for you.</summary>
    public string LogLine => $"{Card}: answered \"{Words}\" for you (always choose)";
}

/// <summary>
/// "Always choose this": the answers a player asked to have given for them, for one match and never
/// saved. It decides no rule: the engine asks every time, names the ability asking
/// (<see cref="YesNoPrompt.AbilityKey"/>, which only a "you may" that needs nothing more carries) and
/// gets the same command a press of the button sends.
/// </summary>
public sealed class AlwaysChoose
{
    private readonly List<RememberedAnswer> _answers = [];

    /// <summary>The answers in force, oldest first.</summary>
    public IReadOnlyList<RememberedAnswer> All => _answers;

    /// <summary>How many prompts were answered for the player.</summary>
    public int Given { get; private set; }

    /// <summary>Keep this answer for later questions of the same ability; does nothing for a prompt
    /// that cannot be remembered.</summary>
    public void Remember(YesNoPrompt prompt, bool yes)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (prompt.AbilityKey is not { } key) return;
        var (yesWords, noWords) = OptionalChoice.Answers(prompt.Question, prompt.YesLabel, prompt.NoLabel);
        var question = prompt.Question;
        // "Kor Firewalker: gain 1 life?" beside the card's name reads "gain 1 life?".
        var card = prompt.SourceCardName ?? "";
        if (card.Length > 0 && question.StartsWith(card + ": ", StringComparison.Ordinal)) question = question[(card.Length + 2)..];
        _answers.RemoveAll(a => a.Key == key);
        _answers.Add(new(key, card, question, yes ? yesWords : noWords, yes));
    }

    /// <summary>The answer to give <paramref name="prompt"/> for the player, or null to ask.</summary>
    public RememberedAnswer? For(PromptModel prompt) =>
        prompt is YesNoPrompt { AbilityKey: { } key } ? _answers.FirstOrDefault(a => a.Key == key) : null;

    /// <summary>Count an answer given for the player.</summary>
    public void Used() => Given++;

    /// <summary>Switch one off: its ability asks again.</summary>
    public void Forget(string key) => _answers.RemoveAll(a => a.Key == key);
}
