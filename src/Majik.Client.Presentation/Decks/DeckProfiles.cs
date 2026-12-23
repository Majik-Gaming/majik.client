namespace Majik.Client.Presentation.Decks;

/// <summary>How a deck tries to win, for the deck-select filter chips.</summary>
public enum DeckArchetype { Aggro, Midrange, Control, Combo }

/// <summary>What the deck-select screen says about a built-in deck beyond its card list: an
/// archetype, one line on how it plays, and three cards that show it.</summary>
/// <param name="Deck">The built-in deck name (<c>BuiltInDecks.Names</c>, <c>CommanderNames</c>).</param>
/// <param name="KeyCards">Three card names from the deck's main list, most characteristic first.</param>
public sealed record DeckProfile(string Deck, DeckArchetype Archetype, string Description, IReadOnlyList<string> KeyCards);

/// <summary>
/// The hand-written table of deck profiles: one entry per built-in deck. Written against each
/// deck's list (every key card is in the list, checked by <c>DeckProfilesTests</c>); a
/// description says how the list plays, not how well the bot plays it. Display only.
/// </summary>
public static class DeckProfiles
{
    private static readonly DeckProfile[] Table =
    [
        new("Burn", DeckArchetype.Aggro,
            "Fast creatures and burn aimed at the opponent: twenty damage as quickly as possible.",
            ["Goblin Guide", "Lightning Bolt", "Eidolon of the Great Revel"]),
        new("Prowess", DeckArchetype.Aggro,
            "Cheap creatures that grow with every spell you cast, backed by burn and cantrips.",
            ["Monastery Swiftspear", "Dragon's Rage Channeler", "Lightning Bolt"]),
        new("BorosEnergy", DeckArchetype.Aggro,
            "Small creatures that make energy and tokens, with cheap removal to clear the way.",
            ["Ocelot Pride", "Ajani, Nacatl Pariah", "Guide of Souls"]),
        new("Affinity", DeckArchetype.Aggro,
            "Cheap artifacts make huge threats cheap; Urza's Saga builds an army of constructs.",
            ["Kappa Cannoneer", "Urza's Saga", "Mox Opal"]),
        new("DomainZoo", DeckArchetype.Aggro,
            "Creatures and burn that scale with the basic land types you control.",
            ["Wild Nacatl", "Territorial Kavu", "Leyline Binding"]),
        new("DimirMidrange", DeckArchetype.Midrange,
            "Discard, removal and counterspells around a few efficient threats.",
            ["Psychic Frog", "Orcish Bowmasters", "Thoughtseize"]),
        new("SultaiMidrange", DeckArchetype.Midrange,
            "Value creatures and free counterspells fill the graveyard for an early Abhorrent Oculus.",
            ["Abhorrent Oculus", "Ice-Fang Coatl", "Shardless Agent"]),
        new("MonoBlackMidrange", DeckArchetype.Midrange,
            "Strip their hand, kill their creatures, and win with Sheoldred.",
            ["Sheoldred, the Apocalypse", "Necrodominance", "Orcish Bowmasters"]),
        new("EsperBlink", DeckArchetype.Midrange,
            "Creatures with strong enter effects, flickered again and again for value.",
            ["Phelia, Exuberant Shepherd", "Overlord of the Balemurk", "Solitude"]),
        new("AzoriusBlink", DeckArchetype.Midrange,
            "Aether Vial and flash creatures; Eldrazi Displacer and Flickerwisp reuse them.",
            ["Aether Vial", "Eldrazi Displacer", "Thought-Knot Seer"]),
        new("Rhinos", DeckArchetype.Midrange,
            "Cascade spells that can only hit Crashing Footfalls: two 4/4 tramplers early.",
            ["Crashing Footfalls", "Shardless Agent", "Violent Outburst"]),
        new("EldraziTron", DeckArchetype.Midrange,
            "Assemble the Urza lands for a burst of mana, then colourless giants and Karn.",
            ["Karn, the Great Creator", "Thought-Knot Seer", "Reality Smasher"]),
        new("EldraziRamp", DeckArchetype.Midrange,
            "Ramp with Eldrazi Temple and Ugin's Labyrinth into the biggest Eldrazi.",
            ["Sowing Mycospawn", "Emrakul, the Promised End", "Sire of Seven Deaths"]),
        new("AzoriusControl", DeckArchetype.Control,
            "Counterspells, sweepers and two Teferis. Long games with many decisions.",
            ["Teferi, Hero of Dominaria", "Supreme Verdict", "Solitude"]),
        new("BorosLandDestruction", DeckArchetype.Control,
            "Destroy their lands and lock them under Blood Moon, then win with what is left.",
            ["Blood Moon", "Molten Rain", "Fulminator Mage"]),
        new("Yawg", DeckArchetype.Combo,
            "Creatures that come back when they die, sacrificed to Yawgmoth to sweep the board.",
            ["Yawgmoth, Thran Physician", "Young Wolf", "Grist, the Hunger Tide"]),
        new("RubyStorm", DeckArchetype.Combo,
            "Rituals and cost reducers chain many spells in one turn into a lethal Grapeshot.",
            ["Ruby Medallion", "Past in Flames", "Grapeshot"]),
        new("Belcher", DeckArchetype.Combo,
            "Almost no lands, so one Goblin Charbelcher activation can win; rituals make the mana.",
            ["Goblin Charbelcher", "Desperate Ritual", "Manamorphose"]),
        new("AzoriusLotusBelcher", DeckArchetype.Combo,
            "Lotus Bloom and spell-lands power out Goblin Charbelcher, with counters to protect it.",
            ["Goblin Charbelcher", "Lotus Bloom", "Whir of Invention"]),
        new("GoryoVengeance", DeckArchetype.Combo,
            "Discard Atraxa or Griselbrand, then bring it back at once with Goryo's Vengeance.",
            ["Goryo's Vengeance", "Atraxa, Grand Unifier", "Griselbrand"]),
        new("GrixisReanimator", DeckArchetype.Combo,
            "Loot a big creature into the graveyard, then return it with Persist or Unearth.",
            ["Archon of Cruelty", "Persist", "Faithless Looting"]),
        new("LivingEnd", DeckArchetype.Combo,
            "Cycle creatures into the graveyard, then cascade into Living End to return them all.",
            ["Living End", "Violent Outburst", "Shardless Agent"]),
        new("Neobrand", DeckArchetype.Combo,
            "An all-in combo: sacrifice a creature to find Griselbrand on the first turns, or fall apart.",
            ["Neoform", "Griselbrand", "Allosaurus Rider"]),
        // The Commander lists (#188): the commander is the first key card (CR 903.3).
        new("AureliaAggro", DeckArchetype.Aggro,
            "Commander: Aurelia. Cheap creatures and burn, then angels that hit hard in combat.",
            ["Aurelia, the Warleader", "Baneslayer Angel", "Lightning Helix"]),
        new("TasigurValue", DeckArchetype.Control,
            "Commander: Tasigur. Ramp, removal and card selection, then large creatures.",
            ["Tasigur, the Golden Fang", "Eternal Witness", "Cultivate"]),
    ];

    private static readonly Dictionary<string, DeckProfile> ByDeck = Table.ToDictionary(p => p.Deck, StringComparer.Ordinal);

    /// <summary>Every profile, in table order.</summary>
    public static IReadOnlyList<DeckProfile> All => Table;

    /// <summary>The profile of <paramref name="deck"/>, or null for a deck the table does not know.</summary>
    public static DeckProfile? For(string deck) => ByDeck.GetValueOrDefault(deck);
}
