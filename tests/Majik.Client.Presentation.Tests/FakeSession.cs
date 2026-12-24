using System.Collections.Concurrent;
using System.Text.Json;
using Majik.Client.Session;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Tests;

/// <summary>A scriptable <see cref="IGameSession"/> for view-model tests.</summary>
internal sealed class FakeSession(Guid viewerId) : IGameSession
{
    private readonly ConcurrentQueue<SessionMessage> _queue = new();
    private long _seq;

    public Guid ViewerId { get; } = viewerId;

    public GameStateDto? State { get; set; }

    public int StateReads { get; private set; }

    /// <summary>Decides each submit; default accepts.</summary>
    public Func<GameCommand, Task<SubmitResult>> Responder { get; set; } = _ => Task.FromResult(SubmitResult.Ok);

    public List<GameCommand> Submitted { get; } = new();

    public int Concedes { get; private set; }

    public GameStateDto? GetState()
    {
        StateReads++;
        return State;
    }

    public bool TryDequeue(out SessionMessage message) => _queue.TryDequeue(out message!);

    public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default)
    {
        Submitted.Add(command);
        return Responder(command);
    }

    public Task ConcedeAsync()
    {
        Concedes++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Enqueue(EventMessage message) => _queue.Enqueue(message);

    public void Prompt(PromptDto prompt) => _queue.Enqueue(new PromptMessage(prompt));

    public void Event(string type, object payload) =>
        _queue.Enqueue(new EventMessage(new EventDto(Guid.NewGuid(), type, DateTime.UtcNow,
            JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)), ++_seq)));

    public void Replay(string type, object payload) =>
        _queue.Enqueue(new EventMessage(new EventDto(Guid.NewGuid(), type, DateTime.UtcNow,
            JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)), ++_seq)) { IsReplay = true });

    public void End(GameOutcome outcome, Guid? winner, string? fault = null) => _queue.Enqueue(new EndedMessage(outcome, winner, fault));
}
