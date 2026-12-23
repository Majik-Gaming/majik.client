using Majik.Client.Session.Decks;

namespace Majik.Client.Session.Tests;

/// <summary>The checks of the saved decks: asked at the table's seats, once each, one after another,
/// and again after a failure.</summary>
[Collection(EngineSessionCollection.Name)]
public class SavedDeckChecksTests
{
    private static SavedDeck Deck(string id) => new(id, id, "modern", [], [new(60, "Mountain")], []);

    [Fact]
    public async Task TheCheck_IsAskedForTheFormatAndTheSeatsOfTheTable_OnceEach()
    {
        var asked = new List<(string Deck, string Format, int Seats)>();
        var checks = new SavedDeckChecks((deck, format, seats) =>
        {
            asked.Add((deck.Id, format.Id, seats)); // one at a time: no lock
            return DeckImport.Check(deck, format, seats);
        });
        var deck = Deck("a");

        var two = await checks.Of(deck, MatchFormat.Modern, 2);
        var four = await checks.Of(deck, MatchFormat.Modern, 4);
        await checks.Of(deck, MatchFormat.Modern, 4);

        asked.Should().Equal(("a", "modern", 2), ("a", "modern", 4));
        two.Deck!.Seats.Should().Be(2);
        four.Deck!.Seats.Should().Be(4);
    }

    [Fact]
    public async Task ManyDecks_AreCheckedOneAfterAnother_AndAFailureStopsNoOther()
    {
        var (running, most) = (0, 0);
        var broken = true;
        var checks = new SavedDeckChecks((deck, format, seats) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            try
            {
                if (deck.Id == "3" && broken) throw new InvalidOperationException("broken");
                return DeckImport.Check(deck, format, seats);
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        });
        var decks = Enumerable.Range(0, 40).Select(i => Deck($"{i}")).ToList();

        var answers = decks.Select(d => checks.Of(d, MatchFormat.Modern, 2)).ToList();
        await Task.WhenAll(answers.Where((_, i) => i != 3));

        most.Should().Be(1);
        await answers[3].Invoking(a => a).Should().ThrowAsync<InvalidOperationException>();
        broken = false;
        (await checks.Of(decks[3], MatchFormat.Modern, 2)).Deck.Should().NotBeNull("a failed check is asked again");
    }
}
