using System.Collections.Concurrent;
using Majik.Client.Session;
using Majik.Core.CardData;

namespace Majik.Client.Presentation.Cards;

/// <summary>
/// <see cref="ICardInfoService"/> over the engine's embedded card pool (<c>EmbeddedCardRepository</c>,
/// shared with the session layer, so it is loaded once per process). The only place the
/// presentation layer touches a <c>Majik.Core</c> type, and only behind the interface.
/// <para>The first lookup loads the pool (about a second) if no game has started yet; call
/// <see cref="Preload"/> off the UI thread to avoid that hitch.</para>
/// </summary>
public sealed class CardInfoService : ICardInfoService
{
    private readonly ConcurrentDictionary<string, CardInfo?> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One instance is enough for a process.</summary>
    public static CardInfoService Shared { get; } = new();

    /// <summary>Load the card pool now (blocking).</summary>
    public void Preload() => _ = CardPool.Value;

    /// <inheritdoc />
    public CardInfo? Get(string cardName)
    {
        if (string.IsNullOrWhiteSpace(cardName)) return null;
        return _cache.GetOrAdd(cardName, static name =>
            CardPool.Value.GetByName(name) is { } e
                ? new CardInfo(e.Name, e.ManaCost ?? "", e.TypeLine ?? "", RulesText(e), e.Power, e.Toughness)
                {
                    Colors = Letters(e.Colors),
                    ColorIdentity = Letters(e.ColorIdentity),
                    Loyalty = e.Loyalty,
                    ManaValue = e.Cmc ?? 0,
                    // The pool keeps a card's top-level fields: a double-faced card has no cost
                    // of its own, a split, flip or adventure card has.
                    IsDoubleFaced = e.Name.Contains(" // ", StringComparison.Ordinal) && string.IsNullOrEmpty(e.ManaCost),
                }
                : null);
    }

    // A card of several faces keeps its rules text in them only; joined as FaceOf splits it.
    private static string RulesText(CardEntity e) =>
        e.Faces.Count > 0 ? string.Join(FaceBreak, e.Faces.Select(f => f.OracleText ?? "")) : e.OracleText ?? "";

    private const string FaceBreak = "\n//\n";

    /// <inheritdoc />
    public CardInfo? GetFace(string faceName)
    {
        if (string.IsNullOrWhiteSpace(faceName) || !Faces.Value.TryGetValue(faceName.Trim(), out var at)) return null;
        var (whole, index) = at;
        return FaceOf(Get(whole), faceName.Trim(), index);
    }

    /// <inheritdoc />
    public CardInfo? GetPrintedFace(string name)
    {
        var info = this.PrintedSpell(name);
        if (info?.FaceOfCard is not { } whole || !Faces.Value.TryGetValue(info.Name, out var at)
            || CardPool.Value.GetByName(whole)?.Faces.ElementAtOrDefault(at.Index) is not { } print)
            return info;

        return info with
        {
            ManaCost = print.ManaCost ?? "",
            TypeLine = print.TypeLine ?? info.TypeLine,
            OracleText = print.OracleText ?? info.OracleText,
            Power = print.Power,
            Toughness = print.Toughness,
            Loyalty = print.Loyalty,
            Colors = print.Colors == null ? info.Colors : Letters(string.Concat(print.Colors)),
        };
    }

    // Every face name of a multi-face card ("Front // Back") to the card's name and the face's index.
    private static readonly Lazy<Dictionary<string, (string Whole, int Index)>> Faces = new(() =>
    {
        var map = new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in CardPool.Value.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            if (!e.Name.Contains(" // ", StringComparison.Ordinal)) continue;
            var parts = e.Name.Split(" // ");
            for (var i = 0; i < parts.Length; i++) map.TryAdd(parts[i], (e.Name, i));
        }
        return map;
    });

    /// <summary>Face <paramref name="index"/> of <paramref name="whole"/>: the matching part of the
    /// joined cost, type line and rules text ("{1}{R} // {W}", "Instant // Instant"). The pool's one
    /// power, toughness and loyalty are the first face's, so another face has none here (the current
    /// values come from the snapshot).</summary>
    public static CardInfo? FaceOf(CardInfo? whole, string faceName, int index)
    {
        if (whole == null) return null;
        static string Part(string joined, string separator, int i)
        {
            var parts = joined.Split(separator);
            return parts.Length > i ? parts[i].Trim() : i == 0 ? joined : "";
        }
        var first = index == 0;
        return new CardInfo(faceName, Part(whole.ManaCost, " // ", index), Part(whole.TypeLine, " // ", index),
            Part(whole.OracleText, FaceBreak, index), first ? whole.Power : null, first ? whole.Toughness : null)
        {
            Colors = whole.Colors,
            ColorIdentity = whole.ColorIdentity,
            Loyalty = first ? whole.Loyalty : null,
            ManaValue = whole.ManaValue,
            IsDoubleFaced = whole.IsDoubleFaced,
            FaceOfCard = whole.Name,
            IsBackFace = !first,
        };
    }

    // The pool stores colours as a JSON array (["U","R"]); keep the letters in W U B R G order.
    private static string Letters(string? json) =>
        new("WUBRG".Where(c => json?.Contains(c, StringComparison.Ordinal) == true).ToArray());
}
