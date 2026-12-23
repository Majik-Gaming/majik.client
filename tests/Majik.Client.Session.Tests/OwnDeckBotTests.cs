using Majik.Client.Session.Decks;
using Majik.Client.Session.Scripting;

namespace Majik.Client.Session.Tests;

/// <summary>Bots playing the player's own saved decks. The lists are made here: a legend and basic
/// lands.</summary>
[Collection(EngineSessionCollection.Name)]
public class OwnDeckBotTests
{
    private static readonly (string Legend, string Land)[] Lists =
    [
        ("Isamaru, Hound of Konda", "Plains"), ("Yargle and Multani", "Swamp"),
        ("Lady Orca", "Mountain"), ("Tobias Andrion", "Island"),
    ];

    private static List<PlayableDeck> Saved(int seats)
    {
        var library = new DeckLibrary(null);
        return Lists.Select(l => library.Add(DeckImport.Check($"Commander\n1 {l.Legend}\n\nDeck\n99 {l.Land}", seats: seats)))
            .Select((deck, i) => DeckImport.Check(library.Find(deck.Id)!, MatchFormat.Commander, seats).Deck
                ?? throw new InvalidOperationException($"{Lists[i].Legend} is refused"))
            .ToList();
    }

    private static LocalGameOptions Table(IReadOnlyList<PlayableDeck> decks, int seats, int seed) =>
        LocalGameOptions.Table("You", SeatDeck.Own(decks[0]), decks.Skip(1).Take(seats - 1).Select(SeatDeck.Own).ToList(), seed)
            with { Format = MatchFormat.Commander };

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Bots_PlaySavedDecks_ToTheEnd(int seats)
    {
        var options = Table(Saved(seats), seats, seed: 3);
        var dealt = new HashSet<string>();
        var botCards = new HashSet<string>();

        var ended = await FullGameRunner.PlayAsync(options, new SimplePromptAnswerer(AnswerPolicy.Active, seed: 3),
            answeredWithState: (prompt, _, state) =>
            {
                foreach (var player in state.Players)
                {
                    foreach (var commander in player.Commanders ?? []) dealt.Add(commander.Name);
                    if (player.Id == prompt.PlayerId) continue;
                    foreach (var card in player.Battlefield.Cards) botCards.Add(card.Name);
                }
            });

        ended.Outcome.Should().NotBe(GameOutcome.Faulted);
        dealt.Should().BeEquivalentTo(Lists.Take(seats).Select(l => l.Legend), "each seat was dealt its own saved deck");
        botCards.Should().Contain(Lists.Skip(1).Take(seats - 1).Select(l => l.Land), "each bot played a land of its own deck");
    }

    [Fact]
    public void ADeckCheckedForFewerSeats_IsNotDealtToABiggerTable()
    {
        var decks = Saved(seats: 2);

        var start = () => LocalGameSession.Start(Table(decks, 4, seed: 1));

        start.Should().Throw<ArgumentException>().WithMessage("*checked for fewer players*");
    }

    [Fact]
    public void TheOptions_NameEachBotsOwnDeck()
    {
        var decks = Saved(seats: 4);

        var options = Table(decks, 4, seed: 1);

        options.OtherList(0).Should().BeSameAs(decks[1]);
        options.OtherCardNames(2).Should().Equal(decks[3].Main);
        options.OtherDeckLabel(1).Should().Be(decks[2].Name);
    }
}
