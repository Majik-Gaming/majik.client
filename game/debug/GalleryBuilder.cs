using Majik.Client.Game.Autoload;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Game.Debug;

/// <summary>The deck builder's scenes. The engine answers by script (a fixed list of cards), so the
/// pictures do not change as cards are proved; the card index and the card texts are the real
/// ones.</summary>
public partial class Gallery
{
    private const string Legend = "Isamaru, Hound of Konda";

    private static readonly string[] Listed =
    [
        "Akroma, Angel of Wrath", "Ajani's Pridemate", "Asmoranomardicadaistinaculdacar", "Austere Command",
        "Baneslayer Angel", "Benalish Marshal", "Blade Splicer", "Brazen Borrower // Petty Theft",
        "Brimaz, King of Oreskos", "Celestial Colonnade", "Condemn", "Consider", "Crusade", "Dauntless Bodyguard",
        "Delver of Secrets // Insectile Aberration", "Elspeth, Sun's Champion", "Emeria, the Sky Ruin", "Fiendslayer Paladin",
        "Geist of Saint Traft", "Glorious Anthem", "Grizzly Bears", "Heroic Intervention", "Honor of the Pure",
        "Isamaru, Hound of Konda", "Kabira Crossroads", "Kytheon, Hero of Akros // Gideon, Battle-Forged",
        "Loxodon Smiter", "Mother of Runes", "Okina, Temple to the Grandfathers", "Path to Exile", "Plains",
        "Serra Angel", "Silverblade Paladin", "Sol Ring", "Swords to Plowshares", "Thalia, Guardian of Thraben",
        "Wall of Omens", "Windborn Muse", "Wrath of God", "Youthful Valkyrie",
    ];

    // The half-built deck's answer: what the engine says of a short deck with cards it refuses.
    private static readonly string[] Problems =
    [
        "deck has 41 cards; Commander takes exactly 100 (CR 903.5a)",
        "Grizzly Bears: colour identity {G} is outside Isamaru, Hound of Konda's colour identity ({W}) (CR 903.5c)",
    ];

    private sealed class ScriptedBuilderEngine(bool loading, Func<SavedDeck, DeckImportResult> answer) : IBuilderEngine
    {
        private static readonly IReadOnlyDictionary<string, string> NotAllowed = new Dictionary<string, string>
        {
            ["Grizzly Bears"] = "Grizzly Bears: colour identity {G} is outside the commander's colour identity (CR 903.5c)",
            ["Consider"] = "Consider: colour identity {U} is outside the commander's colour identity (CR 903.5c)",
        };

        private readonly PlayableCards _playable = new(new HashSet<string>(Listed), true);
        public Task<CardBrowser> Cards => CardBrowser.Shared;
        public PlayableCards? Playable(int seats) => loading ? null : _playable;
        public void Retry(int seats) { }
        public Task<IReadOnlyDictionary<string, string>> NotAllowedWith(string? commander) =>
            Task.FromResult(commander == null ? (IReadOnlyDictionary<string, string>)new Dictionary<string, string>() : NotAllowed);
        public void Ask(SavedDeck deck, int seats) => Answer = new DeckAnswer(deck, seats, answer(deck), null);
        public DeckAnswer? Answer { get; private set; }
        public bool Checking => false;
    }

    private void BuilderScenes(SessionHost host, Action commanderFormat)
    {
        static DeckImportResult Short(SavedDeck d) => new(d.Main, d.Sideboard, [], [], Problems,
            [new("Brazen Borrower // Petty Theft", 1, "Adventure is not supported yet.")], [], null);
        static DeckImportResult Real(SavedDeck d) => DeckImport.Check(d, MatchFormat.Commander, 4);

        static SavedDeck Deck(string name, string[] commanders, params (int Count, string Name)[] lines) =>
            new("", name, MatchFormat.Commander.Id, commanders, lines.Select(l => new DeckListLine(l.Count, l.Name)).ToList(), []);

        var half = Deck("White weenies, a deck with a very long name", [Legend], (1, Legend),
            (1, "Thalia, Guardian of Thraben"), (1, "Brimaz, King of Oreskos"), (1, "Grizzly Bears"), (1, "Brazen Borrower // Petty Theft"),
            (1, "Okina, Temple to the Grandfathers"), (1, "Asmoranomardicadaistinaculdacar"), (1, "Swords to Plowshares"),
            (1, "Kytheon, Hero of Akros // Gideon, Battle-Forged"), (1, "Elspeth, Sun's Champion"), (31, "Plains"));
        var legal = Deck("Hounds", [Legend], (1, Legend), (99, "Plains"));

        void Scene(string name, SavedDeck? deck, bool loading = false, Func<SavedDeck, DeckImportResult>? answer = null,
            Action<Scenes.DeckBuilder>? then = null, bool failSave = false)
        {
            _ends.Add((name, Screens.DeckBuilder, () =>
            {
                commanderFormat();
                host.TableSize = 4;
                Scenes.DeckBuilder.ScriptedEngine = () => new ScriptedBuilderEngine(loading, answer ?? Short);
                Scenes.DeckBuilder.ScriptedSave = failSave ? (_, _) => throw new IOException("There is not enough space on the disk.") : null;
                host.BuilderDeck = deck == null ? null : host.Library.Save(deck, null).Id;
                host.GoTo(Screens.DeckBuilder);
            }, then == null ? null : n => then((Scenes.DeckBuilder)n)));
        }

        Scene("89w-builder-commander", null);
        Scene("89x-builder-problems", half, then: b => b.Model.Point("Brazen Borrower // Petty Theft"));
        Scene("89y-builder-ready", legal, answer: Real, then: b => b.Model.Point(Legend));
        Scene("89z-builder-no-results", half, then: b => b.DebugSearch("no card says this"));
        Scene("89za-builder-loading", half, loading: true);
        Scene("89zb-builder-save-failed", half, failSave: true, then: b =>
        {
            b.Model.Add("Sol Ring");
            b.Model.Flush();
        });
    }
}
