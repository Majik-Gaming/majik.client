using Majik.Client.Session;

namespace Majik.Client.Presentation.Match;

/// <summary>The lines written by the game-over screen. Online exports contain only the seat's
/// game log and a summary. Local replay options and diagnostic text stay out of them.</summary>
public static class GameLogExport
{
    public static IEnumerable<string> Lines(LocalGameOptions options, bool online, EndedMessage ended,
        string? safetyNet, IReadOnlyList<LogEntry> log)
    {
        if (online)
        {
            yield return $"Online game: {ended.Outcome}";
            if (safetyNet != null) yield return "The game stopped making progress.";
        }
        else
        {
            var others = string.Join('+', options.OtherDecks.Select((deck, i) => options.OtherList(i)?.Name ?? deck));
            yield return $"{options.PlayerList?.Name ?? options.PlayerDeck} against {others}, seed {options.Seed}: {ended.Outcome}";
            if (ended.FaultText is { } fault) yield return "Fault: " + fault;
            if (safetyNet != null) yield return "Loop safety net: " + safetyNet;
        }
        foreach (var entry in log) yield return $"[{entry.Seq}] {entry.Text}";
    }
}
