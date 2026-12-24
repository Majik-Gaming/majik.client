using System.Net;
using System.Security.Cryptography;
using System.Text;
using Majik.Client.Presentation.Precons;
using Majik.Client.Session.Precons;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Presentation.Tests;

/// <summary>The precon source against a fake MTGJSON and a fake clock: never touches the network.
/// The decks are invented.</summary>
public sealed class PreconSourceTests : IDisposable
{
    private const string Index = """{"data":[{"code":"ZZZ","fileName":"Invented_ZZZ","name":"Invented","releaseDate":"2000-01-01","type":"Commander Deck"}]}""";
    private const string Deck = """{"data":{"name":"Invented","commander":[{"name":"Some Leader","count":1}],"mainBoard":[{"name":"Forest","count":99}]}}""";
    private const string DeckFile = "Invented_ZZZ";
    private const string Sum = ".sha256";
    private static readonly string IndexUrl = PreconSource.IndexUrl;
    private static readonly string DeckUrl = PreconSource.DeckUrl(DeckFile);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "majik-precon-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSite _site = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2000, 6, 1, 0, 0, 0, TimeSpan.Zero));

    public PreconSourceTests()
    {
        _site.File(IndexUrl, Index);
        _site.File(DeckUrl, Deck);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        else File.Delete(_dir);
    }

    private PreconSource Source() => new(_dir, _site, _time);

    private string[] Files() => Directory.Exists(_dir) ? Directory.GetFiles(_dir).Select(f => Path.GetFileName(f)!).ToArray() : [];

    private async Task<PreconFailure?> Failure()
    {
        using var source = Source();
        var answer = await source.GetIndexAsync();
        answer.Value.Should().BeNull();
        Files().Should().BeEmpty("nothing is half saved");
        return answer.Failure;
    }

    [Fact]
    public async Task NothingIsRequestedOrMade_UntilAskedFor()
    {
        using var source = Source();
        _time.Advance(TimeSpan.FromDays(2));

        _site.Requests.Should().BeEmpty();
        Directory.Exists(_dir).Should().BeFalse();
    }

    [Fact]
    public async Task TheIndexAndADeck_AreFetchedCheckedAndKept()
    {
        using var source = Source();

        var index = await source.GetIndexAsync();
        var deck = await source.GetDeckAsync(DeckFile);

        index.Failure.Should().BeNull();
        index.Value!.Decks.Single().FileName.Should().Be(DeckFile);
        index.FetchedAt.Should().Be(_time.GetUtcNow());
        deck.Value!.Commanders.Should().Equal("Some Leader");
        _site.Requests.Select(r => r.Url).Should().Equal(IndexUrl, IndexUrl + Sum,
            "https://mtgjson.com/api/v5/decks/Invented_ZZZ.json", "https://mtgjson.com/api/v5/decks/Invented_ZZZ.json.sha256");
        Files().Should().HaveCount(2).And.NotContain(f => f.Contains(DeckFile) || f.EndsWith(".part"));
    }

    [Fact]
    public async Task OnlyAGenericUserAgent_IsSent()
    {
        using var source = Source();
        await source.GetIndexAsync();

        _site.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get
            && r.Headers == "Accept: application/json\nUser-Agent: MajikClient/0.1\n");
    }

    [Fact]
    public void TheDefaultHandler_FollowsNoRedirect_AndKeepsNoCookie()
    {
        using var handler = PreconSource.DefaultHandler();
        handler.AllowAutoRedirect.Should().BeFalse();
        handler.UseCookies.Should().BeFalse();
        handler.AutomaticDecompression.Should().Be(DecompressionMethods.None);
        handler.UseDefaultCredentials.Should().BeFalse();
    }

    [Fact]
    public async Task OfflineWithNothingSaved_IsSaidWithoutARequest()
    {
        using var source = Source();
        source.Offline = true;

        (await source.GetIndexAsync()).Failure.Should().Be(PreconFailure.Offline);
        _site.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task OfflineWithASavedCopy_ServesIt_HoweverOld()
    {
        using var source = Source();
        var first = await source.GetIndexAsync();
        source.Offline = true;

        var current = await source.GetIndexAsync();
        _time.Advance(TimeSpan.FromDays(100));
        var old = await source.GetIndexAsync();

        current.Failure.Should().BeNull();
        old.Value!.Decks.Should().ContainSingle();
        old.Failure.Should().Be(PreconFailure.Offline);
        old.FetchedAt.Should().Be(first.FetchedAt);
        _site.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task ASiteThatCannotBeReached_IsOffline()
    {
        _site.Down = true;
        (await Failure()).Should().Be(PreconFailure.Offline);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.PartialContent)]
    public async Task AnyStatusButOk_IsSaidWithItsNumber(HttpStatusCode status)
    {
        _site.Answer(IndexUrl, () => new HttpResponseMessage(status));
        using var source = Source();

        var answer = await source.GetIndexAsync();

        answer.Failure.Should().Be(PreconFailure.HttpError);
        answer.HttpStatus.Should().Be((int)status);
        Files().Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Sorry</html>")]
    [InlineData("""{"data":{}}""")]
    public async Task AFileThatMatchesItsChecksumButCannotBeRead_IsNotSaved(string body)
    {
        _site.File(IndexUrl, body);
        (await Failure()).Should().Be(PreconFailure.Malformed);
    }

    [Fact]
    public async Task AWrongChecksumTwice_FailsAfterTwoPairs()
    {
        _site.Body(IndexUrl + Sum, new string('0', 64));

        (await Failure()).Should().Be(PreconFailure.WrongChecksum);
        _site.Requests.Should().HaveCount(4);
    }

    [Fact]
    public async Task AWrongChecksumOnce_IsTriedAgain()
    {
        var right = Hash(Encoding.UTF8.GetBytes(Index));
        var asked = 0;
        _site.Answer(IndexUrl + Sum, () => Ok(asked++ == 0 ? new string('0', 64) : right + "  DeckList.json\n"));
        using var source = Source();

        (await source.GetIndexAsync()).Value.Should().NotBeNull();
        _site.Requests.Should().HaveCount(4);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc123")]
    [InlineData("zzzz567890123456789012345678901234567890123456789012345678901234")]
    public async Task AChecksumThatIsNone_Fails(string checksum)
    {
        _site.Body(IndexUrl + Sum, checksum);
        (await Failure()).Should().Be(PreconFailure.WrongChecksum);
    }

    [Fact]
    public async Task AChecksumOver256Bytes_IsTooLarge()
    {
        _site.Body(IndexUrl + Sum, Hash(Encoding.UTF8.GetBytes(Index)) + new string(' ', 300));
        (await Failure()).Should().Be(PreconFailure.TooLarge);
    }

    [Theory]
    [InlineData(false, 4, 10L)]
    [InlineData(false, 4, null)]
    [InlineData(true, 8, 10L)]
    [InlineData(true, 8, null)]
    public async Task TooLargeAFile_IsNotReadToItsEnd_WhateverItsLengthSays(bool deck, int megabytes, long? claimed)
    {
        var body = new Zeros(100L * 1024 * 1024);
        _site.Answer(deck ? DeckUrl : IndexUrl, () =>
        {
            var content = new StreamContent(body);
            content.Headers.ContentLength = claimed;
            return new HttpResponseMessage { Content = content };
        });
        using var source = Source();

        var failure = deck ? (await source.GetDeckAsync(DeckFile)).Failure : (await source.GetIndexAsync()).Failure;

        failure.Should().Be(PreconFailure.TooLarge);
        body.Given.Should().BeLessThanOrEqualTo(megabytes * 1024 * 1024 + 64 * 1024);
        Files().Should().BeEmpty();
    }

    [Theory]
    [InlineData(IndexPath)]
    [InlineData(IndexPath + Sum)]
    public async Task ABodyThatNeverEnds_TimesOut(string url)
    {
        var body = new Stalled();
        _site.Answer(url, () => new HttpResponseMessage { Content = new StreamContent(body) });
        using var source = Source();

        var asked = source.GetIndexAsync();
        await body.Reading.Task;
        _time.Advance(PreconSource.TimeLimit - TimeSpan.FromSeconds(1));
        asked.IsCompleted.Should().BeFalse();
        _time.Advance(TimeSpan.FromSeconds(1));

        (await asked).Failure.Should().Be(PreconFailure.TimedOut);
        Files().Should().BeEmpty();
    }

    private const string IndexPath = "https://mtgjson.com/api/v5/DeckList.json";

    [Fact]
    public async Task CancelDuringTheBody_LeavesNothing()
    {
        var body = new Stalled();
        _site.Answer(DeckUrl, () => new HttpResponseMessage { Content = new StreamContent(body) });
        using var source = Source();
        using var cancel = new CancellationTokenSource();

        var asked = source.GetDeckAsync(DeckFile, cancel.Token);
        await body.Reading.Task;
        cancel.Cancel();

        await FluentActions.Awaiting(() => asked).Should().ThrowAsync<OperationCanceledException>();
        Files().Should().BeEmpty();
        (await source.GetIndexAsync()).Value.Should().NotBeNull("the source is still usable");
    }

    [Theory]
    [InlineData("https://example.org/api/v5/DeckList.json")]
    [InlineData("//example.org/x")]
    [InlineData("https://www.mtgjson.com/x")]
    [InlineData("http://mtgjson.com/api/v5/DeckList.json")]
    [InlineData("https://mtgjson.com:444/x")]
    [InlineData("https://name:word@mtgjson.com/x")]
    [InlineData("file:///x")]
    public async Task ARedirectElsewhere_IsNotFollowed(string to)
    {
        _site.Redirect(IndexUrl, to);

        (await Failure()).Should().Be(PreconFailure.HttpError);
        _site.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task TwoRedirectsOnTheSameHost_AreFollowed_AThirdIsNot()
    {
        _site.File("https://mtgjson.com/moved/two", Index);
        _site.Redirect(IndexUrl, "/moved/one");
        _site.Redirect("https://mtgjson.com/moved/one", "https://mtgjson.com/moved/two");
        using (var source = Source())
            (await source.GetIndexAsync()).Value.Should().NotBeNull();

        Directory.Delete(_dir, true);
        _site.Redirect("https://mtgjson.com/moved/two", "/moved/three");
        _site.Requests.Clear();

        (await Failure()).Should().Be(PreconFailure.HttpError);
        _site.Requests.Should().HaveCount(3);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a\\b")]
    [InlineData("%2e%2e")]
    [InlineData("CON")]
    [InlineData("")]
    public async Task ABadFileName_IsNeverRequestedOrWritten(string name)
    {
        using var source = Source();

        (await source.GetDeckAsync(name)).Failure.Should().Be(PreconFailure.Malformed);
        _site.Requests.Should().BeEmpty();
        Directory.Exists(_dir).Should().BeFalse();
    }

    [Fact]
    public async Task NamesThatDifferOnlyInCase_DoNotShareASavedFile()
    {
        _site.File(PreconSource.DeckUrl("invented_zzz"), Deck.Replace("Some Leader", "Other Leader"));
        using var source = Source();

        await source.GetDeckAsync(DeckFile);
        var other = await source.GetDeckAsync("invented_zzz");

        other.Value!.Commanders.Should().Equal("Other Leader");
        (await source.GetDeckAsync(DeckFile)).Value!.Commanders.Should().Equal("Some Leader");
    }

    [Theory]
    [InlineData(false, 23, 25)]
    [InlineData(true, 29 * 24, 31 * 24)]
    public async Task ASavedFile_IsUsedUntilItIsOld(bool deck, int fresh, int old)
    {
        using var source = Source();
        async Task Ask()
        {
            if (deck) (await source.GetDeckAsync(DeckFile)).Value.Should().NotBeNull();
            else (await source.GetIndexAsync()).Value.Should().NotBeNull();
        }

        await Ask();
        _time.Advance(TimeSpan.FromHours(fresh));
        await Ask();
        _site.Requests.Should().HaveCount(2);
        _time.Advance(TimeSpan.FromHours(old - fresh));
        await Ask();
        _site.Requests.Should().HaveCount(4);
    }

    [Fact]
    public async Task WhenANewCopyCannotBeHad_TheOldOneIsGivenWithItsDateAndTheReason()
    {
        using var source = Source();
        var first = await source.GetIndexAsync();
        _time.Advance(TimeSpan.FromHours(25));
        _site.Body(IndexUrl, "not what the checksum says");

        var answer = await source.GetIndexAsync();

        answer.Value!.Decks.Should().ContainSingle();
        answer.Failure.Should().Be(PreconFailure.WrongChecksum);
        answer.FetchedAt.Should().Be(first.FetchedAt);
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("truncated")]
    [InlineData("checksum changed")]
    [InlineData("empty")]
    [InlineData("both rewritten, not a deck")]
    public async Task ASavedFileThatIsNotWhatItShouldBe_IsThrownAwayAndFetchedAgain(string damage)
    {
        using var source = Source();
        await source.GetDeckAsync(DeckFile);
        var saved = Directory.GetFiles(_dir, "*.json").Single();
        switch (damage)
        {
            case "edited": File.WriteAllText(saved, File.ReadAllText(saved).Replace("Forest", "Island")); break;
            case "truncated": File.WriteAllText(saved, File.ReadAllText(saved)[..100]); break;
            case "checksum changed": File.WriteAllText(saved, new string('0', 64) + Deck); break;
            case "empty": File.WriteAllText(saved, ""); break;
            default: File.WriteAllText(saved, Hash("{}"u8.ToArray()) + "{}"); break;
        }

        var answer = await source.GetDeckAsync(DeckFile);

        answer.Value!.Main.Should().Contain(l => l.Name == "Forest");
        _site.Requests.Should().HaveCount(4);

        File.WriteAllText(saved, "{}");
        source.Offline = true;
        (await source.GetDeckAsync(DeckFile)).Value.Should().BeNull();
        Files().Should().BeEmpty();
    }

    [Fact]
    public async Task ACacheThatCannotBeWritten_IsSaid()
    {
        File.WriteAllText(_dir, "a file where the folder should be");
        using var source = Source();

        var answer = await source.GetIndexAsync();

        answer.Failure.Should().Be(PreconFailure.NotSaved);
        answer.Value.Should().BeNull();
    }

    [Fact]
    public async Task TwoCallsAtOnce_MakeOneDownload()
    {
        using var source = Source();

        var answers = await Task.WhenAll(source.GetIndexAsync(), source.GetIndexAsync());

        answers.Should().OnlyContain(a => a.Value != null && a.Failure == null);
        _site.Requests.Should().HaveCount(2);
    }

    /// <summary>The new copy cannot replace the old: on Windows because another program holds the
    /// file, elsewhere because the folder is closed to writing.</summary>
    [Fact]
    public async Task ANewCopyThatCannotBeSaved_LeavesTheOldOneWhole()
    {
        using var source = Source();
        var first = await source.GetIndexAsync();
        _time.Advance(TimeSpan.FromHours(25));
        _site.File(IndexUrl, Index.Replace("Invented\"", "Newer\""));

        PreconAnswer<PreconIndex> answer;
        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(Directory.GetFiles(_dir).Single(), FileMode.Open, FileAccess.Read, FileShare.Read);
            answer = await source.GetIndexAsync();
        }
        else
        {
            var mode = File.GetUnixFileMode(_dir);
            File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            answer = await source.GetIndexAsync();
            File.SetUnixFileMode(_dir, mode);
        }
        source.Offline = true;
        var after = await source.GetIndexAsync();

        answer.Failure.Should().Be(PreconFailure.NotSaved);
        foreach (var old in new[] { answer, after })
        {
            old.Value!.Decks.Single().Name.Should().Be("Invented");
            old.FetchedAt.Should().Be(first.FetchedAt);
        }
        Files().Should().ContainSingle();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static HttpResponseMessage Ok(string body) => new() { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };

    private sealed record Request(string Url, HttpMethod Method, string Headers);

    private sealed class FakeSite : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new();
        public List<Request> Requests { get; } = new();
        public bool Down { get; set; }

        public void Answer(string url, Func<HttpResponseMessage> answer) => _answers[url] = answer;

        public void Body(string url, string body) => Answer(url, () => Ok(body));

        public void File(string url, string body)
        {
            Body(url, body);
            Body(url + Sum, Hash(Encoding.UTF8.GetBytes(body)));
        }

        public void Redirect(string url, string to) => Answer(url, () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
            return response;
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(new Request(url, request.Method, string.Concat(request.Headers
                .OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $"{h.Key}: {string.Join(" ", h.Value)}\n"))));
            if (Down) throw new HttpRequestException("no network");
            return Task.FromResult(_answers.TryGetValue(url, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>A body of zeros that counts what was taken of it.</summary>
    private sealed class Zeros(long length) : Stream
    {
        public long Given { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Given; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var take = (int)Math.Min(count, length - Given);
            Array.Clear(buffer, offset, take);
            Given += take;
            return take;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
