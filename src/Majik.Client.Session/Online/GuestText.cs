using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Online;

/// <summary>
/// What a shared game says in place of engine text that may be an exception's own (#340): such text
/// stays on the host, in its diagnostics.
/// </summary>
internal static class GuestText
{
    /// <summary>The host's refusal of a command the guest sent after the game ended.</summary>
    public const string GameEnded = "The game has ended.";

    /// <summary>Fallback when no more specific guidance is available.</summary>
    public const string Refused = "That can't be done right now.";
    public const string PaymentRefused = "That payment didn't work. Check your mana sources and try again.";

    /// <summary>A reversal (CR 734.1).</summary>
    public const string Reversed = "That action could not be completed.";

    /// <summary>The end of a shared game the engine failed in.</summary>
    public const string Fault = "The game stopped with an error. The details are in the host's log.";

    // A rule citation says nothing about visibility. Even a single line can name a card
    // in a library (CR 401.2) or include an exception message. Only return fixed text.
    public static string? Rejection(GameCommand command, string? reason) => reason switch
    {
        null => null,
        GameEnded => GameEnded,
        _ when command is ChooseManaCommand => PaymentRefused,
        _ when command is DeclareAttackersCommand => "Check your attackers and attack requirements (CR 508.1d).",
        _ when command is DeclareBlockersCommand => "Check your blockers and block requirements (CR 509.1c).",
        _ when command is ChooseCardNameCommand name && reason == $"'{name.Name}' is not the name of a nonland card."
            => "That is not the name of a nonland card.",
        _ when command is ChooseCardNameCommand name && reason == $"'{name.Name}' is not the name of a card."
            => "No card has that name.",
        _ when command is ChooseTargetsCommand => "Choose from the targets offered for this effect (CR 601.2c).",
        _ => Refused,
    };

    public static string Notice(PromptDto prompt) =>
        prompt.ProposedAttackers != null || prompt.ProposedBlockers != null
            ? "Review the proposed declaration and any cost that was not paid (CR 734.1)."
            : Reversed;
}
