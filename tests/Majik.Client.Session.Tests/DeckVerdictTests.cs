using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Tests;

/// <summary>The check of the deck being built: off the caller's thread, one running and the newest
/// waiting, and no answer for a deck that has been edited since.</summary>
[Collection(EngineSessionCollection.Name)]
public class DeckVerdictTests
{
    private static SavedDeck Deck(int forests) => new("d", "D", "commander", [], [new(forests, "Forest")], []);

    private static DeckImportResult Answer(SavedDeck deck) =>
        new(deck.Main, [], [], [], [$"{deck.Main[0].Count}"], [], [], null);

    [Fact]
    public async Task FiftyEdits_EndWithTheAnswerForTheLast_AndOlderAnswersAreDropped()
    {
        using var started = new SemaphoreSlim(0);
        using var go = new SemaphoreSlim(0);
        var asked = new List<int>();
        var verdict = new DeckVerdict((deck, _, _) =>
        {
            asked.Add(deck.Main[0].Count);
            started.Release();
            go.Wait();
            return Answer(deck);
        });

        verdict.Ask(Deck(1), MatchFormat.Commander, 4);
        await started.WaitAsync();
        for (var n = 2; n <= 50; n++) verdict.Ask(Deck(n), MatchFormat.Commander, 4);
        go.Release();
        await started.WaitAsync();
        var between = verdict.Latest;
        var checking = verdict.Checking;
        go.Release();
        await verdict.Idle;

        between.Should().BeNull("the first answer is for a deck that has been edited since");
        checking.Should().BeTrue();
        asked.Should().Equal([1, 50], "only the newest waits");
        verdict.Latest!.Result!.Problems.Should().Equal("50");
        verdict.Latest.Deck.Main[0].Count.Should().Be(50);
        verdict.Checking.Should().BeFalse();
    }

    [Fact]
    public async Task TheLastAnswer_IsKept_UntilTheNextOne()
    {
        using var go = new SemaphoreSlim(1);
        var verdict = new DeckVerdict((deck, _, _) => { go.Wait(); return Answer(deck); });
        verdict.Ask(Deck(1), MatchFormat.Commander, 2);
        await verdict.Idle;

        verdict.Ask(Deck(2), MatchFormat.Commander, 2);

        verdict.Latest!.Result!.Problems.Should().Equal("1");
        verdict.Checking.Should().BeTrue();
        go.Release();
        await verdict.Idle;
        verdict.Latest!.Result!.Problems.Should().Equal("2");
    }

    [Fact]
    public async Task TheSameQuestion_IsNotAskedTwice_AndOtherSeatsAre()
    {
        var asked = 0;
        var verdict = new DeckVerdict((deck, _, _) => { asked++; return Answer(deck); });
        var deck = Deck(3);

        verdict.Ask(deck, MatchFormat.Commander, 2);
        await verdict.Idle;
        verdict.Ask(deck, MatchFormat.Commander, 2);
        await verdict.Idle;
        verdict.Ask(deck, MatchFormat.Commander, 4);
        await verdict.Idle;

        asked.Should().Be(2);
        verdict.Latest!.Seats.Should().Be(4);
    }

    [Fact]
    public async Task ACheckThatFails_IsSaid_AndCanBeAskedAgain()
    {
        var broken = true;
        var verdict = new DeckVerdict((deck, _, _) => broken ? throw new InvalidOperationException("broken") : Answer(deck));
        var deck = Deck(3);

        verdict.Ask(deck, MatchFormat.Commander, 2);
        await verdict.Idle;
        var failed = verdict.Latest!;
        broken = false;
        verdict.Ask(deck, MatchFormat.Commander, 2);
        await verdict.Idle;

        failed.Result.Should().BeNull();
        failed.Failure.Should().Contain("broken");
        verdict.Latest!.Result.Should().NotBeNull();
    }

    [Fact]
    public async Task TheRealCheck_IsTheEnginesOwn()
    {
        var verdict = new DeckVerdict();

        verdict.Ask(Deck(100), MatchFormat.Commander, 4);
        await verdict.Idle;

        verdict.Latest!.Result!.Deck.Should().BeNull();
        verdict.Latest.Result.Problems.Should().Contain(p => p.Contains("no commander is named"));
    }
}
