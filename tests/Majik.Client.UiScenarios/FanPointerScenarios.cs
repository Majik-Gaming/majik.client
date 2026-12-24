using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>The zone fan by a pointer that travels: the card previewed, the card magnified and the
/// card a click takes are one card, drawn under the pointer, also with greyed cards between the
/// others, after the keys moved the magnifier and in a pick of several.</summary>
public sealed class FanPointerScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private const string SixtyCards = "35e-fan-search-sixty-cards-end";

    // Without a renderer: a sweep is hundreds of frames, minutes each on CI's software renderer.
    private static ScenarioOptions Fan(string board, string size) => new() { Board = board, Size = size, Headless = true };

    // Every card's resting place and halfway to the next, from the left and back.
    private static List<(float X, float Y)> Route(IReadOnlyList<FanPoint> points)
    {
        var route = new List<(float X, float Y)>();
        for (var i = 0; i < points.Count; i++)
        {
            route.Add((points[i].X, points[i].Y));
            if (i + 1 < points.Count) route.Add(((points[i].X + points[i + 1].X) / 2, (points[i].Y + points[i + 1].Y) / 2));
        }
        return route;
    }

    private static void Agree(ClientApp app, (float X, float Y) at, List<string> wrong)
    {
        app.PointerTo(at.X, at.Y);
        var a = app.FanAnswers();
        if (a.Previewed == null || a.Magnified != a.Previewed || a.Drawn != a.Previewed || a.Taken != a.Previewed)
            wrong.Add($"at ({at.X:0},{at.Y:0}): {a}");
    }

    // 60 cards, the ones that cannot be chosen greyed: high on the arc and near its foot.
    [UiScenarioTheory]
    // Not at 1280x720 yet. Blocked by https://github.com/users/bg9m9r/projects/4?pane=issue&itemId=355140108
    // (the large preview loops on a two-line name there, on main too).
    [InlineData("1440x900", 0.8f, true)]
    [InlineData("1920x1080", 0.3f, false)]
    public void SixtyCards_EveryPointAnswersWithOneCard(string size, float up, bool leftToRight)
    {
        using var app = Launch(Fan(SixtyCards, size), $"{size}-{up}");
        var points = app.FanPoints(up);
        points.Should().HaveCount(60).And.Contain(p => !p.Choosable);
        var route = Route(points);
        if (!leftToRight) route.Reverse();

        var wrong = new List<string>();
        foreach (var at in route) Agree(app, at, wrong);

        Output.WriteLine($"{size}, up {up}: {wrong.Count} of {route.Count} points wrong");
        wrong.Should().BeEmpty($"{wrong.Count} of {route.Count} points wrong");
    }

    // A click on the way takes what is previewed; a greyed card is taken by none.
    [UiScenarioFact]
    public void AClickTakesTheCardPreviewed_AndAGreyedOneIsNotChosen()
    {
        // Rendered: the picture is kept and the layout audited.
        using var app = Launch(Fan(SixtyCards, "1440x900") with { Headless = false });
        var points = app.FanPoints(0.8f);
        Guid? chosen = null;
        foreach (var point in points.Where((_, i) => i % 7 == 0).Append(points[^1]))
        {
            app.PointerTo(point.X, point.Y);
            app.FanAnswers().Previewed.Should().Be(point.Id);
            app.ClickAgain();
            if (point.Choosable) chosen = point.Id;
            app.FanAnswers().Selected.Should().Be(chosen, $"a click on {point.Name}");
        }
        app.Screen.Capture("fan-travelled");
        app.Layout.ShouldBeClean();
    }

    // A pointer between two cards keeps its answer however often it is moved there.
    [UiScenarioFact]
    public void RestingBetweenTwoCards_DoesNotSwapThem()
    {
        using var app = Launch(Fan(SixtyCards, "1440x900"));
        var points = app.FanPoints(0.8f);
        var (x, y) = ((points[20].X + points[21].X) / 2, (points[20].Y + points[21].Y) / 2);

        app.PointerTo(x, y);
        var first = app.FanAnswers().Previewed;
        for (var i = 0; i < 3; i++)
        {
            app.PointerTo(x, y);
            app.FanAnswers().Previewed.Should().Be(first);
        }
    }

    [UiScenarioFact]
    public void TheKeysMoveTheCardUnderARestingPointer_AndAClickTakesThatOne()
    {
        using var app = Launch(Fan(SixtyCards, "1440x900"));
        var points = app.FanPoints(0.8f);
        var at = points.ToList().FindIndex(p => p.Choosable);
        var next = points.Skip(at + 1).First(p => p.Choosable);
        app.PointerTo(points[at].X, points[at].Y);
        for (var i = at; points[i].Id != next.Id; i++) app.Keyboard.Press("Right");

        app.FanAnswers().Previewed.Should().Be(next.Id);
        app.FanAnswers().Magnified.Should().Be(next.Id);
        app.ClickAgain();
        app.FanAnswers().Selected.Should().Be(next.Id);
    }

    // While the cards are on their way the card drawn under the pointer may still be another; the
    // preview and a click already agree, and a pointer resting there swaps nothing.
    [UiScenarioFact]
    public void CardsInMotion_AClickTakesTheCardPreviewed()
    {
        using var app = Launch(Fan(SixtyCards, "1440x900"));
        var points = app.FanPoints(0.8f);
        var choosable = points.Select((p, i) => (p, i)).Where(c => c.p.Choosable).ToList();
        var from = choosable[0];
        var to = choosable.First(c => c.i >= from.i + 3).p;
        app.PointerTo(from.p.X, from.p.Y);

        app.SlowMotion(true);
        try
        {
            app.PointerTo(to.X, to.Y);
            var a = app.FanAnswers();
            a.Previewed.Should().Be(to.Id);
            a.Taken.Should().Be(to.Id);
            a.Drawn.Should().NotBe(to.Id, "the card has not arrived, or this scenario shows nothing");
            app.PointerTo(to.X, to.Y);
            app.FanAnswers().Previewed.Should().Be(to.Id);
            app.ClickAgain();
            app.FanAnswers().Selected.Should().Be(to.Id);
        }
        finally
        {
            app.SlowMotion(false);
        }
    }

    // A touch sends a press with no move before it: it takes the card pressed, not the one the
    // magnifier was left on.
    [UiScenarioFact]
    public void APressThePointerDidNotTravelTo_TakesTheCardPressed()
    {
        using var app = Launch(Fan(SixtyCards, "1440x900"));
        var choosable = app.FanPoints(0.8f).Where(p => p.Choosable).ToList();
        app.PointerTo(choosable[0].X, choosable[0].Y);
        app.ClickAgain();

        app.Tap(choosable[^1].X, choosable[^1].Y);

        app.FanAnswers().Previewed.Should().Be(choosable[^1].Id);
        app.FanAnswers().Selected.Should().Be(choosable[^1].Id);
    }

    // Several picks: the chosen cards stand higher, and the answer stays one.
    [UiScenarioFact]
    public void APickOfSeveral_EveryPointAnswersWithOneCard()
    {
        using var app = Launch(Fan(Boards.ChooseTwoFromGraveyard, "1440x900"));
        var points = app.FanPoints(0.8f);
        points.Count.Should().BeGreaterThan(1);
        foreach (var point in points.Where(p => p.Choosable).Take(2))
        {
            app.PointerTo(point.X, point.Y);
            app.ClickAgain();
        }
        app.FanState["chosen"]!.AsArray().Should().HaveCount(2);

        var wrong = new List<string>();
        // Above where a chosen card, risen and lifted, has left the arc.
        foreach (var up in new[] { 0.8f, 0.5f })
            foreach (var p in app.FanPoints(up)) Agree(app, (p.X, p.Y), wrong);
        wrong.Should().BeEmpty();
    }
}
