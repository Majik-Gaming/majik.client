using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Ui.Tests;

public class DeckHistoryTests
{
    private static SavedDeck Deck(int plains) => new("id", "D", "commander", [], [new DeckListLine(plains, "Plains")], []);

    [Fact]
    public void PastTheStartAndTheEnd_NothingHappens()
    {
        var history = new DeckHistory();

        history.Undo(Deck(1)).Should().BeNull();
        history.Redo(Deck(1)).Should().BeNull();
        history.CanUndo.Should().BeFalse();
        history.CanRedo.Should().BeFalse();
    }

    [Fact]
    public void AnEditAfterAnUndo_DropsTheRedoSteps()
    {
        var history = new DeckHistory();
        history.Changed(Deck(1));
        history.Changed(Deck(2));
        history.Undo(Deck(3))!.Should().BeEquivalentTo(Deck(2));
        history.CanRedo.Should().BeTrue();

        history.Changed(Deck(2));

        history.CanRedo.Should().BeFalse();
        history.Undo(Deck(9))!.Should().BeEquivalentTo(Deck(2));
    }

    [Fact]
    public void Step201_DropsTheOldest()
    {
        var history = new DeckHistory();
        for (var i = 0; i <= DeckHistory.Steps; i++) history.Changed(Deck(i + 1));
        var now = Deck(DeckHistory.Steps + 2);
        var steps = 0;
        SavedDeck? back;
        while ((back = history.Undo(now)) != null) (now, steps) = (back, steps + 1);

        steps.Should().Be(DeckHistory.Steps);
        now.Main.Single().Count.Should().Be(2, "the first step is gone");
    }
}
