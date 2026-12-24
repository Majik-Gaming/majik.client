using Majik.Client.Ui.Scenario;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>The hand at priority, by a pointer that travels: the card pointed at is the one held, the
/// one the preview names and the one a click takes, at every hand size.</summary>
public sealed class HandPointerScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    // Without a renderer: a sweep is hundreds of frames, minutes each on CI's software renderer.
    private static ScenarioOptions Hand(int cards, string size, bool headless = true) =>
        new() { Position = $"large-hand-{cards}", Seed = 1, FullControl = true, Size = size, Headless = headless };

    private static void ToPriority(ClientApp app)
    {
        app.Mulligan.Keep();
        // The main phase, where the lands in hand can be played (and so sit higher).
        app.PassUntil(s => s.PromptKind == "Priority" && IsMain(s.Phase));
    }

    // Away from the hand, over the battlefield, so the fan is at rest when its points are read.
    private static void Park(ClientApp app) => app.PointerTo(5, 5);

    // Card by card across the hand without leaving it. Every card that is not the one aimed at is
    // recorded, so one run measures the whole hand.
    private static void Sweep(ClientApp app, bool leftToRight, float across, float down, List<string> wrong)
    {
        Park(app);
        var points = app.HandPoints(across, down);
        var names = points.ToDictionary(p => p.Id, p => p.Name);
        string Name(Guid? id) => id is { } g && names.TryGetValue(g, out var n) ? $"{n} ({points.ToList().FindIndex(p => p.Id == g) + 1})" : "nothing";
        foreach (var point in leftToRight ? points : points.Reverse())
        {
            app.PointerTo(point.X, point.Y);
            var held = app.State;
            app.RightClickAgain();
            var clicked = app.State.Clicked;
            if (held.Hovered != point.Id || held.Previewed != point.Id || held.Preview != point.Name || clicked != point.Id
                || !held.Ringed.Contains(point.Id))
                wrong.Add($"{(leftToRight ? "L>R" : "R>L")} across {across} down {down}: aimed {Name(point.Id)}, held {Name(held.Hovered)}, preview {Name(held.Previewed)}, click {Name(clicked)}");
        }
    }

    // One hand per window size: CI runs every scenario, so they are few.
    [UiScenarioTheory]
    [InlineData(7, "1280x720")]
    [InlineData(16, "1440x900")]
    [InlineData(20, "1920x1080")]
    public void EveryCardIsTheOnePointedAt(int cards, string size)
    {
        using var app = Launch(Hand(cards, size), $"{size}-{cards}");
        ToPriority(app);
        app.State.You.Hand.Should().HaveCount(cards);

        var wrong = new List<string>();
        Sweep(app, true, 0.2f, 0.08f, wrong);
        Sweep(app, true, 0.8f, 0.55f, wrong);
        Sweep(app, false, 0.8f, 0.08f, wrong);
        Sweep(app, false, 0.2f, 0.55f, wrong);

        Output.WriteLine($"{size}, {cards} cards: {wrong.Count} of {4 * cards} points wrong");
        wrong.Should().BeEmpty($"the pointer, the preview and the click agree at {size} with {cards} cards ({wrong.Count} of {4 * cards} points wrong)");
    }

    // Travel card by card from the left, resting on each, as a player's hand does.
    private static IReadOnlyList<HandPoint> TravelTo(ClientApp app, int place, float down)
    {
        Park(app);
        var points = app.HandPoints(0.5f, down);
        foreach (var p in points.Take(place + 1)) app.PointerTo(p.X, p.Y);
        return points;
    }

    private static void AgreeOn(ClientApp app, Guid card)
    {
        var s = app.State;
        s.Hovered.Should().Be(card);
        s.Previewed.Should().Be(card);
        s.Ringed.Should().Contain(card);
        app.RightClickAgain();
        app.State.Clicked.Should().Be(card);
    }

    // The steps that played a Mountain when the card aimed at was the Air Elemental beside it.
    [UiScenarioFact]
    public void Sixteen_HighOnTheStrip_TheAirElementalIsNotTheMountainBesideIt()
    {
        using var app = Launch(Hand(16, "1440x900", headless: false));
        ToPriority(app);

        app.State.You.Hand.Should().Contain(c => c.Name == "Mountain" && c.Highlight == "Playable");
        var points = TravelTo(app, 7, 0.15f);
        points[7].Name.Should().Be("Air Elemental");
        app.State.Preview.Should().Be("Air Elemental");
        app.Screen.Capture("hand-at-priority");
        app.Layout.ShouldBeClean();
        app.ClickAgain();

        app.State.Clicked.Should().Be(points[7].Id);
        app.WaitUntilIdle();
        app.State.You.Battlefield.Should().BeEmpty("the card pointed at cannot be cast yet, and no other card was played");
        app.State.You.Hand.Should().HaveCount(16);
    }

    // A card leaves the hand under a resting pointer: whatever lies there then is the card held.
    [UiScenarioFact]
    public void ALandPlayedUnderThePointer_TheCardThatMovesThereIsTheOneHeld()
    {
        using var app = Launch(Hand(16, "1440x900"));
        ToPriority(app);

        const int place = 6;
        var points = TravelTo(app, place, 0.3f);
        app.ClickAgain();
        app.WaitUntilIdle();
        app.State.You.Hand.Select(c => c.Id).Should().NotContain(points[place].Id, "a click plays the land pointed at");
        app.State.You.Battlefield.Should().ContainSingle();

        // The pointer has not moved: what is held is read before the click, which would update it.
        var resting = app.State;
        app.RightClickAgain();
        var under = app.State.Clicked!.Value;
        under.Should().NotBe(points[place].Id);
        resting.Hovered.Should().Be(under);
        resting.Previewed.Should().Be(under);
        resting.Ringed.Should().Equal(under);
    }

    // The keys' focus and the pointer are one held card: a second ring would leave Enter taking a
    // card other than the one previewed.
    [UiScenarioFact]
    public void APointerOverAnotherCard_TakesTheKeysFocusWithIt()
    {
        using var app = Launch(Hand(16, "1440x900"));
        ToPriority(app);
        Park(app);
        var points = app.HandPoints(0.5f, 0.3f);

        app.Hand.Card(points[0].Id).Focus();
        app.PointerTo(points[1].X, points[1].Y);
        app.State.Ringed.Should().Equal(points[1].Id);
        app.State.Previewed.Should().Be(points[1].Id);
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.State.Clicked.Should().Be(points[1].Id);
    }

    [UiScenarioFact]
    public void ByKeys_TheFocusedCardIsTheOneRingedPreviewedAndTaken()
    {
        using var app = Launch(Hand(16, "1440x900"));
        ToPriority(app);
        Park(app);
        var points = app.HandPoints(0.5f, 0.3f);

        foreach (var i in new[] { 0, 7, 8, 15 })
        {
            app.Hand.Card(points[i].Id).Focus();
            var s = app.State;
            s.Previewed.Should().Be(points[i].Id);
            s.Ringed.Should().Equal(points[i].Id);
        }
        app.Hand.Card(points[1].Id).Focus();
        app.Keyboard.Enter();
        app.WaitUntilIdle();
        app.State.Clicked.Should().Be(points[1].Id);
        app.State.You.Battlefield.Select(c => c.Id).Should().Equal(points[1].Id);
    }

    [UiScenarioFact]
    public void TheHiddenHandsRevealedCards_AreTheOnesPointedAt()
    {
        using var app = Launch(new ScenarioOptions { Board = Boards.OppHandAllRevealed, Size = "1280x720", Headless = true });
        var cards = app.Nodes().Where(n => n.Visible && n.Zone == "opphand").OrderBy(n => n.Rect.X).ToList();
        cards.Count.Should().BeGreaterThan(1);
        foreach (var card in cards.Concat(cards.AsEnumerable().Reverse()))
        {
            // Low: the top of each card hangs over the window's edge.
            app.PointerTo(card.Rect.X + card.Rect.Width * 0.25f, card.Rect.Y + card.Rect.Height * 0.8f);
            app.State.Previewed.Should().Be(card.Id);
            app.RightClickAgain();
            app.State.Clicked.Should().Be(card.Id);
        }
    }
}
