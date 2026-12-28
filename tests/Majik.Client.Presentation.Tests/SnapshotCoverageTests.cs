using System.Text.RegularExpressions;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Tests;

public class SnapshotCoverageTests
{
    private static readonly IReadOnlyDictionary<string, string> GameFieldsOutsideTheView = new Dictionary<string, string>
    {
        [nameof(GameStateDto.Format)] = "The game setup supplies the format for the deck and result screens.",
        [nameof(GameStateDto.Standing)] = "The session supplies final standings through its completion message.",
        [nameof(GameStateDto.MonarchPlayerId)] = "The table has no monarch marker yet (majik.client#326).",
        [nameof(GameStateDto.Attackers)] = "The table currently uses declaration events and combat prompts for combat arrows.",
    };

    [Fact]
    public void EverySnapshotPropertyIsReadByTheViewOrHasAnExplanation()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        const string builder = "src/Majik.Client.Presentation/Match/MatchViewBuilder.cs";
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, builder))) folder = folder.Parent;
        Assert.NotNull(folder);
        var source = File.ReadAllText(Path.Combine(folder.FullName, builder));
        var player = source.IndexOf("private static PlayerView Player(", StringComparison.Ordinal);
        var card = source.IndexOf("private static CardView Card(", StringComparison.Ordinal);

        Check<GameStateDto>(source[..card], "state", GameFieldsOutsideTheView);
        Check<PlayerDto>(source[player..card], "p", new Dictionary<string, string>());
    }

    private static void Check<T>(string source, string receiver, IReadOnlyDictionary<string, string> exceptions)
    {
        var properties = typeof(T).GetProperties().Select(p => p.Name).ToHashSet();
        var reads = Regex.Matches(source, $@"\b{receiver}\.(\w+)").Select(m => m.Groups[1].Value).ToHashSet();
        var missing = properties.Except(reads).Except(exceptions.Keys);
        var stale = exceptions.Keys.Where(name => reads.Contains(name) || !properties.Contains(name));
        Assert.True(!missing.Any() && !stale.Any(),
            $"{typeof(T).Name} missing: {string.Join(", ", missing)}. Stale exceptions: {string.Join(", ", stale)}.");
    }
}
