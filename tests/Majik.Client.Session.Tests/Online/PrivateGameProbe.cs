using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Majik.Client.Session.Online;
using Majik.Client.Session.Online.Transport;
using Majik.Core.Api;
using Majik.Core.Game;
using Majik.Core.Zones;

namespace Majik.Client.Session.Tests.Online;

/// <summary>What the trusted host can see of a private game, for the tests of #340.</summary>
internal static class PrivateGameProbe
{
    private delegate object FromRoot(ReadOnlySpan<byte> root);

    /// <summary>A private game with a fixed root and its own ID key, so two games differ only in
    /// their ids. The engine keeps this seam for its own tests (internal), so it is reached by
    /// reflection here and nowhere else.</summary>
    public static Func<Func<GameSetup>, GameFacade> FixedKeys(byte root, byte idKey)
    {
        // Resolve on the test thread. A missing engine member must fail here by name,
        // before the host starts accepting peers on a background task.
        var core = typeof(GameSetup).Assembly;
        const BindingFlags factory = BindingFlags.Static | BindingFlags.NonPublic;
        var type = core.GetType("Majik.Core.Random.PrivateGameRandomness", throwOnError: true)!;
        var fromRoot = type.GetMethod("FromRoot", factory)
            ?? throw new MissingMethodException(type.FullName, "FromRoot");
        var makeRandomness = fromRoot.CreateDelegate<FromRoot>();
        var idType = core.GetType("Majik.Core.Game.KeyedIdSource", throwOnError: true)!;
        var makeIds = idType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [typeof(byte[]), typeof(bool)])
            ?? throw new MissingMethodException(idType.FullName, ".ctor(byte[], bool)");
        var create = typeof(GameFacade).GetMethod(nameof(GameFacade.CreatePrivate), factory)
            ?? throw new MissingMethodException(typeof(GameFacade).FullName, nameof(GameFacade.CreatePrivate));
        return setup =>
        {
            var randomness = makeRandomness(Enumerable.Repeat(root, 32).ToArray());
            var ids = makeIds.Invoke([Enumerable.Repeat(idKey, 32).ToArray(), false]);
            return (GameFacade)create.Invoke(null, [setup, randomness, ids, null])!;
        };
    }

    /// <summary>Every seat's library, top first, as the trusted host holds it.</summary>
    public static List<(Guid Id, string Name)> Libraries(GameFacade facade) =>
        facade.SeatsAsSetUp.SelectMany(p => p.Zones.GetZone(ZoneType.Library).GetCards())
            .Select(c => (c.InstanceId, c.Name)).ToList();

    /// <summary>The secret root a save holds (null for a seeded game's save).</summary>
    public static string? Root(GameSnapshot snapshot) => Replay(snapshot).GetProperty("Root").GetString();

    public static string Mode(GameSnapshot snapshot) => Replay(snapshot).GetProperty("Mode").GetString()!;

    private static JsonElement Replay(GameSnapshot snapshot) =>
        JsonSerializer.SerializeToElement(snapshot).GetProperty("Replay");
}

/// <summary>Records every frame the host writes, as the bytes on the link.</summary>
internal sealed class TappedHost(IHostTransport inner) : IHostTransport
{
    private readonly ConcurrentQueue<byte[]> _frames = new();

    /// <summary>The JSON of each frame the host sent, in order per link.</summary>
    public IReadOnlyList<byte[]> Frames => _frames.ToArray();

    public async IAsyncEnumerable<IncomingPeer> AcceptAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var peer in inner.AcceptAsync(ct))
            yield return peer with { Stream = new Tap(peer.Stream, _frames) };
    }

    public bool TryAdmit(string peerId) => inner.TryAdmit(peerId);
    public ValueTask AdmittedAsync(string peerId) => inner.AdmittedAsync(peerId);
    public ValueTask RefusedAsync(string peerId) => inner.RefusedAsync(peerId);
    public ValueTask DisposeAsync() => inner.DisposeAsync();

    // Framing writes one whole frame (4-byte length, payload) per write.
    private sealed class Tap(Stream stream, ConcurrentQueue<byte[]> frames) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => stream.Flush();
        public override Task FlushAsync(CancellationToken ct) => stream.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => stream.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            frames.Enqueue(buffer[4..].ToArray());
            return stream.WriteAsync(buffer, ct);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) stream.Dispose();
            base.Dispose(disposing);
        }
    }
}
