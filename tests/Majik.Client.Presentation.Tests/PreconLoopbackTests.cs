using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Majik.Client.Presentation.Precons;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Presentation.Tests;

/// <summary>The precon source over the handler the game uses and real sockets, on this machine only.
/// The source still asks for https://mtgjson.com: <see cref="ToLoopback"/> sits below it and sends
/// what is meant for that address to the local server, so no rule is loosened for the tests.</summary>
public sealed class PreconLoopbackTests : IDisposable
{
    private const string Index = """{"data":[{"code":"ZZZ","fileName":"Invented_ZZZ","name":"Invented","releaseDate":"2000-01-01","type":"Commander Deck"}]}""";
    private const string IndexPath = "/api/v5/DeckList.json";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "majik-precon-loopback-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2000, 6, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly RawServer _server = new();
    private readonly ToLoopback _handler;
    private readonly PreconSource _source;

    public PreconLoopbackTests()
    {
        _handler = new ToLoopback(_server.Port);
        _source = new PreconSource(_dir, _handler, _time);
    }

    public void Dispose()
    {
        _source.Dispose();
        _server.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static byte[] Ok(byte[] body, string headers = "") =>
        [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\n{headers}\r\n"), .. body];

    private static byte[] Hash(byte[] body) => Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(body)));

    private void ServeIndex(string path, byte[] body, string headers = "")
    {
        _server.Answer(path, Ok(body, headers));
        _server.Answer(path + ".sha256", Ok(Hash(body)));
    }

    private async Task Fails(PreconFailure failure, int? status = null)
    {
        var answer = await _source.GetIndexAsync();
        answer.Value.Should().BeNull();
        answer.Failure.Should().Be(failure);
        answer.HttpStatus.Should().Be(status);
        Directory.Exists(_dir).Should().BeFalse("nothing is half saved");
    }

    [Fact]
    public async Task ARedirectOnTheSite_IsFollowed_AndNoCookieComesBack()
    {
        ServeIndex("/moved", Encoding.UTF8.GetBytes(Index), "Set-Cookie: who=you\r\n");
        _server.Answer(IndexPath, "HTTP/1.1 302 Found\r\nLocation: /moved\r\nSet-Cookie: who=you\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
        _server.Answer(IndexPath + ".sha256", Ok(Hash(Encoding.UTF8.GetBytes(Index))));

        (await _source.GetIndexAsync()).Value!.Decks.Should().ContainSingle();

        _server.Requests.Should().HaveCount(3).And.OnlyContain(r => !r.Contains("Cookie") && !r.Contains("Authorization")
            && !r.Contains("Accept-Encoding") && !r.Contains("Referer") && r.Contains("User-Agent: MajikClient/0.1"));
    }

    [Theory]
    [InlineData("https://127.0.0.1")]
    [InlineData("http://127.0.0.1")]
    public async Task ARedirectToAnotherHostOrToHttp_IsNeverConnectedTo(string to)
    {
        using var other = new RawServer();
        _server.Answer(IndexPath, Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: {to}:{other.Port}/x\r\nContent-Length: 0\r\n\r\n"));

        await Fails(PreconFailure.HttpError, 302);

        other.Connections.Should().Be(0);
        _server.Requests.Should().ContainSingle();
        _handler.Asked.Should().ContainSingle();
    }

    [Fact]
    public async Task ABodyThatStalls_TimesOut()
    {
        _server.Answer(IndexPath, "HTTP/1.1 200 OK\r\nContent-Length: 1000\r\n\r\n{\"data\""u8.ToArray(), thenHold: true);

        var asked = _source.GetIndexAsync();
        await _handler.HeadersCame.Task;
        _time.Advance(PreconSource.TimeLimit);

        (await asked).Failure.Should().Be(PreconFailure.TimedOut);
        Directory.Exists(_dir).Should().BeFalse();
    }

    [Fact]
    public async Task AConnectionDroppedInTheBody_IsNotAShortFile()
    {
        _server.Answer(IndexPath, "HTTP/1.1 200 OK\r\nContent-Length: 1000\r\n\r\n{\"data\""u8.ToArray());
        await Fails(PreconFailure.Offline);
    }

    [Fact]
    public async Task ABodyWithNoLengthAndNoEnd_IsStopped()
    {
        _server.Answer(IndexPath, "HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n"u8.ToArray(), thenZeros: true);
        await Fails(PreconFailure.TooLarge);
    }

    [Fact]
    public async Task ACompressedBody_IsNotExpanded()
    {
        using var small = new MemoryStream();
        using (var gzip = new GZipStream(small, CompressionLevel.SmallestSize)) gzip.Write(new byte[20 * 1024 * 1024]);
        ServeIndex(IndexPath, small.ToArray(), "Content-Encoding: gzip\r\n");

        // Expanded it would be too large; as sent it matches its checksum and is no JSON.
        await Fails(PreconFailure.Malformed);
    }

    [Fact]
    public async Task ARequestToSignIn_IsNotAnswered()
    {
        _server.Answer(IndexPath, "HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Negotiate\r\nWWW-Authenticate: Basic realm=\"x\"\r\nContent-Length: 0\r\n\r\n"u8.ToArray());

        await Fails(PreconFailure.HttpError, 401);
        _server.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task AProxyThatRefuses_IsAFailure_AndTheSiteIsStillAskedOverHttps()
    {
        using var proxy = new RawServer();
        proxy.Answer("mtgjson.com:443", "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"x\"\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
        var handler = PreconSource.DefaultHandler();
        handler.Proxy = new WebProxy($"http://127.0.0.1:{proxy.Port}");
        using var source = new PreconSource(_dir, handler, _time);

        var answer = await source.GetIndexAsync();

        answer.Value.Should().BeNull();
        answer.Failure.Should().Be(PreconFailure.Offline);
        proxy.Requests.Should().OnlyContain(r => r.StartsWith("CONNECT mtgjson.com:443 ") && !r.Contains("Proxy-Authorization"));
    }

    private sealed class ToLoopback : DelegatingHandler
    {
        private readonly int _port;
        public List<string> Asked { get; } = [];
        public TaskCompletionSource HeadersCame { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ToLoopback(int port)
        {
            _port = port;
            var handler = PreconSource.DefaultHandler();
            handler.UseProxy = false;
            InnerHandler = handler;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var asked = request.RequestUri!;
            Asked.Add(asked.AbsoluteUri);
            if (asked.GetLeftPart(UriPartial.Authority) == "https://mtgjson.com")
                request.RequestUri = new Uri($"http://127.0.0.1:{_port}{asked.PathAndQuery}");
            var response = await base.SendAsync(request, ct);
            HeadersCame.TrySetResult();
            return response;
        }
    }

    /// <summary>A server on 127.0.0.1 that sends the bytes it was given for a path and closes.</summary>
    private sealed class RawServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, (byte[] Bytes, bool Hold, bool Zeros)> _answers = [];
        private readonly List<string> _requests = [];
        private int _connections;

        public RawServer()
        {
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Connections => Volatile.Read(ref _connections);

        public IReadOnlyList<string> Requests
        {
            get { lock (_requests) return _requests.ToList(); }
        }

        public void Answer(string path, byte[] bytes, bool thenHold = false, bool thenZeros = false) =>
            _answers[path] = (bytes, thenHold, thenZeros);

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _connections);
                    _ = ServeAsync(client);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            try
            {
                var stream = client.GetStream();
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await stream.ReadAsync(one, _stop.Token) == 0) return;
                    if (one[0] == 0x16) return; // The start of TLS: this server speaks none, so end it at once.
                    head.Append((char)one[0]);
                }
                var request = head.ToString();
                lock (_requests) _requests.Add(request);
                var (bytes, hold, zeros) = _answers.GetValueOrDefault(request.Split(' ')[1],
                    ("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), false, false));
                await stream.WriteAsync(bytes, _stop.Token);
                var more = new byte[64 * 1024];
                while (zeros) await stream.WriteAsync(more, _stop.Token);
                if (hold) await Task.Delay(Timeout.Infinite, _stop.Token);
                client.Client.Shutdown(SocketShutdown.Send);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }
}
