using Majik.Client.Game.Autoload;
using Majik.Client.Session;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Decks;

namespace Majik.Client.Game.Debug;

/// <summary>The deck builder's scenes. Which cards are playable and what is wrong with the half-built
/// deck are scripted, so the pictures do not change as cards are proved. The card index, the card
/// texts and what the commander allows are the real ones: the playable list holds cards outside
/// white on purpose, and a picture that shows one shows a broken filter.</summary>
public partial class Gallery
{
    private const string Legend = "Isamaru, Hound of Konda";

    // A card the script's engine refuses; it is not among the playable ones.
    private const string Refused = "Giant Killer // Chop Down";

    // Cards of the half-built deck are here too, but for the refused one.
    private static readonly string[] Listed =
    [
        "Akroma, Angel of Wrath", "Ajani's Pridemate", "Asmoranomardicadaistinaculdacar", "Austere Command",
        "Baneslayer Angel", "Benalish Marshal", "Blade Splicer",
        "Brimaz, King of Oreskos", "Celestial Colonnade", "Condemn", "Consider", "Crusade", "Dauntless Bodyguard",
        "Delver of Secrets // Insectile Aberration", "Elspeth, Sun's Champion", "Emeria, the Sky Ruin", "Fiendslayer Paladin",
        "Geist of Saint Traft", "Glorious Anthem", "Grizzly Bears", "Heroic Intervention", "Honor of the Pure",
        "Isamaru, Hound of Konda", "Kabira Crossroads", "Kytheon, Hero of Akros // Gideon, Battle-Forged",
        "Loxodon Smiter", "Mother of Runes", "Okina, Temple to the Grandfathers", "Path to Exile", "Plains",
        "Serra Angel", "Silverblade Paladin", "Sol Ring", "Swords to Plowshares", "Thalia, Guardian of Thraben",
        "The Tabernacle at Pendrell Vale",
        "Wall of Omens", "Windborn Muse", "Wrath of God", "Youthful Valkyrie",
    ];

    // The two commanders and the companion of the pictures with slots; only those list them.
    private const string FirstOfPair = "Akiri, Line-Slinger", SecondOfPair = "Bruse Tarl, Boorish Herder",
        Companion = "Zirda, the Dawnwaker";

    private static readonly string[] OthersToPair = ["Rograkh, Son of Rohgahh", "Yoshimaru, Ever Faithful"];

    // The half-built deck's answer: what the engine says of a short deck with cards it refuses.
    private static readonly string[] Problems =
    [
        "deck has 41 cards; Commander takes exactly 100 (CR 903.5a)",
        "Grizzly Bears: colour identity {G} is outside Isamaru, Hound of Konda's colour identity ({W}) (CR 903.5c)",
    ];

    private sealed class ScriptedBuilderEngine(bool loading, Func<SavedDeck, DeckImportResult> answer, bool slots) : IBuilderEngine
    {
        private readonly PlayableCards _playable = new(new HashSet<string>(slots
            ? [.. Listed, FirstOfPair, SecondOfPair, Companion, .. OthersToPair] : Listed), true);
        public Task<CardBrowser> Cards => CardBrowser.Shared;
        public PlayableCards? Playable(int seats) => loading ? null : _playable;
        public void Retry(int seats) { }
        public Task<IReadOnlySet<string>> PartnersOf(string commander, CancellationToken cancel) =>
            Task.FromResult<IReadOnlySet<string>>(slots
                ? new HashSet<string>([FirstOfPair, SecondOfPair, .. OthersToPair]).Where(n => n != commander).ToHashSet()
                : new HashSet<string>());
        public Task<IReadOnlySet<string>> Companions(CancellationToken cancel) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(slots ? [Companion] : []));
        public void AskReasons(IReadOnlyList<string> names, int seats) { }
        public bool TryReason(string name, int seats, out string? why)
        {
            why = name == Refused ? "Adventure is not supported yet." : null;
            return true;
        }
        public Task<IReadOnlyDictionary<string, string>> NotAllowedWith(IReadOnlyList<string> commanders) =>
            PoolAnswers.Shared.NotAllowedWith(commanders);
        public void Ask(SavedDeck deck, int seats) => Answer = new DeckAnswer(deck, seats, answer(deck), null);
        public DeckAnswer? Answer { get; private set; }
        public bool Checking => false;
    }

    private void BuilderScenes(SessionHost host, Action commanderFormat)
    {
        static DeckImportResult Short(SavedDeck d) => new(d.Main, d.Sideboard, [], [], Problems,
            [new(Refused, 1, "Adventure is not supported yet.")], [], null);
        static DeckImportResult Real(SavedDeck d) => DeckImport.Check(d, MatchFormat.Commander, 4);

        static SavedDeck Deck(string name, string[] commanders, params (int Count, string Name)[] lines) =>
            new("", name, MatchFormat.Commander.Id, commanders, lines.Select(l => new DeckListLine(l.Count, l.Name)).ToList(), []);

        var half = Deck("White weenies, a deck with a very long name", [Legend], (1, Legend),
            (1, "Thalia, Guardian of Thraben"), (1, "Brimaz, King of Oreskos"), (1, "Grizzly Bears"), (1, Refused),
            (1, "The Tabernacle at Pendrell Vale"), (1, "Akroma, Angel of Wrath"), (1, "Swords to Plowshares"),
            (1, "Kytheon, Hero of Akros // Gideon, Battle-Forged"), (1, "Elspeth, Sun's Champion"), (31, "Plains"));
        var legal = Deck("Hounds", [Legend], (1, Legend), (99, "Plains"));

        void Scene(string name, SavedDeck? deck, bool loading = false, Func<SavedDeck, DeckImportResult>? answer = null,
            Action<Scenes.DeckBuilder>? then = null, bool failSave = false, bool slots = false)
        {
            _ends.Add((name, Screens.DeckBuilder, () =>
            {
                commanderFormat();
                host.TableSize = 4;
                Scenes.DeckBuilder.ScriptedEngine = () => new ScriptedBuilderEngine(loading, answer ?? Short, slots);
                Scenes.DeckBuilder.ScriptedSave = failSave ? (_, _) => throw new IOException("There is not enough space on the disk.") : null;
                host.BuilderDeck = deck == null ? null : host.Library.Save(deck, null).Id;
                host.GoTo(Screens.DeckBuilder);
            }, then == null ? null : n => then((Scenes.DeckBuilder)n)));
        }

        Scene("89w-builder-commander", null);
        var one = Deck("Two who lead, a deck with a very long name", [FirstOfPair], (1, FirstOfPair), (20, "Plains"), (20, "Mountain"));
        var pair = one with { Commanders = [FirstOfPair, SecondOfPair], Main = [.. one.Main, new(1, SecondOfPair)] };
        static DeckImportResult Unfinished(SavedDeck d) =>
            new(d.Main, d.Sideboard, [], [], ["deck has 42 cards; Commander takes exactly 100 (CR 903.5a)"], [], [], null);
        Scene("89wa-builder-pair", pair, answer: Unfinished, slots: true);
        Scene("89wb-builder-second-commander", one, answer: Unfinished, slots: true, then: b => b.Model.AddSecondCommander());
        Scene("89wc-builder-companion", pair with { Sideboard = [new(1, Companion)] }, answer: Unfinished, slots: true);
        Scene("89x-builder-problems", half, then: b => b.Model.Point(Refused));
        Scene("89y-builder-ready", legal, answer: Real, then: b => b.Model.Point(Legend));
        Scene("89ya-builder-filters", half, then: b =>
        {
            b.Model.Filter = new CardFilter(CardTypes.Creature, "W", 1 << 2 | 1 << 3, Legendary: true);
        });
        // With the switch off the card the game refuses is listed, grey, with its reason.
        Scene("89yb-builder-refused", half, then: b =>
        {
            b.Model.WorksOnly = false;
            b.DebugSearch("\"giant killer // chop down\"");
            b.Model.Point(Refused);
        });
        // The title being renamed, and undo on after a change (off in every picture above).
        Scene("89yc-builder-renaming", half, then: b =>
        {
            b.Model.Add("Sol Ring");
            b.DebugRename();
        });
        // Cards to fix, in three groups: refused, outside the commander's colours, unknown.
        var broken = half with { Main = [.. half.Main, new(2, "No Such Card")] };
        Scene("89yd-builder-to-fix", broken, answer: d => new(d.Main, d.Sideboard, [], [new(2, "No Such Card")], Problems,
            [new(Refused, 1, "Adventure is not supported yet.")], [], null));
        Scene("89z-builder-no-results", half, then: b => b.DebugSearch("no card says this"));
        Scene("89za-builder-loading", half, loading: true);
        Scene("89zb-builder-save-failed", half, failSave: true, then: b =>
        {
            b.Model.Add("Sol Ring");
            b.Model.Flush();
        });
    }
}
