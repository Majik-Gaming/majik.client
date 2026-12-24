using Majik.Client.Ui.Layout;

namespace Majik.Client.Ui.Tests;

/// <summary>The zone fan's geometry (#166): the arc, the magnifier, the card under the pointer,
/// hit-testing and groups. Logical sizes: 1280x720 is a 1422x800 canvas (UiScale), 1920x1080 is
/// itself.</summary>
public class FanLayoutTests
{
    public static TheoryData<float, float> Canvases => new() { { 1422, 800 }, { 1440, 900 }, { 1920, 1080 } };

    private static FanLayout Fan(int count, float w = 1422, float h = 800) =>
        new(FanGeometry.For(w, h), [new FanGroup(count)]);

    private static readonly IReadOnlySet<int> NoneRisen = new HashSet<int>();

    // ── The arc ─────────────────────────────────────────────────────────

    [Fact]
    public void CardsRunLeftToRight_OnAnArcThatIsHighestInTheMiddle()
    {
        var placed = Fan(21).Place(null, NoneRisen, null);

        placed.Should().HaveCount(21);
        placed.Select(p => p.Rect.CentreX).Should().BeInAscendingOrder();
        placed.Select(p => p.RotationDegrees).Should().BeInAscendingOrder();
        placed[10].RotationDegrees.Should().BeApproximately(0, 0.01f);
        placed[10].Rect.CentreY.Should().BeLessThan(placed[0].Rect.CentreY);
        placed[10].Rect.CentreY.Should().BeLessThan(placed[20].Rect.CentreY);
        placed[10].Rect.CentreX.Should().BeApproximately(1422 / 2f, 0.5f);
    }

    [Fact]
    public void AFewCards_StaySideBySide_InTheMiddle()
    {
        var geometry = FanGeometry.For(1422, 800);
        var placed = Fan(3).Place(null, NoneRisen, null);

        var step = placed[1].Rect.CentreX - placed[0].Rect.CentreX;
        step.Should().BeInRange(geometry.CardWidth, geometry.CardWidth * 1.3f);
        placed[1].Rect.CentreX.Should().BeApproximately(711, 0.5f);
    }

    [Fact]
    public void ManyCards_NeverSpreadBeyondTheArcSpan()
    {
        var placed = Fan(60).Place(null, NoneRisen, null);

        placed[59].RotationDegrees.Should().BeLessThanOrEqualTo(FanGeometry.SpanDegrees / 2);
        placed[0].RotationDegrees.Should().BeGreaterThanOrEqualTo(-FanGeometry.SpanDegrees / 2);
    }

    [Fact]
    public void AnEmptyFan_PlacesNothing()
    {
        var fan = Fan(0);

        fan.Place(null, NoneRisen, null).Should().BeEmpty();
        fan.CardUnder(711, 600, NoneRisen, null).Should().BeNull();
    }

    // ── The magnifier ───────────────────────────────────────────────────

    [Fact]
    public void Weights_AreAGaussianAroundTheFractionalFocus()
    {
        FanLayout.Weight(0, 5).Should().BeApproximately(6, 1e-6);
        FanLayout.Weight(1.5, 5).Should().BeApproximately(FanLayout.Weight(-1.5, 5), 1e-9);
        FanLayout.Weight(1, 5).Should().BeGreaterThan(FanLayout.Weight(2, 5));
        FanLayout.Weight(12, 5).Should().BeApproximately(1, 1e-6);
    }

    [Fact]
    public void CardsNearTheFocus_GetMoreArc_Lift_AndSize()
    {
        var fan = Fan(44);
        var rest = fan.Place(null, NoneRisen, null);
        var focused = fan.Place(20, NoneRisen, null);

        var restStep = rest[21].Rect.CentreX - rest[20].Rect.CentreX;
        var focusStep = focused[21].Rect.CentreX - focused[20].Rect.CentreX;
        focusStep.Should().BeGreaterThan(restStep * 2.5f);
        // The far end is squeezed to make that room.
        (focused[43].Rect.CentreX - focused[42].Rect.CentreX).Should().BeLessThan(restStep);
        focused[20].Rect.Width.Should().BeApproximately(rest[20].Rect.Width * 1.3f, 0.5f);
        focused[20].Rect.CentreY.Should().BeLessThan(rest[20].Rect.CentreY);
        focused[40].Rect.Width.Should().BeApproximately(rest[40].Rect.Width, 0.01f);
        focused[20].Z.Should().Be(focused.Max(p => p.Z));
    }

    // ── Choosable and selected cards ────────────────────────────────────

    [Fact]
    public void ChoosableCards_RiseOutOfTheArc_AndTheSelectedOneFurther()
    {
        var fan = Fan(9);
        var rest = fan.Place(null, NoneRisen, null);
        var placed = fan.Place(null, new HashSet<int> { 4, 6 }, new HashSet<int> { 6 });

        placed[3].Rect.CentreY.Should().BeApproximately(rest[3].Rect.CentreY, 0.01f);
        var risen = rest[4].Rect.CentreY - placed[4].Rect.CentreY;
        risen.Should().BeGreaterThan(20);
        (rest[6].Rect.CentreY - placed[6].Rect.CentreY).Should().BeGreaterThan(risen);
        placed[6].Z.Should().Be(placed.Max(p => p.Z));
    }

    // ── Pointer → card ──────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Canvases))]
    public void ThePointerOnACardsAnchor_MeansIt(float w, float h)
    {
        for (var count = 1; count <= 60; count++)
        {
            var fan = Fan(count, w, h);
            var risen = Enumerable.Range(0, count).Where(i => i % 3 == 0).ToHashSet();
            for (var i = 0; i < count; i++)
            {
                var (x, y) = fan.AnchorOf(i);
                // Also with a neighbour selected, which draws on top.
                foreach (var selected in new int?[] { null, i, i + 1 < count ? i + 1 : null, i > 0 ? i - 1 : null })
                    fan.CardUnder(x, y, risen, selected is int s ? new HashSet<int> { s } : null)
                        .Should().Be(i, $"card {i} of {count}, selected {selected}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Canvases))]
    public void AwayFromTheArc_ThePointerMeansNothing(float w, float h)
    {
        var fan = Fan(44, w, h);
        var geometry = fan.Geometry;

        fan.CardUnder(w / 2, geometry.Preview.CentreY, NoneRisen, null).Should().BeNull("the preview is above the arc");
        fan.CardUnder(w / 2, geometry.ButtonsTop + 20, NoneRisen, null).Should().BeNull("the buttons are under the arc");
        fan.CardUnder(5, h - 5, NoneRisen, null).Should().BeNull();
    }

    // ── One answer at every point ───────────────────────────────────────

    // What the pointer means (the preview, the magnifier and a click) is the card drawn on top there
    // once the magnifier is on it; where it means none, no card at rest lies.
    [Theory]
    [MemberData(nameof(Canvases))]
    public void EveryPoint_MeansTheCardDrawnOnTopOfItWhenMagnified(float w, float h)
    {
        var wrong = new List<string>();
        for (var count = 1; count <= 60; count++)
        {
            var fan = Fan(count, w, h);
            foreach (var (risen, selected) in States(count))
                Check(fan, risen, selected, w, h, wrong);
        }
        wrong.Should().BeEmpty($"{wrong.Count} points wrong, the first: {string.Join("; ", wrong.Take(5))}");
    }

    // Two zones leave a gap on the arc (two graveyards).
    [Theory]
    [MemberData(nameof(Canvases))]
    public void EveryPoint_AcrossGroups_MeansTheCardDrawnOnTop(float w, float h)
    {
        var wrong = new List<string>();
        foreach (var (a, b) in new[] { (1, 1), (1, 19), (6, 7), (20, 40), (30, 30) })
        {
            var fan = new FanLayout(FanGeometry.For(w, h), [new FanGroup(a), new FanGroup(b)]);
            foreach (var (risen, selected) in States(a + b))
                Check(fan, risen, selected, w, h, wrong);
        }
        wrong.Should().BeEmpty($"{wrong.Count} points wrong, the first: {string.Join("; ", wrong.Take(5))}");
    }

    [Theory]
    [InlineData(806, 720)]
    [InlineData(1304, 1080)]
    public void EveryPointOfTheCompactFan_MeansTheCardDrawnOnTopOfIt(float w, float h)
    {
        var wrong = new List<string>();
        for (var count = 1; count <= 60; count++)
        {
            var fan = new FanLayout(FanGeometry.Compact(new Box(200, 0, w, h)), [new FanGroup(count)]);
            foreach (var (risen, selected) in States(count))
                Check(fan, risen, selected, w + 400, h, wrong);
        }
        wrong.Should().BeEmpty($"{wrong.Count} points wrong, the first: {string.Join("; ", wrong.Take(5))}");
    }

    // Plain; some cards greyed (the rest rise), with several chosen.
    private static (IReadOnlySet<int> Risen, IReadOnlySet<int>? Selected)[] States(int count) =>
    [
        (NoneRisen, null),
        (Enumerable.Range(0, count).Where(i => i % 3 == 0).ToHashSet(), Enumerable.Range(0, count).Where(i => i % 6 == 0 || i == count / 2).ToHashSet()),
    ];

    private static void Check(FanLayout fan, IReadOnlySet<int> risen, IReadOnlySet<int>? selected, float w, float h, List<string> wrong)
    {
        var rest = fan.Place(null, risen, selected);
        var magnified = new IReadOnlyList<Placement>[fan.Count];
        var reached = new HashSet<int>();
        for (var y = h * 0.5f; y < h; y += 8)
        for (var x = 0f; x < w; x += 7)
        {
            if (fan.CardUnder(x, y, risen, selected) is not int i)
            {
                if (FanLayout.HitTest(rest, x, y) is int lies) wrong.Add($"{fan.Count} cards ({x},{y}): none, but card {lies} lies there");
                continue;
            }
            reached.Add(i);
            var hit = FanLayout.HitTest(magnified[i] ??= fan.Place(i, risen, selected), x, y);
            if (hit != i) wrong.Add($"{fan.Count} cards ({x},{y}): means {i}, drawn {hit?.ToString() ?? "none"}");
        }
        if (reached.Count != fan.Count) wrong.Add($"{fan.Count} cards: only {reached.Count} can be pointed at");
    }

    // ── Hit testing ─────────────────────────────────────────────────────

    [Fact]
    public void HitTest_TakesTheTopmostCardAtThePoint_FollowingItsRotation()
    {
        var below = new Placement(new Box(100, 100, 50, 100), 0, 1);
        var above = new Placement(new Box(120, 100, 50, 100), 0, 2);
        var turned = new Placement(new Box(300, 100, 20, 100), 90, 0);

        FanLayout.HitTest([below, above], 130, 150).Should().Be(1);
        FanLayout.HitTest([below, above], 110, 150).Should().Be(0);
        FanLayout.HitTest([below, above], 200, 150).Should().BeNull();
        // Turned a quarter, the 20x100 card covers 100x20 about its centre (310, 150).
        FanLayout.HitTest([turned], 350, 150).Should().Be(0);
        FanLayout.HitTest([turned], 310, 110).Should().BeNull();
    }

    // ── The whole screen ────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Canvases))]
    public void EveryCardStaysOnScreen_BelowThePreview_AndClearOfTheButtons(float w, float h)
    {
        var geometry = FanGeometry.For(w, h);
        geometry.Preview.Height.Should().BeGreaterThanOrEqualTo(250, "the large preview must be readable");
        geometry.Preview.Y.Should().BeGreaterThanOrEqualTo(geometry.Header.Bottom);
        var buttons = new Box(w / 2 - 360, geometry.ButtonsTop, 720, FanGeometry.ButtonsHeight);
        (buttons.Bottom + 28).Should().BeLessThanOrEqualTo(h, "the hint goes under the buttons");

        foreach (var count in new[] { 1, 2, 7, 15, 30, 44, 60 })
        {
            var fan = Fan(count, w, h);
            var all = Enumerable.Range(0, count).ToHashSet();
            for (var i = 0; i < count; i++)
            {
                // Risen cards reach highest, cards at rest lowest (every card choosable).
                foreach (var p in fan.Place(i, all, new HashSet<int> { i }).Concat(fan.Place(i, NoneRisen, null)))
                {
                    var corners = Corners(p);
                    corners.Should().OnlyContain(c => c.X >= 0 && c.X <= w && c.Y >= 0 && c.Y <= h, $"{count} cards, focus {i}");
                    corners.Min(c => c.Y).Should().BeGreaterThanOrEqualTo(geometry.Preview.Bottom, $"{count} cards, focus {i}: never under the preview");
                    corners.Any(c => c.X > buttons.X && c.X < buttons.Right && c.Y > buttons.Y && c.Y < buttons.Bottom)
                        .Should().BeFalse($"{count} cards, focus {i}: never over the buttons");
                }
            }
        }
    }

    // ── Groups ──────────────────────────────────────────────────────────

    [Fact]
    public void Groups_AreSeparatedByAGap()
    {
        var geometry = FanGeometry.For(1422, 800);
        var fan = new FanLayout(geometry, [new FanGroup(4, "Sideboard"), new FanGroup(3, "Exile")]);
        var placed = fan.Place(null, NoneRisen, null);

        fan.Count.Should().Be(7);
        var step = placed[1].Rect.CentreX - placed[0].Rect.CentreX;
        var across = placed[4].Rect.CentreX - placed[3].Rect.CentreX;
        across.Should().BeGreaterThan(step + geometry.CardWidth * 0.4f);
        Enumerable.Range(0, 7).Select(fan.GroupOf).Should().Equal(0, 0, 0, 0, 1, 1, 1);
    }

    [Fact]
    public void ThePointerStillFindsEveryCard_AcrossGroups()
    {
        var fan = new FanLayout(FanGeometry.For(1422, 800), [new FanGroup(30), new FanGroup(0), new FanGroup(14)]);

        for (var i = 0; i < fan.Count; i++)
        {
            var (x, y) = fan.AnchorOf(i);
            fan.CardUnder(x, y, NoneRisen, null).Should().Be(i);
            FanLayout.HitTest(fan.Place(i, NoneRisen, null), x, y).Should().Be(i);
        }
    }

    // ── Several chosen, group labels, the foot of a live board ───────────

    [Fact]
    public void EveryChosenCard_IsLiftedFurther()
    {
        var fan = Fan(6, 1422, 800);
        var rest = fan.Place(null, NoneRisen, null);
        var chosen = fan.Place(null, NoneRisen, new HashSet<int> { 1, 4 });

        foreach (var i in new[] { 1, 4 }) chosen[i].Rect.CentreY.Should().BeLessThan(rest[i].Rect.CentreY - 5);
        chosen[2].Rect.CentreY.Should().BeApproximately(rest[2].Rect.CentreY, 0.01f);
    }

    [Theory]
    [MemberData(nameof(Canvases))]
    public void AGroupsLabel_SitsOnTheFootOfTheMiddleOfItsCards(float w, float h)
    {
        var geometry = FanGeometry.For(w, h);
        var fan = new FanLayout(geometry, [new FanGroup(30, "Your graveyard"), new FanGroup(1, "Bot's graveyard")]);
        var placed = fan.Place(null, NoneRisen, null);

        // On the same spoke of the arc as the group's middle, over the cards' lower part and clear
        // of the buttons under the arc.
        float Spoke((float X, float Y) at) => MathF.Atan2(at.X - geometry.CentreX, geometry.CentreY - at.Y) * 180 / MathF.PI;
        var first = fan.LabelAnchor(0)!.Value;
        Spoke(first).Should().BeApproximately((placed[0].RotationDegrees + placed[29].RotationDegrees) / 2, 0.1f);
        first.Y.Should().BeGreaterThan(placed[15].Rect.CentreY, "on the lower half").And.BeLessThan(placed[15].Rect.Bottom);
        var second = fan.LabelAnchor(1)!.Value;
        var spoke = placed[30].RotationDegrees * MathF.PI / 180;
        second.X.Should().BeApproximately(geometry.CentreX + (geometry.Radius + 22) * MathF.Sin(spoke), 0.5f);
        (second.Y + 22).Should().BeLessThan(geometry.ButtonsTop, "an end group's label drops with its cards, never beside the buttons");
    }

    [Theory]
    [MemberData(nameof(Canvases))]
    public void NoGroupSplit_PutsALabelInTheButtonRow(float w, float h)
    {
        var geometry = FanGeometry.For(w, h);

        foreach (var (a, b) in new[] { (1, 59), (59, 1), (8, 40), (1, 1), (40, 3) })
        {
            var fan = new FanLayout(geometry, [new FanGroup(a, "Your graveyard"), new FanGroup(b, "Bot's exile")]);
            foreach (var group in new[] { 0, 1 })
                (fan.LabelAnchor(group)!.Value.Y + 22).Should().BeLessThan(geometry.ButtonsTop, $"{a} + {b} cards");
        }
    }

    [Theory]
    [MemberData(nameof(Canvases))]
    public void SmallGroups_LabelsStayAboveTheButtons(float w, float h)
    {
        var geometry = FanGeometry.For(w, h);
        var fan = new FanLayout(geometry, [new FanGroup(3, "Your graveyard"), new FanGroup(2, "Bot's graveyard")]);

        foreach (var group in new[] { 0, 1 })
            (fan.LabelAnchor(group)!.Value.Y + 22).Should().BeLessThan(geometry.ButtonsTop, "no label runs into a button");
    }

    [Fact]
    public void AnEmptyGroup_HasNoLabel() =>
        new FanLayout(FanGeometry.For(1422, 800), [new FanGroup(0, "Exile"), new FanGroup(2, "Grave")]).LabelAnchor(0).Should().BeNull();

    [Theory]
    [InlineData(806, 720)]
    [InlineData(1304, 1080)]
    public void TheCompactFan_StaysInsideItsStripAtTheFootOfTheBoard(float w, float h)
    {
        var area = new Box(200, 0, w, h);
        var geometry = FanGeometry.Compact(area);
        geometry.CardHeight.Should().BeInRange(104, 150);

        foreach (var count in new[] { 1, 7, 30, 60 })
        {
            var fan = new FanLayout(geometry, [new FanGroup(count, "Bot's graveyard")]);
            var all = Enumerable.Range(0, count).ToHashSet();
            for (var i = 0; i < count; i++)
            {
                foreach (var p in fan.Place(i, all, new HashSet<int> { i }).Concat(fan.Place(i, NoneRisen, null)))
                    Corners(p).Should().OnlyContain(c => c.X >= area.X && c.X <= area.Right && c.Y <= h && c.Y >= h * 0.52f, $"{count} cards, focus {i}");
                var (x, y) = fan.AnchorOf(i);
                fan.CardUnder(x, y, NoneRisen, null).Should().Be(i);
            }
        }
        geometry.Preview.Right.Should().BeLessThanOrEqualTo(area.X, "left of the column: never over the board's targets");
        geometry.Preview.X.Should().BeGreaterThanOrEqualTo(0);
        geometry.Preview.Width.Should().BeGreaterThanOrEqualTo(180);
    }

    private static (float X, float Y)[] Corners(Placement p)
    {
        var a = p.RotationDegrees * MathF.PI / 180;
        var (cos, sin) = (MathF.Cos(a), MathF.Sin(a));
        return new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) }.Select(s =>
        {
            var (dx, dy) = (s.Item1 * p.Rect.Width / 2, s.Item2 * p.Rect.Height / 2);
            return (p.Rect.CentreX + dx * cos - dy * sin, p.Rect.CentreY + dx * sin + dy * cos);
        }).ToArray();
    }
}
