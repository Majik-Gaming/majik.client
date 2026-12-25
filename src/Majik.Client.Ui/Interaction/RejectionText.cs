using System.Text.RegularExpressions;

namespace Majik.Client.Ui.Interaction;

/// <summary>Makes an engine refusal readable: ids it mentions become the names on screen.</summary>
public static partial class RejectionText
{
    [GeneratedRegex(@"\b(?:instance\s+)?([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\b")]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"^[A-Z][A-Za-z]*Command\s+")]
    private static partial Regex CommandPrefix();

    /// <summary>"Not allowed: ..." with the command name dropped and each id the viewer can name
    /// replaced by that name (one nobody can name becomes "an unknown object"); null when there
    /// is no refusal.</summary>
    public static string? For(string? reason, Func<Guid, string?> nameOf)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;
        var text = CommandPrefix().Replace(reason.Trim(), "");
        text = GuidPattern().Replace(text, m =>
            Guid.TryParse(m.Groups[1].Value, out var id) && nameOf(id) is { Length: > 0 } name ? name : "an unknown object");
        return $"Not allowed: {char.ToUpperInvariant(text[0])}{text[1..]}";
    }

    /// <summary>A prompt's notice (CR 734.1: the player's last action was reversed and why), with
    /// ids replaced by names; null when there is none.</summary>
    public static string? Notice(string? notice, Func<Guid, string?> nameOf)
    {
        if (string.IsNullOrWhiteSpace(notice)) return null;
        var text = GuidPattern().Replace(notice.Trim(), m =>
            Guid.TryParse(m.Groups[1].Value, out var id) && nameOf(id) is { Length: > 0 } name ? name : "an unknown object");
        return $"Taken back: {char.ToUpperInvariant(text[0])}{text[1..]}";
    }
}
