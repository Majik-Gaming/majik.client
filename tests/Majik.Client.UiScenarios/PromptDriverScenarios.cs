using System.Text.Json.Nodes;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Client.Ui.Scenario;
using Majik.Client.UiScenarios.Driver;
using Majik.Core.Players.Agents;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

public sealed class PromptDriverScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    [UiScenarioTheory]
    [InlineData("mouse")]
    [InlineData("keyboard")]
    public void Ponder_ReversesIdenticalCardsThroughTheOrderWindow(string input)
    {
        using var app = Launch(new() { Position = "look-ponder" }, $"ponder-order-{input}");
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && IsMain(s.Phase));
        app.Hand.Card("Ponder").Click();
        app.PassUntil(s => s.PromptKind == "Choice");

        app.Call("drive-order", new JsonObject { ["input"] = input, ["sameLabel"] = "Island" });
        app.State.Commands.Should().ContainSingle(c => c.StartsWith("Choice ", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void EveryPromptModelSurfaceAndChoiceKind_HasAnAnswerThroughTheScreen()
    {
        using var app = Launch(new() { Board = Boards.DamageDivision, AutoPayMana = false });
        var cases = app.Call("driver-prompt-cases")["cases"]!.AsArray().Select(x => x!.AsObject()).ToList();
        var models = typeof(PromptModel).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(PromptModel)) && !t.IsAbstract && t != typeof(UnknownPrompt))
            .Select(t => t.Name);
        const string missing = "each needs a scripted board the client can answer (DemoBoards.Scenes, forScenario) " +
            "and a way to answer it through the screen (UiDriver.Plan)";
        cases.Select(c => (string)c["model"]!).Distinct().Should().BeEquivalentTo(models, missing);
        cases.Select(c => (string)c["surface"]!).Distinct().Should().BeEquivalentTo(
            Enum.GetValues<PromptSurface>().Where(s => s != PromptSurface.Unknown).Select(s => s.ToString()), missing);
        cases.Select(c => (string?)c["kind"]).OfType<string>().Distinct().Should().BeEquivalentTo(Enum.GetNames<ChoiceKind>(), missing);

        foreach (var fixture in cases)
        {
            Output.WriteLine(fixture.ToJsonString());
            app.Call("board", new JsonObject { ["name"] = (string)fixture["board"]! });
            var drive = () => app.Call("drive-shown-prompt");
            drive.Should().NotThrow("UiDriver.Plan has to answer {0} (board {1}) through the screen",
                (string)fixture["model"]!, (string)fixture["board"]!);
        }
    }

    [UiScenarioTheory]
    [InlineData("mouse", "Eidolon of the Great Revel")]
    [InlineData("keyboard", "Wear")]
    public void CardName_IsAnsweredWithASeenOrTypedName(string input, string name)
    {
        using var app = Launch(new() { Board = "40-name-1-seen" });
        app.Call("drive-shown-prompt", new JsonObject { ["input"] = input, ["name"] = name });
        app.State.Commands.Should().ContainSingle(c => c.Contains(name, StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void CardName_WithoutSeenNames_CanBeAnsweredThroughSearch()
    {
        using var app = Launch(new() { Board = "card-name-unseen" });
        app.Call("drive-shown-prompt", new JsonObject { ["input"] = "keyboard" });
        app.Commands.Should().ContainSingle(c => c.StartsWith("ChooseCardName ", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void CardName_OneClickHighlightsAndADoubleClickChooses()
    {
        using var app = Launch(new() { Board = "40-name-1-seen" });
        var row = new Selector { Button = "Card Goblin Guide" };
        app.Act("click", row);
        app.Modal.Row("choose-card-name").Node.Name.Should().Be("Choose Goblin Guide");
        app.Commands.Should().BeEmpty();
        app.Act("click", row, new JsonObject { ["double"] = true });
        app.Commands.Should().ContainSingle(c => c.Contains("Goblin Guide", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void CardName_SignsTypedOnTheResultListChooseNothing()
    {
        using var app = Launch(new() { Board = "40-name-1-seen" });
        app.Act("click", new Selector { Button = "Card Goblin Guide" });
        app.Keyboard.Press("Plus").Press("Minus");
        app.WaitUntilIdle();
        app.Commands.Should().BeEmpty();
    }

    [UiScenarioFact]
    public void CardName_ShowTable_LeavesTheTableToLookAt()
    {
        using var app = Launch(new() { Board = "40-name-1-seen", Size = "1280x720" });
        app.Button("Show table").Click();
        app.WaitUntilIdle();
        app.Board.Top.Hover();
        app.WaitUntilIdle();
        app.State.Preview.Should().NotBeNull();
        app.Commands.Should().BeEmpty();
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void ChosenNames_SideBySide_DoNotRunIntoEachOther(string size)
    {
        using var app = Launch(new() { Board = "40-name-5-chosen", Size = size });
        app.Layout.ShouldBeClean();
    }

    [UiScenarioFact]
    public void CardName_KeepsTypingLocalAndPreservesThePromptAfterARefusal()
    {
        using var app = Launch(new() { Board = "40-name-1-seen" });
        app.Type("Goblin Guide");
        app.Keyboard.Space();
        app.WaitUntilIdle();
        app.Modal.Row("choose-card-name").Node.Name.Should().Be("Choose Goblin Guide");
        app.Commands.Should().BeEmpty();

        app.Type("Island", replace: true);
        app.WaitUntilIdle();
        app.Texts.Should().Contain("Island is a land. Choose a nonland card name.");
        app.Keyboard.Enter();
        app.Commands.Should().BeEmpty();

        app.Type("Definitely No Such Card", replace: true);
        app.WaitUntilIdle();
        app.Texts.Should().Contain("No card has that name.");
        app.Keyboard.Escape();
        app.Texts.Should().Contain("Names seen in this game");
        app.Commands.Should().BeEmpty();

        app.Button("Show table").Click();
        app.Texts.Should().NotContain("Names seen in this game");
        app.Button("Return to choice").Click();
        app.Keyboard.Press("PageDown");
        app.Modal.Row("choose-card-name").Node.Name.Should().Be("Choose Lightning Bolt");

        app.Call("refuse-next", new JsonObject { ["reason"] = "The engine refused that name." });
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.Texts.Should().Contain("Not allowed: The engine refused that name.");
        app.Modal.Row("choose-card-name").Node.Name.Should().Be("Choose Lightning Bolt");
        app.Keyboard.Press("PageUp").Enter();
        app.Commands.Should().HaveCount(2).And.Contain(c => c.Contains("Eidolon of the Great Revel"));
    }

    [UiScenarioFact]
    public void DamageWindow_ReentersTwiceAndKeepsFitting()
    {
        using var app = Launch(new() { Board = Boards.DamageDivision });
        var refits = (int)app.Call("reattach-damage-window")["refits"]!;

        var (exitCode, printed) = Client.QuitAndWait(TimeSpan.FromSeconds(30));
        printed.Should().NotContain(line => line.StartsWith("ERROR:", StringComparison.Ordinal));
        exitCode.Should().Be(0);
        refits.Should().Be(2);
    }
}
