using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session;

/// <summary>
/// The only thing the rest of the client knows about a game. Local play implements it with
/// <see cref="LocalGameSession"/>; online play (M2) will add a remote implementation over the
/// same DTOs.
/// <para>Threading: every member is safe to call from any thread. Engine callbacks never run
/// client code; they only enqueue <see cref="SessionMessage"/>s that the UI thread drains with
/// <see cref="TryDequeue"/>.</para>
/// </summary>
public interface IGameSession : IAsyncDisposable
{
    /// <summary>Seat id of the local player.</summary>
    Guid ViewerId { get; }

    /// <summary>Viewer-masked snapshot (CR 706); null before the game exists.</summary>
    GameStateDto? GetState();

    /// <summary>Thread-safe; the UI thread drains it. An <see cref="EndedMessage"/> is always
    /// the last message a session produces.</summary>
    bool TryDequeue(out SessionMessage message);

    /// <summary>Submit a command for the local player. A command the engine rejects comes back
    /// as <c>Accepted == false</c> with a reason; this never throws for a rejection.
    /// A command whose <see cref="GameCommand.PlayerId"/> is <see cref="Guid.Empty"/> is
    /// stamped with <see cref="ViewerId"/>.</summary>
    Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default);

    /// <summary>The local player concedes (CR 104.3a). Produces <c>EndedMessage(Lost)</c>.</summary>
    Task ConcedeAsync();
}

/// <summary>Something the session tells the UI: a prompt, event, snapshot refresh or end.</summary>
public abstract record SessionMessage;

/// <summary>A fresh viewer-masked snapshot is available through <see cref="IGameSession.GetState"/>.</summary>
internal sealed record SnapshotChangedMessage : SessionMessage
{
    internal static readonly SnapshotChangedMessage Instance = new();
    private SnapshotChangedMessage() { }
}

/// <summary>The engine awaits a command from the local player.</summary>
public sealed record PromptMessage(PromptDto Prompt) : SessionMessage;

/// <summary>A different seat is choosing a card name. The public notice carries only the seat.</summary>
public sealed record AwaitingCardNameMessage(Guid? PlayerId) : SessionMessage;

/// <summary>An engine event, already masked for the viewer. <see cref="EventDto.Seq"/> is monotonic.</summary>
public sealed record EventMessage(EventDto Event) : SessionMessage
{
    /// <summary>A missed event delivered on resume. It belongs in game history.</summary>
    public bool IsReplay { get; init; }
}

/// <summary>The game is over. <paramref name="FaultText"/> is set only for
/// <see cref="GameOutcome.Faulted"/>.</summary>
public sealed record EndedMessage(GameOutcome Outcome, Guid? WinnerId, string? FaultText) : SessionMessage;

/// <summary>Outcome from the local player's point of view.</summary>
public enum GameOutcome { Won, Lost, Draw, Faulted }

/// <summary>Result of <see cref="IGameSession.SubmitAsync"/>.</summary>
public readonly record struct SubmitResult(bool Accepted, string? RejectionReason)
{
    public static SubmitResult Ok { get; } = new(true, null);
    public static SubmitResult Rejected(string reason) => new(false, reason);
}
