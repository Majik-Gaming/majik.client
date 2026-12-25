using FluentAssertions;
using Majik.Client.Session.Scripting;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>One click never spends another permanent when casting (CR 601.2h) or activating
/// (station CR 702.184, crew 702.122, mana abilities 605.1a), even with no choice of payment.</summary>
public sealed class OneClickScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    [UiScenarioTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeadlyDispute_ByKeyboard_OnlyASecondEnterCasts(bool autoPay)
    {
        using var app = Start(OneClickPosition.OneVictim, "1280x720", $"cast-keys-{autoPay}", autoPay);
        var before = app.State;
        var spell = app.Hand.Card(OneClickPosition.Dispute);
        spell.Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.Modal.Row("cast:normal").Should().BeEnabled();
        NothingSpent(app);
        app.State.PromptSeq.Should().Be(before.PromptSeq);
        app.Keyboard.Escape();
        app.WaitUntilIdle();
        app.Modal.Row("cast:normal").Should().NotExist();
        app.State.PromptSeq.Should().Be(before.PromptSeq);
        NothingSpent(app);

        spell.Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.Keyboard.Enter();
        if (!autoPay)
        {
            app.WaitForPrompt("PayMana");
            app.Keyboard.Press("Space");
        }
        app.WaitForPrompt("Priority");
        app.State.You.Graveyard.Should().Contain(OneClickPosition.Creature);
    }

    [UiScenarioTheory]
    [InlineData("1024x640")]
    [InlineData("1600x640")]
    public void LavaDart_DoubleClickInTheGraveyardFan_DoesNotChooseFlashback(string size)
    {
        using var app = Start(OneClickPosition.Flashback, size, $"cast-flashback-{size}");
        var before = app.State;
        app.Pile("Grave").Click();
        app.WaitUntilIdle();
        var spell = app.Fan.Card(OneClickPosition.Dart);
        spell.Hover();
        app.WaitUntilIdle();

        // At the minimum window height the top of the raised card reaches a centred sheet's row.
        var rect = spell.Node.Rect;
        app.Tap(rect.CentreX, rect.Y + rect.Height * 0.12f);
        app.WaitUntilIdle();
        var row = app.Modal.Row("cast:flashback");
        row.Should().BeEnabled();
        app.Screen.Capture($"cast-flashback-{size}-first-click");
        app.Layout.ShouldBeClean();
        app.State.PromptSeq.Should().Be(before.PromptSeq);
        app.ClickAgain();
        app.WaitUntilIdle();
        app.State.PromptSeq.Should().Be(before.PromptSeq);
        row.Should().NotExist();
        app.State.You.Battlefield.Should().Equal(before.You.Battlefield);
        app.State.You.Graveyard.Should().Equal(before.You.Graveyard);
    }

    private ClientApp Start(string position, string size, string name, bool autoPay = true)
    {
        var app = Launch(new ScenarioOptions { Position = position, Seed = 1, Size = size, FullControl = true, AutoPayMana = autoPay }, name);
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
    [InlineData(true)]
    [InlineData(false)]
    public void DeadlyDispute_OnlyOneCreature_WaitsForTheRow(bool autoPay)
    {
        using var app = Start(OneClickPosition.OneVictim, "1280x720", $"cast-one-{autoPay}", autoPay);
        var before = app.State;
        var spell = app.Hand.Card(OneClickPosition.Dispute);
        var row = app.Modal.Row("cast:normal");
        var rect = spell.Node.Rect;
        spell.Click();
        app.WaitUntilIdle();
        app.Screen.Capture($"cast-one-{autoPay}-first-click");
        Unspent();
        row.Should().BeEnabled();
        app.Texts.Should().Contain(t => t.Contains("Sacrifice an artifact or creature (Savannah Lions)", StringComparison.Ordinal));
        app.Layout.ShouldBeClean();
        app.Keyboard.Escape();
        Closed();

        spell.Click();
        app.WaitUntilIdle();
        ClickElsewhere(app, 1280, 720);
        Closed();

        spell.Click();
        app.Tap(rect.CentreX, rect.CentreY);
        Closed();

        spell.Click();
        app.WaitUntilIdle();
        row.Click();
        if (!autoPay)
        {
            app.WaitForPrompt("PayMana");
            app.State.You.Battlefield.Should().Contain(c => c.Name == OneClickPosition.Creature);
            app.Keyboard.Press("Space");
        }
        app.WaitForPrompt("Priority");
        app.State.You.Graveyard.Should().Contain(OneClickPosition.Creature);

        void Unspent()
        {
            var state = app.State;
            state.PromptSeq.Should().Be(before.PromptSeq);
            state.You.Hand.Should().Equal(before.You.Hand);
            state.You.Battlefield.Should().Equal(before.You.Battlefield);
            state.Stack.Should().BeEmpty();
        }

        void Closed()
        {
            app.WaitUntilIdle();
            row.Should().NotExist();
            Unspent();
        }
    }

    [UiScenarioTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeadlyDispute_TwoCreatures_ChoosingTheRowStillAsksWhich(bool autoPay)
    {
        using var app = Start(OneClickPosition.TwoVictims, "1280x720", $"cast-two-{autoPay}", autoPay);
        var before = app.State;
        app.Hand.Card(OneClickPosition.Dispute).Click();
        app.WaitUntilIdle();
        app.Screen.Capture($"cast-two-{autoPay}-first-click");
        app.State.PromptSeq.Should().Be(before.PromptSeq);
        app.State.You.Battlefield.Should().Equal(before.You.Battlefield);
        var row = app.Modal.Row("cast:normal");
        app.Texts.Should().Contain(t => t.Contains("Sacrifice an artifact or creature", StringComparison.Ordinal)
            && !t.Contains(OneClickPosition.Creature, StringComparison.Ordinal) && !t.Contains(OneClickPosition.OtherGoblin, StringComparison.Ordinal));
        row.Click();
        if (!autoPay)
        {
            app.WaitForPrompt("PayMana");
            app.Keyboard.Press("Space");
        }
        app.WaitForPrompt("Choice");
        app.State.You.Battlefield.Count(c => c.IsCreature).Should().Be(2);
    }

    [UiScenarioFact]
    public void Fireblast_OnlyTheAlternativeIsPayable_AsksBeforeTakingBothMountains()
    {
        using var app = Start(OneClickPosition.Alternative, "1280x720", "cast-alternative");
        app.Hand.Card(OneClickPosition.Blast).Click();
        app.WaitUntilIdle();
        app.Screen.Capture("cast-alternative-first-click");
        app.Modal.Row("cast:normal").Should().NotExist();
        app.Modal.Row("cast:alternative").Should().BeEnabled();
        app.Texts.Should().Contain(t => t.Contains("sacrifice two Mountains", StringComparison.OrdinalIgnoreCase));
        app.Keyboard.Escape();
        app.WaitUntilIdle();
        app.State.You.Battlefield.Count(c => c.Name == "Mountain" && !c.Tapped).Should().Be(2);
        app.State.You.Hand.Should().Contain(c => c.Name == OneClickPosition.Blast);
    }

    [UiScenarioFact]
    public void ASpellWithOnlyManaToPay_StillCastsOnOneClick()
    {
        using var app = Start(OneClickPosition.OneVictim, "1280x720", "cast-ordinary", autoPay: false);
        app.Hand.Card(OneClickPosition.Ordinary).Click();
        app.WaitForPrompt("PayMana");
        app.Modal.Row("cast:normal").Should().NotExist();
    }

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
