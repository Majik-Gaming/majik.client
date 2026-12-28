using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using MatchScreen = Majik.Client.Game.Scenes.Match;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table.Prompts;

/// <summary>
/// Drives the screen while one prompt is pending: says what is asked in the action cluster,
/// adds its marks to the board, turns clicks into a selection and the selection into an
/// <see cref="Intents"/> call. One controller per prompt family; <see cref="For"/> picks it
/// from <see cref="PromptSurfaces"/>. No legality is decided here.
/// </summary>
public abstract class PromptController : IBoardOverlay
{
    protected PromptController(MatchScreen screen) => Screen = screen;

    protected MatchScreen Screen { get; }
    protected MatchViewModel Vm => Screen.Vm;
    protected MatchView View => Screen.Vm.View;
    protected ActionCluster Cluster => Screen.Cluster;

    public static PromptController For(MatchScreen screen, PromptModel? prompt)
    {
        if (prompt == null) return new WaitingController(screen);
        // Cards picked from your own hand (a discard): in the hand itself, not a modal.
        if (prompt is ChoicePrompt c && !c.IsEmptyRequired && HandPick.Applies(c, screen.Vm.View.You.Hand.Select(h => h.InstanceId)))
            return new HandPickController(screen, c);
        return PromptSurfaces.For(prompt) switch
        {
            PromptSurface.Board => prompt switch
            {
                PriorityPrompt p => new PriorityController(screen, p),
                TargetsPrompt t => new TargetsController(screen, t),
                AttackersPrompt a => new AttackersController(screen, a),
                BlockersPrompt b => new BlockersController(screen, b),
                PayManaPrompt m => new ManaController(screen, m),
                _ => new UnknownController(screen, prompt),
            },
            PromptSurface.ModalRow => new CardRowController(screen, prompt),
            PromptSurface.Fan when prompt is LibraryPickPrompt l => new FanController(screen, l),
            PromptSurface.Fan when prompt is ChoicePrompt z => new ZoneChoiceController(screen, z),
            PromptSurface.ModalPiles => new PilesController(screen, prompt),
            PromptSurface.ModalList => new ListController(screen, prompt),
            PromptSurface.ManaUnits when prompt is PayManaPrompt f => new FloatingManaController(screen, f),
            PromptSurface.Number => new NumberController(screen, prompt),
            PromptSurface.CardName when prompt is CardNamePrompt n => new CardNameController(screen, n),
            PromptSurface.Question => new QuestionController(screen, prompt),
            _ => new UnknownController(screen, prompt),
        };
    }

    /// <summary>The prompt just arrived.</summary>
    public virtual void Enter() { }

    /// <summary>The prompt was answered or replaced (also when the screen closes).</summary>
    public virtual void Exit() { }

    /// <summary>A new view arrived while the same prompt is still pending (e.g. after a refusal).</summary>
    public virtual void Refresh() { }

    /// <summary>Space: the big button.</summary>
    public virtual void Primary() => Cluster.PressPrimary();

    /// <summary>Esc.</summary>
    public virtual void Cancel() { }

    /// <summary>A key the screen did not take; true when the prompt used it.</summary>
    public virtual bool KeyPressed(Key key) => false;

    /// <summary>A choice is half made: the shown board stays where it is (table layout design).</summary>
    public virtual bool HalfMade => false;

    /// <summary>The player is waiting to be answered (not passed by the client itself).</summary>
    public virtual bool Asks => true;

    /// <summary>The player whose attackers are being blocked: their board is shown (CR 509.1).</summary>
    public virtual Guid? BlockingAgainst => null;

    public virtual void CardClicked(CardNode node) { }

    public virtual void PlayerClicked(Guid playerId) { }

    public virtual void Hover(CardNode? node) { }

    public virtual bool PlayerSelectable(Guid playerId) => false;

    public virtual bool PlayerChosen(Guid playerId) => false;

    /// <summary>Whether this prompt has picked <paramref name="permanentId"/>: the board draws the picked
    /// members of a pile apart, so the next one can be clicked (<c>Ui.Board.LandGroups</c>). Null: the
    /// prompt takes no pick of it. A pile it does pick from keeps both places for as long as it asks,
    /// so no card moves under the pointer. Every controller says, so a new multi-pick cannot leave
    /// permanents under a pile.</summary>
    public abstract bool? Picked(Guid permanentId);

    /// <summary>A status line for a player plate (e.g. "Taking up to 3"), or null.</summary>
    public virtual string? PlateStatus(Guid playerId) => null;

    public virtual IEnumerable<Arrow> Arrows() => [];

    /// <summary>#92: the cards in <paramref name="ownerId"/>'s <paramref name="zone"/> pile this prompt
    /// lets you act on (<see cref="PickHomes.InPile"/>), lighting the pile; <c>Choose</c> = a pick
    /// (cyan), else a cast or use (gold).</summary>
    public virtual (IReadOnlyList<Guid> Ids, bool Choose) Pile(Guid ownerId, string zone) => ([], false);

    /// <summary>A lit card was clicked in a browsed pile: answered as a click on the board would be.</summary>
    public virtual void PilePicked(Guid cardInstanceId) { }

    /// <summary>The verb for the lit cards of a browsed pile ("cast", "use").</summary>
    public virtual string PileVerb(Guid ownerId, string zone) => "cast";

    /// <summary>The prompt shows the zone fan itself: the screen leaves a held one to it.</summary>
    public virtual bool OwnsFan => false;

    /// <summary>A click on a pile this prompt shows in its own fan (#153): true when handled (the fan
    /// was put away or brought back); else the pile opens to browse.</summary>
    public virtual bool TogglePile(PileRef pile) => false;

    /// <summary>Autoplay screenshots: put the screen in a representative mid-choice state.</summary>
    public virtual void DebugStage() { }

    public virtual CardLook Look(CardView card, BoardZone zone, CardLook fallback) => fallback;

    public virtual (string? Text, CardGlow Colour) Tag(CardView card, BoardZone zone) => (null, CardGlow.None);

    public virtual CardLook StackLook(StackItemView item, CardLook fallback) => fallback;

    /// <summary>Send an answer without blocking the frame; a refusal comes back as LastRejection.</summary>
    protected void Submit(GameCommand command)
    {
        if (Vm.IsSubmitting) return;
        _ = Vm.Submit(command);
    }

    protected void Restyle() => Screen.Restyle();

    protected Vector2? CentreOf(Guid id) => Screen.Board.CentreOf(id);

    /// <summary>Just under a player's plate (its zone row), under the life total, in board
    /// coordinates; null when the player has no plate.</summary>
    protected Vector2? PlateFoot(Guid playerId)
    {
        if (Screen.PlateOf(playerId) is not { } plate) return null;
        var r = plate.GetGlobalRect();
        return new Vector2(Screen.Centre(plate.LifeRing).X, r.End.Y - Screen.Board.GetGlobalRect().Position.Y + 8);
    }

    /// <summary>Just over a player's plate, above the life total, in board coordinates; null when
    /// the player has no plate.</summary>
    protected Vector2? PlateHead(Guid playerId)
    {
        if (Screen.PlateOf(playerId) is not { } plate) return null;
        var r = plate.GetGlobalRect();
        return new Vector2(Screen.Centre(plate.LifeRing).X, r.Position.Y - Screen.Board.GetGlobalRect().Position.Y - 8);
    }

    protected string NameOf(Guid id) =>
        View.FindCard(id)?.Name
        ?? (id == View.You.Id ? "you" : View.OtherName(id))
        ?? View.Stack.FirstOrDefault(s => s.Id == id)?.Description
        ?? "?";

    /// <summary>F6 (#150): pass every priority window until your next turn; clicking it again turns it off.</summary>
    protected static SecondaryAction YieldToggle(MatchScreen screen) =>
        new(screen.Yield.On ? "Yielding  ·  F6" : "Yield  ·  F6", screen.ToggleYield, Toggled: screen.Yield.On,
            Tooltip: "Pass every priority window until your next turn. Blockers, targets and choices still ask.");

    protected static SecondaryAction FullControlToggle(MatchScreen screen) =>
        new(screen.Settings.FullControl ? "Full control: on" : "Full control", () =>
        {
            screen.Settings.FullControl = !screen.Settings.FullControl;
            screen.Settings.Save();
            screen.Cluster.SetSecondary(FullControlToggle(screen));
        }, Toggled: screen.Settings.FullControl,
            Tooltip: "Stop at every priority window, even when you can only make mana");
}

/// <summary>No prompt for you: the engine or the bot is acting.</summary>
public sealed class WaitingController(MatchScreen screen) : PromptController(screen)
{
    public override bool? Picked(Guid permanentId) => null;

    public override bool Asks => false;

    public override void Enter()
    {
        var v = View;
        if (Vm.Ended != null)
            Cluster.Set("The game is over", "");
        else if (v.TurnNumber == 0)
            Cluster.Set("Dealing opening hands", "");
        else
            // From the snapshot's priority holder, the stack and the latest events only (never
            // from whose turn it is).
        {
            var waiting = EngineActivity.Waiting(v, null, Vm.Activity, Vm.CardNameChooser);
            Cluster.Set(waiting?.Title ?? "Working…", waiting?.Detail ?? "");
        }
        Cluster.SetPrimary("Waiting", null);
        Cluster.SetSecondary(FullControlToggle(Screen), YieldToggle(Screen));
    }

    public override void Refresh() => Enter();
}
