using Majik.Client.Ui.Layout;
using Majik.Client.Ui.Scenario;
using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>Picking cards in a large hand (the "large-hand" positions: a cleanup discard from 16 and
/// from 13 cards, CR 514.1, with several copies of one card): every click takes or gives back exactly
/// the card under the pointer, by a pointer that travels there and by keys.</summary>
public sealed class HandPickScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static ScenarioOptions Sixteen => new() { Position = "large-hand-16", Seed = 1, FullControl = true, Size = "1440x900" };

    private static ScenarioOptions Thirteen => new() { Position = "large-hand-13", Seed = 1, FullControl = true, Size = "1280x720" };

    private static void ToTheDiscard(ClientApp app)
    {
        app.Mulligan.Keep();
        app.PassUntil(s => s.PromptKind == "Choice");
    }

    // The hand, left to right as drawn.
    private static List<ScreenNode> Hand(ClientApp app) => app.Nodes()
        .Where(n => n.Visible && n.Kind == ScreenNodeKind.Card && n.Zone == "hand")
        .OrderBy(n => n.Rect.X + n.Rect.Width / 2).ToList();

    private static HashSet<Guid> Chosen(ClientApp app) => Hand(app).Where(n => n.Glow == "Chosen").Select(n => n.Id!.Value).ToHashSet();

    // Travel to the middle of the strip of card i that its right neighbour leaves in view, at a
    // height down the card, rest there, and click without moving.
    private static void PointAndClick(ClientApp app, int i, float down)
    {
        var hand = Hand(app);
        var card = hand[i];
        var right = i + 1 < hand.Count ? Math.Min(hand[i + 1].Rect.X, card.Rect.X + card.Rect.Width) : card.Rect.X + card.Rect.Width;
        var across = (right - card.Rect.X) / 2 / card.Rect.Width;
        app.Hand.Card(card.Id!.Value).PointAt(across, down);
        var state = app.State;
        state.Preview.Should().Be(card.Name, "the preview shows the card under the pointer");
        var preview = state.PreviewRect!.Value;
        Hand(app).Where(n => PreviewPlacement.Overlaps(n.Rect, preview)).Should().BeEmpty("the preview covers no card of the hand while picking");
        app.ClickAgain();
    }

    private static void PickEachByPointing(ClientApp app, IEnumerable<int> places, float down)
    {
        var order = Hand(app).Select(n => n.Id!.Value).ToList();
        var expected = new HashSet<Guid>();
        foreach (var i in places)
        {
            PointAndClick(app, i, down);
            expected.Add(order[i]);
            Chosen(app).Should().BeEquivalentTo(expected, $"the click was on card {i} of the hand");
            Hand(app).Select(n => n.Id!.Value).Should().Equal(order, "no card changes place while picking");
        }
        // And one given back, by the same click.
        var back = places.Skip(1).First();
        PointAndClick(app, back, down);
        expected.Remove(order[back]);
        Chosen(app).Should().BeEquivalentTo(expected, $"the second click on card {back} gives it back");
    }

    [UiScenarioFact]
    public void NineOfSixteen_LeftToRight_EachClickTakesTheCardPointedAt()
    {
        using var app = Launch(Sixteen);
        ToTheDiscard(app);
        Hand(app).Should().HaveCount(16);

        PickEachByPointing(app, [0, 1, 2, 3, 4, 5, 6, 7, 8], 0.45f);
        app.Screen.Capture("large-hand-picking");
        app.Layout.ShouldBeClean();
        PointAndClick(app, 1, 0.45f);
        app.Button("Discard 9").Click();
        app.WaitForPrompt("Priority");
        app.State.You.Hand.Should().HaveCount(7);
    }

    [UiScenarioFact]
    public void NineOfSixteen_RightToLeft_EachClickTakesTheCardPointedAt()
    {
        using var app = Launch(Sixteen);
        ToTheDiscard(app);

        PickEachByPointing(app, [15, 14, 13, 12, 11, 10, 9, 8, 7], 0.15f);
    }

    [UiScenarioFact]
    public void FiveOfThirteen_AtHd_EveryOtherCard_AndTheirNeighbours()
    {
        using var app = Launch(Thirteen);
        ToTheDiscard(app);
        Hand(app).Should().HaveCount(13);

        PickEachByPointing(app, [4, 5, 6, 12, 0], 0.5f);
    }

    [UiScenarioFact]
    public void NineOfSixteen_ByTheDriverClicks_AndOneGivenBack()
    {
        using var app = Launch(Sixteen);
        ToTheDiscard(app);
        var order = Hand(app).Select(n => n.Id!.Value).ToList();

        var expected = new HashSet<Guid>();
        foreach (var id in order.Take(9))
        {
            app.Hand.Card(id).Click();
            expected.Add(id);
            Chosen(app).Should().BeEquivalentTo(expected);
        }
        app.Hand.Card(order[4]).Click();
        expected.Remove(order[4]);
        Chosen(app).Should().BeEquivalentTo(expected);
    }

    [UiScenarioFact]
    public void FiveOfThirteen_ByKeys()
    {
        using var app = Launch(Thirteen);
        ToTheDiscard(app);
        var order = Hand(app).Select(n => n.Id!.Value).ToList();

        var expected = new HashSet<Guid>();
        foreach (var id in order.Take(5))
        {
            app.Hand.Card(id).Focus();
            app.Keyboard.Enter();
            expected.Add(id);
            Chosen(app).Should().BeEquivalentTo(expected);
        }
        app.Hand.Card(order[2]).Focus();
        app.Keyboard.Enter();
        expected.Remove(order[2]);
        Chosen(app).Should().BeEquivalentTo(expected);
    }
}
