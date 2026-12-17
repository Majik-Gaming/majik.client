using System.Text.RegularExpressions;

namespace Majik.Client.Session.Online;

/// <summary>
/// What a shared game says in place of engine text that may be an exception's own (#340): such text
/// stays on the host, in its diagnostics.
/// </summary>
internal static partial class GuestText
{
    /// <summary>The host's refusal of a command the guest sent after the game ended.</summary>
    public const string GameEnded = "The game has ended.";

    /// <summary>A refusal of a guest's command whose reason is not one the engine wrote for a player.</summary>
    public const string Refused = "That can't be done right now.";

    /// <summary>A reversal (CR 732.1) whose reason is not one the engine wrote for a player.</summary>
    public const string Reversed = "That action could not be completed.";

    /// <summary>The end of a shared game the engine failed in.</summary>
    public const string Fault = "The game stopped with an error. The details are in the host's log.";

    [GeneratedRegex(@"\bCR \d{3}(\.\d+[a-z]?)?\b")]
    private static partial Regex RuleCitation();

    public static string? Rejection(string? reason) =>
        reason is null or GameEnded || IsRulesText(reason) ? reason : Refused;

    public static string? Notice(string? notice) => notice is null || IsRulesText(notice) ? notice : Reversed;

    /// <summary>The engine's rules reasons cite their rule; only those, on one line, go to the guest.</summary>
    private static bool IsRulesText(string text) =>
        RuleCitation().IsMatch(text) && !text.Contains('\n') && !text.Contains("Exception", StringComparison.Ordinal);
}
