using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Tests;

/// <summary>Why a card does not work, asked of the engine for the cards on screen (deck builder 2).</summary>
[Collection(EngineSessionCollection.Name)]
public class CardReasonsTests
{
    private static bool Wait(Func<bool> done) => SpinWait.SpinUntil(done, TimeSpan.FromSeconds(60));

    [Fact]
    public void TheReason_IsTheGameChecksOwnWords()
    {
        var reasons = new CardReasons(DeckSupport.Unsupported);
        var refused = Majik.Core.CardData.CardImplementation.RefusalOf("Black Lotus") != null ? "Black Lotus" : "Chaos Orb";

        reasons.Ask([refused, "Plains"], 4);
        Wait(() => reasons.TryGet(refused, 4, out _) && reasons.TryGet("Plains", 4, out _)).Should().BeTrue();

        reasons.TryGet(refused, 4, out var why);
        why.Should().Be(DeckSupport.Unsupported([refused], 4).Single().Why);
        reasons.TryGet("Plains", 4, out why);
        why.Should().BeNull();
        reasons.TryGet("Plains", 2, out _).Should().BeFalse("another table is another question");
    }

    [Fact]
    public void ANewerQuestion_ReplacesTheCardsNotYetAsked_AndNoCardIsAskedTwice()
    {
        using var first = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var asked = new List<string>();
        var reasons = new CardReasons((names, _) =>
        {
            lock (asked) asked.AddRange(names);
            first.Set();
            go.Wait();
            return [];
        });
        var scrolledPast = Enumerable.Range(0, 100).Select(i => $"Old {i}").ToList();

        reasons.Ask(scrolledPast, 2);
        first.Wait();
        reasons.Ask(["New"], 2);
        go.Set();
        Wait(() => reasons.TryGet("New", 2, out _)).Should().BeTrue();
        reasons.Ask(["New"], 2);

        lock (asked)
        {
            asked.Should().ContainSingle(n => n == "New");
            asked.Count.Should().BeLessThan(20, "the rows scrolled past are not worked through");
        }
    }

    [Fact]
    public void ACheckThatFails_IsNotTakenForAWorkingCard()
    {
        var reasons = new CardReasons((_, _) => throw new InvalidOperationException("broken"));

        reasons.Ask(["Plains"], 2);
        Wait(() => reasons.TryGet("Plains", 2, out _)).Should().BeTrue();

        reasons.TryGet("Plains", 2, out var why);
        why.Should().Contain("could not be checked");
    }
}
