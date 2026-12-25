using System.Diagnostics;
using System.Runtime.CompilerServices;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios.Driver;

/// <summary>
/// Base of a UI scenario class: one client process per class (the fixture), tests run one after
/// another. Helpers here only click and read, like a player.
/// </summary>
[Collection(UiScenarioCollection.Name)]
[Trait("Category", "UiScenario")]
public abstract class ScenarioTest(ClientProcess client, ITestOutputHelper output) : IClassFixture<ClientProcess>
{
    protected ClientProcess Client { get; } = client;

    protected ITestOutputHelper Output { get; } = output;

    protected ClientApp Launch(ScenarioOptions options, [CallerMemberName] string test = "")
    {
        var sw = Stopwatch.StartNew();
        var app = ClientApp.Launch(Client, options, $"{GetType().Name}.{test}");
        var what = options.DeckSelect ? "deck select" : options.Board ?? $"{options.Deck} vs {options.OpponentDeck} seed {options.Seed}";
        Output.WriteLine($"launched {what} in {sw.Elapsed.TotalSeconds:0.0} s");
        return app;
    }

    /// <summary>Delete the temp folders a scenario gave its client, the client gone first: while it
    /// runs it may still write there (the deck builder saves a moment after a change), and a folder
    /// with a file open cannot be deleted. Call it after the last assertion on the files, so that a
    /// save the client had yet to make is never what an assertion reads. No scenario deletes a
    /// folder itself (<c>ScenarioFolderGuardTests</c>).</summary>
    protected void DeleteFolders(params string[] folders) => Delete(Client, folders);

    /// <summary><see cref="DeleteFolders"/>, for a fixture a test makes.</summary>
    internal static void Delete(ClientProcess client, params string[] folders)
    {
        if (!client.Stop())
            throw new TimeoutException($"the client did not end within 30 s of being killed, so nothing is deleted under it: {string.Join(", ", folders.Select(Path.GetFileName))}");
        foreach (var folder in folders) Directory.Delete(folder, recursive: true);
    }

    /// <summary>Lands that make mana on their own (no fetching), best first.</summary>
    private static readonly string[] PlainLands = ["Mountain", "Steam Vents", "Fiery Islet", "Thundering Falls", "Island", "Swamp", "Plains", "Forest"];

    /// <summary>
    /// Play the game forward the way a cautious player would (play a mana land each turn of yours,
    /// pass otherwise, keep the hand, no attacks, no blocks) until a settled priority prompt of
    /// yours in a main phase offers a playable card matching <paramref name="want"/>; returns it.
    /// </summary>
    protected static CardState PlayUntilPlayable(ClientApp app, Func<CardState, bool> want, int maxPrompts = 80)
    {
        var landTurn = -1;
        for (var i = 0; i < maxPrompts; i++)
        {
            var s = app.AcknowledgeReveals();
            if (s.Ended != null) throw app.Failed($"the game ended ({s.Ended}) before a wanted card was playable");
            switch (s.PromptKind)
            {
                case "Mulligan":
                    app.Button("Keep hand").Click();
                    break;
                case "Priority" when s.YourTurn && s.Stack.Count == 0 && IsMain(s.Phase):
                    if (s.You.Hand.FirstOrDefault(c => c.IsPlayable && want(c)) is { } card) return card;
                    var land = PlainLands.Select(n => s.You.Hand.FirstOrDefault(c => c.Name == n && c.IsPlayable)).FirstOrDefault(c => c != null);
                    if (land != null && landTurn != s.Turn)
                    {
                        landTurn = s.Turn;
                        app.Hand.Card(land.Id).Click();
                        break;
                    }
                    app.Primary.Click();
                    break;
                case "YesNo":
                    // Shock lands: pay 2 life to have it untapped (we want the mana).
                    app.Button("Pay 2 life").Click();
                    break;
                case "Choice" when s.PromptText?.StartsWith("Discard", StringComparison.Ordinal) == true:
                    DiscardInHand(app, s);
                    break;
                case "Priority":
                case "Attackers":
                case "Blockers":
                    // Pass; declare no attackers / no blockers (the big button with nothing chosen).
                    app.Primary.Click();
                    break;
                default:
                    throw app.Failed($"PlayUntilPlayable does not answer {s.PromptKind} prompts: {s.PromptText}");
            }
            app.WaitForPrompt(timeoutS: 60);
        }
        throw app.Failed($"no wanted card became playable within {maxPrompts} prompts");
    }

    /// <summary>Over seven cards at cleanup (CR 514.1, engine #3714): pick the discards in the hand,
    /// then confirm with the big button.</summary>
    protected static void DiscardInHand(ClientApp app, GameState s)
    {
        for (var k = 0; !s.PrimaryEnabled && k < 10; k++, s = app.State)
            app.Hand.At(k).Click();
        app.Primary.Click();
    }

    /// <summary>Damage a burn spell of the Prowess deck deals to one target (printed text).</summary>
    protected static int Damage(CardState spell) => spell.Name == "Lava Dart" ? 1 : 3;

    protected static bool IsMain(string? phase) => phase != null && phase.Contains("Main", StringComparison.OrdinalIgnoreCase);
}
