using System.Diagnostics;
using System.Text.Json;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Tests;

/// <summary>Plays one complete game: the scripted human (<see cref="SimplePromptAnswerer"/>) against the bot.</summary>
internal static class FullGameRunner
{
    /// <summary>A game fails if no message arrives for this long.</summary>
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Plays to the end. Throws <see cref="FullGameFailure"/> on an unanswerable prompt, a
    /// prompt a person could not answer with the controls on screen (<see cref="PromptReach"/>, #93),
    /// a rejected command, a fault or <see cref="Silence"/> without progress.</summary>
    public static async Task<EndedMessage> PlayAsync(LocalGameOptions options, SimplePromptAnswerer answerer,
        Action<PromptDto, GameCommand>? answered = null,
        Action<PromptDto, GameCommand, GameStateDto>? answeredWithState = null,
        SessionTestHooks? hooks = null,
        CastReversals? reversals = null,
        Action<EventDto>? onEvent = null)
    {
        await using var session = LocalGameSession.Start(options, hooks ?? new SessionTestHooks());
        var silence = Stopwatch.StartNew();
        PromptDto? lastPrompt = null;
        var turn = 0;
        var prompts = 0;
        SessionMessage? lastMessage = null;

        FullGameFailure Fail(string what, PromptDto? prompt = null) => new(
            $"{options.PlayerDeck} vs {options.OtherDecksKey} seed {options.Seed}, turn {turn}, after {prompts} prompts: {what}" +
            ((prompt ?? lastPrompt) is { } p ? $"\nprompt: {JsonSerializer.Serialize(p, Json)}" : ""));

        while (true)
        {
            if (!session.TryDequeue(out var message))
            {
                if (silence.Elapsed > Silence) throw Fail($"no new message for {Silence.TotalSeconds:F0} s after {(lastMessage == null ? "nothing" : SessionProbe.Describe(lastMessage))}; the engine is waiting on something the client did not answer");
                await session.WaitForMessageAsync(TimeSpan.FromMilliseconds(250));
                continue;
            }
            silence.Restart();
            lastMessage = message;
            if (message is EventMessage { Event: var seen })
            {
                reversals?.See(seen);
                onEvent?.Invoke(seen);
            }

            switch (message)
            {
                case EventMessage { Event.Type: "TurnStartedEvent" } e
                    when e.Event.Payload.TryGetProperty("turn", out var t) && t.TryGetInt32(out var n):
                    turn = n;
                    break;

                case PromptMessage { Prompt: var prompt }:
                    lastPrompt = prompt;
                    reversals?.SetHuman(prompt.PlayerId);
                    prompts++;
                    var state = session.GetState() ?? throw Fail("no state at a prompt", prompt);
                    // #93: a person could answer it with the controls on screen (every legal choice
                    // has a clickable home; something is always clickable), from the same model the
                    // match screen draws.
                    var model = PromptClassifier.Classify(prompt);
                    if (PromptReach.Check(model, MatchViewBuilder.Build(state, prompt.PlayerId, model), state) is { Count: > 0 } unreachable)
                        throw Fail("not answerable on screen: " + string.Join("; ", unreachable), prompt);
                    GameCommand command;
                    try
                    {
                        command = answerer.Answer(prompt, state);
                    }
                    catch (UnanswerablePromptException ex)
                    {
                        throw Fail($"unanswerable prompt: {ex.Reason}", prompt);
                    }
                    SubmitResult result;
                    try { result = await session.SubmitAsync(command).WaitAsync(Silence); }
                    catch (TimeoutException)
                    {
                        throw Fail($"{command.GetType().Name} neither accepted nor rejected within {Silence.TotalSeconds:F0} s", prompt);
                    }
                    if (!result.Accepted)
                        throw Fail($"{command.GetType().Name} rejected: {result.RejectionReason}\ncommand: " +
                                   JsonSerializer.Serialize<GameCommand>(command, Json) +
                                   $"\nnames: {CardNames(state, JsonSerializer.Serialize<GameCommand>(command, Json))}", prompt);
                    answered?.Invoke(prompt, command);
                    answeredWithState?.Invoke(prompt, command, state);
                    break;

                case EndedMessage { Outcome: GameOutcome.Faulted } ended:
                    throw Fail($"faulted: {ended.FaultText}");

                case EndedMessage ended:
                    return ended;
            }
        }
    }

    /// <summary>Names of the visible cards whose instance ids appear in <paramref name="json"/>, for diagnosis.</summary>
    private static string CardNames(GameStateDto state, string json) => string.Join(", ",
        state.Players
            .SelectMany(p => new[] { p.Hand, p.Battlefield, p.Graveyard, p.Exile }.SelectMany(z => z.Cards))
            .Where(c => c.InstanceId != Guid.Empty && json.Contains(c.InstanceId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(c => $"{c.InstanceId}={c.Name} [{string.Join(" ", c.Types)}]")
            .Distinct());
}

/// <summary>A scripted-human game that did not complete. The message carries deck, seed, turn and prompt JSON.</summary>
public sealed class FullGameFailure(string message) : Exception(message);

/// <summary>Casts the engine took back (CR 734.1: the card went to the stack and came back to the
/// zone it was cast from with no <c>SpellCastEvent</c>), counted per player from the event stream.</summary>
public sealed class CastReversals
{
    private readonly Dictionary<Guid, (string From, Guid? Owner, string Name)> _casting = new();
    /// <summary>The scripted human's player id (from its first prompt).</summary>
    public Guid? HumanId { get; private set; }

    /// <summary>The opponent's (the bot's) reversed casts, by card name, in order.</summary>
    public List<string> Bot { get; } = [];

    /// <summary>The scripted human's (it cancels casts on purpose, e.g. no legal target).</summary>
    public List<string> Human { get; } = [];

    internal void SetHuman(Guid playerId) => HumanId ??= playerId;

    internal void See(EventDto e)
    {
        var p = e.Payload;
        static string? Str(JsonElement p, string k) => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static Guid? Id(JsonElement p, string k) => Guid.TryParse(Str(p, k), out var g) ? g : null;
        if (e.Type == "SpellCastEvent" && Id(p, "cardId") is { } cast) _casting.Remove(cast);
        if (e.Type != "CardMovedEvent" || Id(p, "cardId") is not { } card) return;
        var from = Str(p, "from");
        var to = Str(p, "to");
        if (to == "Stack" && from != null && from != "Stack") _casting[card] = (from, Id(p, "ownerId"), Str(p, "cardName") ?? "?");
        else if (from == "Stack" && _casting.Remove(card, out var c) && c.From == to)
            (c.Owner is { } o && o == HumanId ? Human : Bot).Add(c.Name);
    }
}
