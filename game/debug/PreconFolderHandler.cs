#if DEBUG
using System.Net;

namespace Majik.Client.Game.Debug;

/// <summary>Debug (<c>--precon-source=</c>, scenarios): the precon site as the files of a folder, by
/// the last part of the address. No request leaves the machine.</summary>
internal sealed class PreconFolderHandler(string folder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, Path.GetFileName(request.RequestUri!.AbsolutePath));
        return Task.FromResult(File.Exists(path)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(path)) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
#endif
