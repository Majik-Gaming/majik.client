using Majik.Client.Ui.Board;

namespace Majik.Client.Ui.Tests;

public sealed class PreviewSweepSetTests
{
    private static CardFace Card(string name, string cost = "{1}", string type = "Instant", string text = "Draw a card.") =>
        new(name, cost, type, text, null, null, name, false);

    // Many ordinary cards, so that only a card's shape puts it in the set.
    private static List<CardFace> Ordinary() => Enumerable.Range(0, 400).Select(i => Card($"Card{i:000}")).ToList();

    private static string[] Chosen(params CardFace[] extra) =>
        PreviewSweepSet.Choose([.. Ordinary(), .. extra]).Select(c => c.Name).ToArray();

    [Theory]
    [InlineData("A Name Far Longer Than Every Other Name In The Whole Pool // And Its Back")]
    public void TheLongestName_IsChosen(string name) => Chosen(Card(name)).Should().Contain(name);

    [Fact]
    public void TheMostManaSymbols_TheLongestRulesText_AndTheLongestTypeLine_AreChosen() =>
        Chosen(Card("Zzz Pips", cost: "{W}{U}{B}{R}{G}{W}{U}{B}{R}{G}"), Card("Zzz Text", text: new string('a', 900)),
                Card("Zzz Type", type: "Legendary Enchantment Artifact Creature — Elder Dinosaur Avatar Spirit"))
            .Should().Contain(["Zzz Pips", "Zzz Text", "Zzz Type"]);

    // A name that wraps in the bar is what froze the client (#375): every length keeps its own sample.
    [Fact]
    public void EveryNameLength_HasASample()
    {
        var pool = Enumerable.Range(1, 60).Select(n => Card(new string('n', n))).ToList();
        PreviewSweepSet.Choose([.. Ordinary(), .. pool]).Select(c => c.Name.Length).Distinct()
            .Should().Contain(Enumerable.Range(1, 60));
    }

    [Fact]
    public void ANameLength_IsSampledAcrossRulesTextLengths()
    {
        // Far shorter than the other sections' picks, so only the per-length sample can choose them.
        var pool = Enumerable.Range(0, 100).Select(i => Card($"Zed{i:000}xxxxx", text: new string('a', i + 1))).ToList();
        var texts = PreviewSweepSet.Choose([.. Ordinary().Select(c => c with { RulesText = new string('b', 200) }), .. pool])
            .Where(c => c.Name.StartsWith("Zed", StringComparison.Ordinal)).Select(c => c.RulesText.Length).ToList();
        texts.Should().Contain([1, 100]).And.Contain(n => n > 30 && n < 70);
    }

    [Fact]
    public void SomeAreShownAsTokens_AndTheSetStaysSmall()
    {
        var pool = Enumerable.Range(0, 5000).Select(i => Card($"Creature number {i}", type: "Creature — Bear")).ToList();
        var set = PreviewSweepSet.Choose(pool);
        set.Should().Contain(c => c.IsToken);
        set.Count.Should().BeInRange(100, 1000);
    }

    [Fact]
    public void TheSameCards_InAnyOrder_GiveTheSameSet()
    {
        var pool = Enumerable.Range(0, 900).Select(i => Card($"Card{i:000}", text: new string('a', i % 40))).ToList();
        PreviewSweepSet.Choose(Enumerable.Reverse(pool).ToList()).Should().Equal(PreviewSweepSet.Choose(pool));
    }
}
