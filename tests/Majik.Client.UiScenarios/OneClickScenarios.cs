using FluentAssertions;
using Majik.Client.Session.Scripting;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>One click never spends another permanent (station CR 702.184, crew 702.122, "sacrifice a creature:
/// add mana" 605.1a), by mouse (and by keys where the permanent takes focus) in real games with exactly one other permanent to take.</summary>
public sealed class OneClickScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private ClientApp Start(string position, string size, string name)
    {
        var app = Launch(new ScenarioOptions { Position = position, Seed = 1, Size = size, FullControl = true }, name);
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Priority" && s.YourTurn && s.Stack.Count == 0 && IsMain(s.Phase));
        return app;
    }

    private static void NothingSpent(ClientApp app, string creature = OneClickPosition.Creature)
    {
        app.State.You.Battlefield.Should().Contain(c => c.Name == creature && !c.Tapped);
        app.State.Stack.Should().BeEmpty();
    }

    // Empty table above your side, right of the middle.
    private static void ClickElsewhere(ClientApp app, int width, int height) => app.Tap(width * 0.7f, height * 0.25f);

    [UiScenarioTheory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public void TheFirstClickSpendsNothing_AndEscapeOrAClickElsewhereCancels(int width, int height)
    {
        var size = $"{width}x{height}";
        using var app = Start(OneClickPosition.Ship, size, $"one-click-{size}");
        foreach (var source in new[] { OneClickPosition.Frigate, OneClickPosition.Vehicle, OneClickPosition.Altar })
        {
            app.Board.Card(source).Click();
            app.WaitUntilIdle();
            NothingSpent(app);
            app.Screen.Capture($"one-click-{size}-{source.Split(' ')[^1].ToLowerInvariant()}-menu");
            app.Keyboard.Escape();
            app.WaitUntilIdle();
            NothingSpent(app);

            app.Board.Card(source).Click();
            app.WaitUntilIdle();
            ClickElsewhere(app, width, height);
            app.WaitUntilIdle();
            NothingSpent(app);
        }
        app.Layout.ShouldBeClean();
    }

    // The second click of a double click lands on the card, beside the menu: it closes the menu and picks nothing.
    [UiScenarioFact]
    public void ADoubleClick_ChoosesNothing()
    {
        using var app = Start(OneClickPosition.Ship, "1280x720", "one-click-double");
        var frigate = app.Board.Card(OneClickPosition.Frigate).Node.Rect;
        app.Board.Card(OneClickPosition.Frigate).Click();
        app.Tap(frigate.CentreX, frigate.CentreY);
        app.WaitUntilIdle();

        NothingSpent(app);
        app.Nodes().Should().NotContain(n => n.Tag != null && n.Tag.StartsWith("ability:", StringComparison.Ordinal));
    }

    [UiScenarioFact]
    public void ChoosingTheRow_Stations()
    {
        using var app = Start(OneClickPosition.Ship, "1280x720", "one-click-station");
        app.Board.Card(OneClickPosition.Frigate).Click();
        app.WaitUntilIdle();
        NothingSpent(app);
        app.Keyboard.Press("1");
        app.PassUntil(s => s.PromptKind == "Priority" && s.Stack.Count == 0);

        app.State.You.Battlefield.Should().Contain(c => c.Name == OneClickPosition.Creature && c.Tapped);
    }

    [UiScenarioFact]
    public void ByKeyboard_TheMenuOpensFirst_AndEscapeSpendsNothing()
    {
        using var app = Start(OneClickPosition.Ship, "1280x720", "one-click-keys");
        // A permanent with only mana abilities (the altar) is not in the keyboard's ring at priority.
        foreach (var source in new[] { OneClickPosition.Frigate, OneClickPosition.Vehicle })
        {
            app.Board.Card(source).Focus();
            app.Keyboard.Enter();
            app.WaitUntilIdle();
            NothingSpent(app);
            app.Keyboard.Escape();
            app.WaitUntilIdle();
            NothingSpent(app);
        }
        app.Board.Card(OneClickPosition.Frigate).Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.Keyboard.Enter();
        app.PassUntil(s => s.PromptKind == "Priority" && s.Stack.Count == 0);

        app.State.You.Battlefield.Should().Contain(c => c.Name == OneClickPosition.Creature && c.Tapped, "the chosen row stations");
    }

    [UiScenarioTheory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public void ALoneSacrificeForMana_AsksFirst(int width, int height)
    {
        var size = $"{width}x{height}";
        using var app = Start(OneClickPosition.Goblins, size, $"one-click-goblins-{size}");
        app.Board.Card(OneClickPosition.Prospector).Click();
        app.WaitUntilIdle();
        NothingSpent(app, OneClickPosition.OtherGoblin);
        app.Screen.Capture($"one-click-{size}-prospector-menu");
        ClickElsewhere(app, width, height);
        app.WaitUntilIdle();
        NothingSpent(app, OneClickPosition.OtherGoblin);

        app.Layout.ShouldBeClean();
    }

    // Choosing sources at a payment (CR 601.2g): a click only chooses, the payment button spends.
    [UiScenarioFact]
    public void PayingByClicks_NeverSacrificesOnOneClick()
    {
        using var app = Start(OneClickPosition.Ship, "1280x720", "one-click-payment");
        app.Hand.Card(OneClickPosition.Spell).Click();
        app.WaitForPrompt("PayMana");
        app.Screen.Capture("one-click-payment");
        NothingSpentWhilePaying(app);

        app.Board.Card(OneClickPosition.Altar).Click();
        app.WaitUntilIdle();
        NothingSpentWhilePaying(app);
        app.Board.Card(OneClickPosition.Land).Click();
        app.WaitUntilIdle();
        NothingSpentWhilePaying(app);
        app.Keyboard.Escape();
        app.WaitForPrompt("Priority");
        NothingSpent(app);
    }

    private static void NothingSpentWhilePaying(ClientApp app) =>
        app.State.You.Battlefield.Should().Contain(c => c.Name == OneClickPosition.Creature && !c.Tapped);

    [UiScenarioFact]
    public void ALandStillTapsAtOneClick()
    {
        using var app = Start(OneClickPosition.Ship, "1280x720", "one-click-land");
        app.Board.Card(OneClickPosition.Land).Click();
        app.WaitUntilIdle();

        app.State.You.Battlefield.Should().ContainSingle(c => c.Name == OneClickPosition.Land && c.Tapped);
    }
}
