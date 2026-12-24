using System.Text.Json.Nodes;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>
/// Pool cards through every preview and the scaled table cards, at each window size: no preview's
/// layout may fail to settle. A pull request shows the cards chosen by shape
/// (<c>PreviewSweepSet</c>); <c>MAJIK_PREVIEW_SWEEP=all</c> (the scheduled and manual runs) shows the
/// whole pool. Cards whose name or rules text is not all drawn are written to the output, and do not
/// fail the run (the long names are a known defect with its own item).
/// </summary>
public sealed class PreviewSweepScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private const int Batch = 100;

    // Fewer is a sweep that shows too little to mean anything: the pool only grows.
    private const int LeastShapes = 400;
    private const int LeastPool = 30_000;

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1440x900")]
    [InlineData("1920x1080")]
    [InlineData("2560x1440")]
    public void EveryCard_InEveryPreview_Settles(string size)
    {
        var set = Environment.GetEnvironmentVariable("MAJIK_PREVIEW_SWEEP") == "all" ? "all" : "shapes";
        using var app = Launch(new() { Board = "35e-fan-search-sixty-cards-end", Size = size, Headless = true });
        var unsettled = new List<string>();
        var cut = new List<string>();
        var request = new JsonObject { ["set"] = set, ["count"] = Batch };
        while (true)
        {
            // A layout that never settles without changing its frame's height gets no reply: the
            // failure carries the client's last lines, the last of them the card.
            JsonObject reply;
            try { reply = app.Call("sweep", request, TimeSpan.FromSeconds(120)); }
            // No reply, or the client died of a loop that grows without end.
            catch (Exception e) { throw new ScenarioFailure($"the client stopped answering at {size} on the card {Client.LastSwept}: {e.Message}"); }
            unsettled.AddRange(reply["unsettled"]!.AsArray().Select(c => (string)c!));
            cut.AddRange(reply["cut"]!.AsArray().Select(c => (string)c!));
            unsettled.Should().BeEmpty($"at {size} every preview's layout settles");
            ((int)reply["total"]!).Should().BeGreaterThanOrEqualTo(set == "all" ? LeastPool : LeastShapes, $"the {set} sweep shows its cards");
            if ((int)reply["done"]! == (int)reply["total"]!)
            {
                ((int)reply["most"]!).Should().BePositive("a preview that never changes its frame is not being measured");
                Output.WriteLine($"{size}: {(int)reply["total"]!} cards ({set}), at most {(int)reply["most"]!} frame changes for one");
                break;
            }
            request = new JsonObject { ["count"] = Batch };
        }
        foreach (var by in cut.Select(c => c.Split('\t')).GroupBy(c => (What: c[0], Surface: c[1])))
        {
            var names = by.Select(c => c[2]).ToList();
            // The report folder has every name; the output a few of them.
            var what = by.Key.What == "small name" ? "name under 9 px" : $"{by.Key.What} not all drawn";
            var line = $"{size}: {what}, {by.Key.Surface}: {names.Count} cards, such as {string.Join("; ", names.Take(5))}";
            // The long "Front // Back" names and this one are known (project item 355255833); any other is new.
            var other = by.Key.What == "name" ? names.Where(n => !n.Contains(" // ", StringComparison.Ordinal) && n != "Ratonhnhak\u00e9\ua789ton").ToList() : [];
            if (other.Count > 0) line += $"; NOT a known long name: {string.Join("; ", other)}";
            Output.WriteLine(line);
        }
        if (Environment.GetEnvironmentVariable("MAJIK_PREVIEW_SWEEP_REPORT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, $"cut-{size}.tsv"), cut.Order(StringComparer.Ordinal));
        }
    }
}
