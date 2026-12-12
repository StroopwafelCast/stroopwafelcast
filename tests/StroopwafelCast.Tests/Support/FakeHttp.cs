using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace StroopwafelCast.Tests.Support;

/// <summary>
/// Stands in for every outside server a test talks to (TMDB, playlists, Jellyfin, Plex, music info). Records each request
/// and answers through <see cref="Respond"/>: 404 unless a test says otherwise, so nothing ever leaves the process.
/// </summary>
public sealed class FakeHttp : HttpMessageHandler
{
    public ConcurrentQueue<Uri> Requests { get; } = new();

    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
        (_, _) => Task.FromResult(Status(HttpStatusCode.NotFound));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request.RequestUri!);
        return Respond(request, cancellationToken);
    }

    public static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status) { Content = new StringContent("{}") };

    /// <summary>A file from the test project's output folder, such as <c>Metadata/Fixtures/film.json</c>.</summary>
    public static string Fixture(params string[] path) =>
        File.ReadAllText(Path.Combine([AppContext.BaseDirectory, .. path]));

    /// <summary>A tiny valid JPEG, for image downloads.</summary>
    public static HttpResponseMessage Jpeg(int width = 60, int height = 90)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        canvas.Clear(SkiaSharp.SKColors.SteelBlue);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        var content = new ByteArrayContent(data.ToArray());
        content.Headers.ContentType = new("image/jpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}

/// <summary>Hands out clients on one handler, for services built by hand instead of through the host.</summary>
public sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
}
