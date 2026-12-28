namespace Majik.Client.Presentation.Cards;

/// <summary>Printed card text for display (the text frame and the zoom view). Not game state:
/// current power/toughness, counters and tapped state come from the snapshot.</summary>
/// <param name="Name">Card name as stored; a double-faced card is "Front // Back" (CR 712).</param>
/// <param name="ManaCost">Mana cost such as <c>{1}{R}</c>; empty for lands.</param>
/// <param name="TypeLine">Full type line, e.g. <c>Creature — Human Wizard</c>.</param>
/// <param name="OracleText">Rules text; empty when the card has none.</param>
/// <param name="Power">Printed power (may be <c>*</c>); null for non-creatures.</param>
/// <param name="Toughness">Printed toughness (may be <c>*</c>); null for non-creatures.</param>
public sealed record CardInfo(string Name, string ManaCost, string TypeLine, string OracleText,
                              string? Power, string? Toughness)
{
    /// <summary>Printed colours as letters in W U B R G order ("UR"); empty for colourless.</summary>
    public string Colors { get; init; } = "";

    /// <summary>Printed colour identity as letters ("UR" for Steam Vents); tints a land's frame.</summary>
    public string ColorIdentity { get; init; } = "";

    /// <summary>The card's mana value as the card data has it (CR 202.3): the front face of a
    /// double-faced card, both halves of a split card, X as 0.</summary>
    public int ManaValue { get; init; }

    /// <summary>Printed starting loyalty (planeswalkers), else null.</summary>
    public int? Loyalty { get; init; }

    /// <summary>A double-faced card or one of its faces (CR 712): each face is a side of its own,
    /// with its own picture. False for split, flip and adventure cards, printed on one side.</summary>
    public bool IsDoubleFaced { get; init; }

    /// <summary>For one face of a multi-face card: the card's whole name ("Front // Back"), else null.</summary>
    public string? FaceOfCard { get; init; }

    /// <summary>A face other than the first.</summary>
    public bool IsBackFace { get; init; }
}

/// <summary>Resolves printed card text by name. Thread-safe.</summary>
public interface ICardInfoService
{
    /// <summary>The card named <paramref name="cardName"/> (front-face names of double-faced
    /// cards resolve too), or null for unknown names, tokens and hidden cards.</summary>
    CardInfo? Get(string cardName);

    /// <summary>One face of a multi-face card by the face's own name: a split card's half
    /// ("Tear" of "Wear // Tear", CR 709), an adventure ("Petty Theft", CR 716), a double-faced
    /// card's back ("Insectile Aberration", CR 712), with that face's cost, type line and rules
    /// text only; null when no card has a face of that name.</summary>
    CardInfo? GetFace(string faceName) => null;

    /// <summary>The complete printed face for a catalog name, where there is no game snapshot
    /// to supply the face's characteristics (CR 201.3).</summary>
    CardInfo? GetPrintedFace(string name) => this.PrintedSpell(name);
}

/// <summary>The one place that turns a name the engine gives into printed text and a picture: a
/// card's own name, its front name, or the name of one of its faces.</summary>
public static class CardLookup
{
    /// <summary>What a card object named <paramref name="name"/> prints. A double-faced card has
    /// only the characteristics of the face that is up (CR 712.6c, 712.6d), so either face's name
    /// gives that face; a split or adventure card is printed on one side and stays whole.</summary>
    public static CardInfo? Printed(this ICardInfoService cards, string name)
    {
        var card = cards.Get(name);
        if (card != null && (!card.IsDoubleFaced || Named(card, name))) return card;
        return cards.GetFace(name) ?? card;
    }

    /// <summary>What a spell named <paramref name="name"/> prints: the face it was cast as, also
    /// of a split or adventure card (CR 709.3, 716.3).</summary>
    public static CardInfo? PrintedSpell(this ICardInfoService cards, string name)
    {
        var card = cards.Get(name);
        if (card != null && Named(card, name)) return card;
        return cards.GetFace(name) ?? card;
    }

    private static bool Named(CardInfo card, string name) => string.Equals(card.Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The name to ask the image cache for, to show <paramref name="name"/> as printed by
    /// <paramref name="info"/>: a face of a one-sided card is on the card's one picture.</summary>
    public static string ImageName(CardInfo? info, string name) =>
        info is { IsDoubleFaced: false, FaceOfCard: { } whole } ? whole : name;

    /// <summary><paramref name="names"/> (a deck) plus the back face of every double-faced card in
    /// it, so the picture is there when the card turns over.</summary>
    public static IReadOnlyList<string> WithBackFaces(this ICardInfoService cards, IEnumerable<string> names)
    {
        var all = new List<string>();
        foreach (var name in names)
        {
            all.Add(name);
            if (cards.Get(name) is { IsDoubleFaced: true } card) all.AddRange(card.Name.Split(" // ").Skip(1));
        }
        return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
