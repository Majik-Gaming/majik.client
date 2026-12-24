using Majik.Client.Ui.Layout;
using Majik.Client.Ui.Board;

namespace Majik.Client.Ui.Tests;

public class LayoutTests
{
    private static readonly Box Region = new(100, 50, 800, 170);

    // A pick in the hand: no card moves sideways or changes order, whatever is picked.
    [Theory]
    [InlineData(13, 0)]
    [InlineData(13, 6)]
    [InlineData(16, 0)]
    [InlineData(16, 15)]
    public void PickingInTheHand_KeepsEveryPlace_APickedCardOnlyRises(int count, int one)
    {
        var band = new Box(0, 700, 900, 200);
        var none = HandFanLayout.ArrangePicking(new bool[count], band, 140, 195, visibleBottom: 900);
        var picked = new bool[count];
        picked[one] = true;
        var p = HandFanLayout.ArrangePicking(picked, band, 140, 195, visibleBottom: 900);

        for (var i = 0; i < count; i++)
        {
            var moved = i == one ? HandFanLayout.LiftPlayable : 0;
            p[i].Should().Be(none[i] with { Rect = none[i].Rect with { Y = none[i].Rect.Y - moved } });
            p[i].Z.Should().Be(i);
        }
    }

    [Fact]
    public void Row_ThatFits_KeepsBaseSize_AndIsCentred()
    {
        var r = RowLayout.Arrange([new RowSlot(false), new RowSlot(false)], Region, 116, 162, 18);

        r.Scale.Should().Be(1);
        r.Overlapping.Should().BeFalse();
        var total = 116 * 2 + 18;
        r.Slots[0].Top.X.Should().BeApproximately(100 + (800 - total) / 2f, 0.01f);
        r.Slots[1].Top.X.Should().BeApproximately(r.Slots[0].Top.X + 116 + 18, 0.01f);
    }

    [Fact]
    public void Row_TooWide_ShrinksThenOverlaps_ButNeverLeavesTheRegion()
    {
        var slots = Enumerable.Repeat(new RowSlot(false), 35).ToList();
        var r = RowLayout.Arrange(slots, Region, 116, 162, 18, minScale: 0.6f);

        r.Scale.Should().BeApproximately(0.6f, 0.001f);
        r.Overlapping.Should().BeTrue();
        r.Slots.Min(s => s.Top.X).Should().BeGreaterThanOrEqualTo(Region.X - 0.01f);
        r.Slots.Max(s => s.Top.Right).Should().BeLessThanOrEqualTo(Region.Right + 0.01f);
    }

    [Fact]
    public void Row_TappedSlot_IsRotated_AndTakesTheCardHeightInWidth()
    {
        var r = RowLayout.Arrange([new RowSlot(true), new RowSlot(false)], Region, 72, 100, 20, align: RowAlign.Start);

        r.Slots[0].RotationDegrees.Should().Be(90);
        // The rotated card's footprint is 100 wide, so the next card starts 100 + gap later.
        var footLeft = r.Slots[0].Top.CentreX - 50;
        r.Slots[1].Top.X.Should().BeApproximately(footLeft + 100 + 20, 0.01f);
    }

    [Fact]
    public void Row_Pile_HasACardPeekingOutBehind()
    {
        var r = RowLayout.Arrange([new RowSlot(false, Layers: 3)], Region, 72, 100, 20);

        r.Slots[0].Behind.Should().NotBeNull();
        r.Slots[0].Behind!.Value.X.Should().BeGreaterThan(r.Slots[0].Top.X);
    }

    [Fact]
    public void Row_ShorterRegion_ScalesToFitHeight()
    {
        var r = RowLayout.Arrange([new RowSlot(false)], Region with { Height = 81 }, 72, 100, 20);
        r.Scale.Should().BeApproximately(0.81f, 0.001f);
    }

    [Fact]
    public void Hand_FifteenCards_StayInsideTheBand_HoveredOnTop()
    {
        var band = new Box(200, 700, 700, 195);
        var p = HandFanLayout.Arrange(15, band, 140, 195, hoverIndex: 4);

        p.Should().HaveCount(15);
        p.Min(x => x.Rect.X).Should().BeGreaterThanOrEqualTo(band.X - 0.01f);
        p.Max(x => x.Rect.Right).Should().BeLessThanOrEqualTo(band.Right + 0.01f);
        p[4].Z.Should().Be(p.Max(x => x.Z));
        p[4].Rect.Y.Should().BeLessThan(p[3].Rect.Y);
        p[4].RotationDegrees.Should().Be(0);
    }

    [Fact]
    public void Hand_Playable_IsLifted_AndOuterCardsTilt()
    {
        var band = new Box(0, 700, 1000, 195);
        var p = HandFanLayout.Arrange(5, band, 140, 195, lifted: [true, false, false, false, false]);

        p[0].Rect.Y.Should().BeLessThan(p[4].Rect.Y);
        p[0].RotationDegrees.Should().BeNegative();
        p[4].RotationDegrees.Should().BePositive();
        p[2].RotationDegrees.Should().Be(0);
    }

    [Fact]
    public void Stack_TopObjectIsFrontmost_AndFirst()
    {
        var p = StackLayout.Arrange(3, new Box(0, 0, 140, 600), 120, 167);

        p[0].Z.Should().BeGreaterThan(p[1].Z);
        p[0].Rect.Y.Should().BeLessThan(p[1].Rect.Y);
    }

    // The on-screen bounds of a placement: its rect rotated about the centre.
    private static Box Bounds(Placement p)
    {
        var a = p.RotationDegrees * MathF.PI / 180f;
        var w = p.Rect.Width * MathF.Abs(MathF.Cos(a)) + p.Rect.Height * MathF.Abs(MathF.Sin(a));
        var h = p.Rect.Width * MathF.Abs(MathF.Sin(a)) + p.Rect.Height * MathF.Abs(MathF.Cos(a));
        return new Box(p.Rect.CentreX - w / 2, p.Rect.CentreY - h / 2, w, h);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(6)] [InlineData(12)]
    public void Stack_TiltedCards_StayInsideTheColumn_SoTheCaptionAboveIsClear(int count)
    {
        var column = new Box(1000, 60, 214, 520);
        var p = StackLayout.Arrange(count, column, 120, 167);

        foreach (var b in p.Select(Bounds))
        {
            b.Y.Should().BeGreaterThanOrEqualTo(column.Y - 0.01f);
            b.Bottom.Should().BeLessThanOrEqualTo(column.Bottom + 0.01f);
        }
    }

    [Theory]
    [InlineData(1, 620)] [InlineData(4, 620)] [InlineData(7, 620)] [InlineData(10, 620)]
    [InlineData(1, 760)] [InlineData(4, 760)] [InlineData(7, 760)] [InlineData(10, 760)]
    public void Hand_EachCoveredCard_KeepsAVisibleStrip_ForItsCostAndName(int count, float bandWidth)
    {
        var band = new Box(0, 700, bandWidth, 195);
        var p = HandFanLayout.Arrange(count, band, 140, 195);

        for (var i = 0; i + 1 < count; i++)
            (p[i + 1].Rect.X - p[i].Rect.X).Should().BeGreaterThanOrEqualTo(HandFanLayout.MinVisibleStrip - 0.01f);
        p.Min(x => x.Rect.X).Should().BeGreaterThanOrEqualTo(band.X - 0.01f);
        p.Max(x => x.Rect.Right).Should().BeLessThanOrEqualTo(band.Right + 0.01f);
    }

    // The match's hand band: 166 px tall, the window's bottom edge 14 px below it (1440x900 base;
    // 1280x720 keeps the height and widens the band). Also a band squeezed to 100 px.
    [Theory]
    [InlineData(1, 680, 180)] [InlineData(4, 680, 180)] [InlineData(7, 680, 180)] [InlineData(10, 680, 180)]
    [InlineData(1, 840, 180)] [InlineData(4, 840, 180)] [InlineData(7, 840, 180)] [InlineData(10, 840, 180)]
    [InlineData(10, 680, 100)] [InlineData(4, 840, 100)]
    public void Hand_AtRest_ShowsTheTopOfEveryCard_NameArtAndTypeLine(int count, float bandWidth, float toBottom)
    {
        var band = new Box(0, 700, bandWidth, 166);
        var bottom = band.Y + toBottom;
        var p = HandFanLayout.Arrange(count, band, 140, 195, visibleBottom: bottom);

        foreach (var card in p)
            HandFanLayout.VisibleFraction(card, bottom).Should().BeGreaterThanOrEqualTo(HandFanLayout.MinRestVisible - 0.001f);
    }

    [Fact]
    public void VisibleFraction_MeasuresDownTheCardAtItsLowestCorner()
    {
        var upright = new Placement(new Box(0, 0, 100, 200), 0, 0);
        HandFanLayout.VisibleFraction(upright, 120).Should().BeApproximately(0.6f, 0.001f);
        HandFanLayout.VisibleFraction(upright, 500).Should().Be(1f);
        var tilted = upright with { RotationDegrees = 6 };
        HandFanLayout.VisibleFraction(tilted, 120).Should().BeLessThan(0.6f);
    }

    [Fact]
    public void Stack_ManyObjects_CompressIntoTheColumn()
    {
        var p = StackLayout.Arrange(20, new Box(0, 0, 140, 400), 120, 167);
        p[^1].Rect.Bottom.Should().BeLessThanOrEqualTo(400.01f);
    }

    // ── The stack beside the combat line (Nightglass board E) ──
    private static readonly Box StackCol = new(1010, 40, 280, 620);

    [Fact]
    public void Stack_Anchored_TopCardCentresOnTheCombatLine_AtTheRightOfTheColumn()
    {
        var p = StackLayout.Arrange(1, StackCol, 140, 195, anchorY: 330);
        p[0].Rect.CentreY.Should().BeApproximately(330, 0.5f);
        Bounds(p[0]).Right.Should().BeLessThanOrEqualTo(StackCol.Right + 0.01f);
        Bounds(p[0]).Right.Should().BeGreaterThan(StackCol.Right - 20);
    }

    [Fact]
    public void Stack_Anchored_OlderEntriesFanUpward()
    {
        var p = StackLayout.Arrange(3, StackCol, 140, 195, anchorY: 330);
        p[0].Rect.CentreY.Should().BeApproximately(330, 0.5f);
        p[1].Rect.Y.Should().BeLessThan(p[0].Rect.Y);
        p[2].Rect.Y.Should().BeLessThan(p[1].Rect.Y);
        p[0].Z.Should().BeGreaterThan(p[1].Z);
    }

    [Theory]
    [InlineData(1, 330)] [InlineData(4, 330)] [InlineData(12, 330)] [InlineData(3, 60)] [InlineData(3, 700)]
    public void Stack_Anchored_StaysInsideTheColumn(int count, float anchor)
    {
        foreach (var b in StackLayout.Arrange(count, StackCol, 140, 195, anchorY: anchor).Select(Bounds))
        {
            b.Y.Should().BeGreaterThanOrEqualTo(StackCol.Y - 0.01f);
            b.Bottom.Should().BeLessThanOrEqualTo(StackCol.Bottom + 0.01f);
            b.X.Should().BeGreaterThanOrEqualTo(StackCol.X - 0.01f);
            b.Right.Should().BeLessThanOrEqualTo(StackCol.Right + 0.01f);
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(2)] [InlineData(4)]
    public void Hand_Hovered_IsRaisedUprightAndEnlarged_InsideTheBand(int index)
    {
        var band = new Box(200, 700, 700, 218);
        var rest = HandFanLayout.Arrange(5, band, 156, 218);
        var p = HandFanLayout.Arrange(5, band, 156, 218, hoverIndex: index);
        p[index].Rect.Width.Should().BeApproximately(156 * HandFanLayout.HoverScale, 0.01f);
        p[index].Rect.Height.Should().BeApproximately(218 * HandFanLayout.HoverScale, 0.01f);
        p[index].RotationDegrees.Should().Be(0);
        p[index].Rect.Y.Should().BeLessThan(rest[index].Rect.Y - HandFanLayout.LiftPlayable);
        p[index].Rect.X.Should().BeGreaterThanOrEqualTo(band.X - 0.01f);
        p[index].Rect.Right.Should().BeLessThanOrEqualTo(band.Right + 0.01f);
    }

    // ── Hand cost tabs: only when the card's own cost is hidden by the next card ──
    [Fact]
    public void HandTab_CostCovered_WhenTheNextCardLiesOverTheCostCorner()
    {
        var card = new Placement(new Box(100, 700, 156, 218), 0, 0);
        HandTab.CostCovered(card, new Placement(new Box(152, 700, 156, 218), 0, 1)).Should().BeTrue();
        // The next card hangs lower than the cost corner: the cost shows.
        HandTab.CostCovered(card, new Placement(new Box(152, 760, 156, 218), 0, 1)).Should().BeFalse();
        // The next card starts right of the cost: the cost shows.
        HandTab.CostCovered(card, new Placement(new Box(250, 700, 156, 218), 0, 1)).Should().BeFalse();
    }

    [Fact]
    public void ADeclaredAttacker_StepsTowardTheCombatLine()
    {
        var card = new Box(300, 400, 100, 140);
        // Your creatures sit below the line: an attacker steps up; the opponent's step down.
        AttackStep.Apply(card, attacking: true, yours: true, step: 12).Y.Should().Be(388);
        AttackStep.Apply(card, attacking: true, yours: false, step: 12).Y.Should().Be(412);
        AttackStep.Apply(card, attacking: false, yours: true, step: 12).Should().Be(card);
    }
}
