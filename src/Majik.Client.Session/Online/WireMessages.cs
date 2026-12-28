using System.Text.Json;
using System.Text.Json.Serialization;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Online;

/// <summary>
/// One frame of the online protocol. The set is closed: only the types listed here can be named
/// by <c>$type</c>, and anything else is a <see cref="ProtocolException"/>.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(Hello), "hello")]
[JsonDerivedType(typeof(Welcome), "welcome")]
[JsonDerivedType(typeof(Refused), "refused")]
[JsonDerivedType(typeof(Batch), "batch")]
[JsonDerivedType(typeof(Submit), "submit")]
[JsonDerivedType(typeof(Result), "result")]
[JsonDerivedType(typeof(Concede), "concede")]
[JsonDerivedType(typeof(Ping), "ping")]
[JsonDerivedType(typeof(Bye), "bye")]
[JsonDerivedType(typeof(Resume), "resume")]
[JsonDerivedType(typeof(Resumed), "resumed")]
public abstract record WireMessage;

/// <summary>The guest's first frame.</summary>
public sealed record Hello(int Protocol, string BuildId, string CardPool, string JoinCode, string Name, string Deck) : WireMessage;

/// <summary>The host admits the guest: the guest plays <paramref name="GuestPlayerId"/>, in the
/// host's <paramref name="Format"/> (<see cref="MatchFormat.Id"/>, #183).</summary>
public sealed record Welcome(Guid GuestPlayerId, string HostName, string HostDeck, string ResumeToken, string Format) : WireMessage;

/// <summary>The host turns a hello or resume away; <paramref name="Text"/> is shown to the guest.</summary>
public sealed record Refused(RefusalReason Reason, string Text) : WireMessage;

public enum RefusalReason { WrongCode, VersionMismatch, UnknownDeck, GameFull, BadName, ProtocolError, BadToken, GameOver, IllegalDeck }

/// <summary>Host to guest: the guest seat's messages since the last batch and the state after
/// them. The guest applies the state first, so it never shows a prompt before its state. Without
/// messages only the state changed.</summary>
public sealed record Batch(long Seq, IReadOnlyList<WireSessionMessage> Messages, GameStateDto? State) : WireMessage;

/// <summary>Guest to host: a command, with an id its <see cref="Result"/> repeats.</summary>
public sealed record Submit(Guid Id, GameCommand Command) : WireMessage;

public sealed record Result(Guid Id, bool Accepted, string? Reason) : WireMessage;

public sealed record Concede : WireMessage;

public sealed record Ping : WireMessage;

public sealed record Bye(ByeReason Reason) : WireMessage;

public enum ByeReason { GameEnded, HostQuit, GuestQuit }

/// <summary>A guest coming back: its token and the last batch it applied.</summary>
public sealed record Resume(string ResumeToken, long LastSeq) : WireMessage;

public sealed record Resumed(long NextSeq) : WireMessage;

/// <summary>The wire form of a <see cref="SessionMessage"/> (which stays free of wire concerns).</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(WirePrompt), "prompt")]
[JsonDerivedType(typeof(WireAwaitingCardName), "awaitingCardName")]
[JsonDerivedType(typeof(WireEvent), "event")]
[JsonDerivedType(typeof(WireEnded), "ended")]
public abstract record WireSessionMessage
{
    public static WireSessionMessage From(SessionMessage message) => message switch
    {
        PromptMessage p => new WirePrompt(p.Prompt),
        AwaitingCardNameMessage a => new WireAwaitingCardName(a.PlayerId),
        EventMessage e => new WireEvent(e.Event),
        EndedMessage x => new WireEnded(x.Outcome, x.WinnerId, x.FaultText),
        _ => throw new ArgumentException($"No wire form for {message.GetType().Name}.", nameof(message)),
    };

    public abstract SessionMessage ToSession();
}

public sealed record WirePrompt(PromptDto Prompt) : WireSessionMessage
{
    public override SessionMessage ToSession() => new PromptMessage(Prompt);
}

public sealed record WireAwaitingCardName(Guid? PlayerId) : WireSessionMessage
{
    public override SessionMessage ToSession() => new AwaitingCardNameMessage(PlayerId);
}

public sealed record WireEvent(EventDto Event) : WireSessionMessage
{
    public override SessionMessage ToSession() => new EventMessage(Event);
}

public sealed record WireEnded(GameOutcome Outcome, Guid? WinnerId, string? FaultText) : WireSessionMessage
{
    public override SessionMessage ToSession() => new EndedMessage(Outcome, WinnerId, FaultText);
}

/// <summary>Anything the peer sent that is not a well-formed frame of the protocol.</summary>
public sealed class ProtocolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The one JSON configuration of the wire.</summary>
public static class WireJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        MaxDepth = WireConstants.MaxJsonDepth,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        WriteIndented = false,
        // System.Text.Json writes IReadOnlySet<T> but cannot create one when reading (an
        // interface); engine DTOs use it (RevealView.EligibleInstanceIds).
        Converters = { new ReadOnlySetConverterFactory() },
    };

    public static byte[] Serialize(WireMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    /// <summary>Reads one message; anything malformed, unknown or too deep is a <see cref="ProtocolException"/>.</summary>
    public static WireMessage Deserialize(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return JsonSerializer.Deserialize<WireMessage>(utf8, Options)
                   ?? throw new ProtocolException("The frame is null.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            throw new ProtocolException($"Malformed frame: {ex.Message}", ex);
        }
    }
}
