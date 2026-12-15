using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>Hand-made view and prompt objects.</summary>
internal static class Make
{
    public static readonly Guid Me = Guid.NewGuid();
    public static readonly Guid Bot = Guid.NewGuid();

    public static CardView Card(string name = "Mountain", bool land = true, bool tapped = false,
        CardHighlight highlight = CardHighlight.None, Guid? id = null, int? power = null, int? toughness = null,
        Dictionary<string, int>? counters = null, IReadOnlyList<AbilityRefDto>? activatable = null) =>
        new(id ?? Guid.NewGuid(), name, land ? "" : "{R}", land ? ["Land"] : ["Creature"], power, toughness, tapped, false,
            counters ?? new Dictionary<string, int>(), [], activatable ?? [], [], highlight);

    public static PlayerView Player(Guid id, string name) =>
        PlayerView.Empty(id) with { Name = name, Life = 20 };

    public static MatchView View(bool yourTurn = true, string phase = "PreCombatMain", IReadOnlyList<StackItemView>? stack = null) =>
        new(Guid.NewGuid(), Me, 3, phase, yourTurn ? Me : Bot, null, [Player(Me, "You"), Player(Bot, "Bot")], stack ?? [], 1);

    /// <summary>A table of you and <paramref name="others"/> more players, in seat order after you.</summary>
    public static MatchView Table(params PlayerView[] others) =>
        View() with { Players = [Player(Me, "You"), .. others] };

    public static PromptDto Dto(params string[] kinds) => new(Guid.NewGuid(), Me, kinds);

    public static PriorityPrompt Priority(Guid[]? lands = null, Guid[]? casts = null, AbilityRefDto[]? abilities = null,
        TurnFaceUpOptionDto[]? turnUp = null) =>
        (PriorityPrompt)PromptClassifier.Classify(Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto(lands ?? [], casts ?? [], abilities ?? [], TurnFaceUpOptions: turnUp),
        });

    public static AbilityRefDto Ability(string kind) => new(Guid.NewGuid(), Guid.NewGuid(), kind);

    public static CardSnapshotDto Snapshot(string name, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), name, "{1}", ["Instant"], null, null, false, false, []);

    /// <summary>A card-info service over a fixed table.</summary>
    public sealed class Cards(params CardInfo[] infos) : ICardInfoService
    {
        public CardInfo? Get(string cardName) => infos.FirstOrDefault(i => i.Name == cardName);
    }
}
