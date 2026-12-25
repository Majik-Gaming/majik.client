using FluentAssertions;
using Majik.Client.Session.Scripting;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>Station (CR 702.184, 722) by clicks in real games, at two seats and at a table of four: the creature is
/// picked and the pick cancelled on the board, the levels and the charge count follow, and the ship shows power and
/// toughness once it is a creature.</summary>
public sealed class StationScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    [UiScenarioTheory]
    [InlineData(StationPosition.Duel, "1280x720")]
    [InlineData(StationPosition.Duel, "1920x1080")]
    [InlineData(StationPosition.Table, "1280x720")]
    [InlineData(StationPosition.Table, "1920x1080")]
    public void AShipIsStationedUntilItIsACreature(string position, string size)
    {
        using var app = Launch(new ScenarioOptions { Position = position, Seed = 1, Size = size, FullControl = true },
            $"{position}-{size}");
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && s.Stack.Count == 0 && IsMain(s.Phase));
        app.Screen.Capture($"{position}-{size}-0-start");
        app.Layout.ShouldBeClean();

        // In hand, in the graveyard and enlarged: no power or toughness, the box on its symbol's line.
        app.Hand.Card(StationPosition.InHand).PointAt(0.1f, 0.2f);
        app.Screen.Capture($"{position}-{size}-0-hand");
        app.Pile("Grave").Click();
        app.Fan.Card(StationPosition.InGraveyard).Hover();
        app.Screen.Capture($"{position}-{size}-0-graveyard");
        app.Keyboard.Escape();
        app.Board.Card(StationPosition.Ship).Hover();
        app.Screen.Capture($"{position}-{size}-0-enlarged");

        // The ship's row chosen, the pick cancelled, nothing tapped.
        ChooseStation(app, StationPosition.Ship);
        app.Screen.Capture($"{position}-{size}-1-pick");
        app.Layout.ShouldBeClean();
        app.Modal.Row("cancel-cast").Click();
        app.WaitForPrompt("Priority");
        app.State.You.Battlefield.Should().NotContain(c => c.Tapped);

        Station(app, StationPosition.Small);
        app.Screen.Capture($"{position}-{size}-2-two");
        Station(app, StationPosition.Big);
        Station(app, StationPosition.Middle);
        app.Screen.Capture($"{position}-{size}-3-eleven");
        // One creature left: the engine asks nothing.
        Station(app, StationPosition.Last);
        app.Screen.Capture($"{position}-{size}-4-creature");
        app.Layout.ShouldBeClean();

        // Nothing left to tap: the menu opens and names Station, greyed, with the engine's reason.
        app.Board.Card(StationPosition.Ship).Click();
        app.WaitUntilIdle();
        app.Texts.Should().Contain(t => t.Contains("Station: put charge counters", StringComparison.Ordinal));
        app.Texts.Should().Contain("Tap another creature");
        app.Screen.Capture($"{position}-{size}-5-menu");
    }

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1920x1080")]
    public void TheLevels_SitClearOfACommandersCrownAndAPileCount(string size)
    {
        using var app = Launch(new ScenarioOptions { Position = StationPosition.Marks, Seed = 1, Size = size, FullControl = true },
            $"{StationPosition.Marks}-{size}");
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && s.Stack.Count == 0 && IsMain(s.Phase));
        app.Screen.Capture($"{StationPosition.Marks}-{size}-0-tiles");
        app.Layout.ShouldBeClean();

        // The commander as a creature (10 charge counters): a whole card, with the crown and the plaque.
        foreach (var creature in new[] { StationPosition.Big, StationPosition.Middle, StationPosition.Small })
            Station(app, creature, StationPosition.CommanderShip);
        app.Screen.Capture($"{StationPosition.Marks}-{size}-1-creature");
        app.Layout.ShouldBeClean();
    }

    // The first click opens the menu (its cost taps another creature); the key picks its one row.
    private static void ChooseStation(ClientApp app, string ship)
    {
        app.Board.Card(ship).Click();
        app.WaitUntilIdle();
        app.Keyboard.Press("1");
        app.WaitUntilIdle();
    }

    private static void Station(ClientApp app, string creature, string ship = StationPosition.Ship)
    {
        ChooseStation(app, ship);
        if (app.State.PromptKind == "Choice")
        {
            app.Modal.Card(creature).Click();
            app.Modal.Button("Confirm").Click();
        }
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && s.Stack.Count == 0);
    }
}
