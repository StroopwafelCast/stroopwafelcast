using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace StroopwafelCast.Tests.Auth;

/// <summary>What works without signing in: this list and nothing else. A new endpoint that must be open is added here.</summary>
public sealed partial class OpenEndpointsTests : IAsyncLifetime
{
    private static readonly string[] Open =
    [
        // Before anyone can sign in.
        "GET /api/health", "GET /api/branding", "GET /api/branding/icon", "GET /api/branding/banner", "GET /api/branding/manifest.webmanifest",
        "POST /api/setup", "GET /api/setup/status",
        // Signing in and out.
        "POST /api/auth/login", "POST /api/auth/token", "POST /api/auth/logout",
        "POST /api/auth/codes", "POST /api/auth/codes/poll", "POST /api/auth/codes/cancel",
        "POST /api/auth/provider", "GET /api/auth/provider/app", "POST /api/auth/provider/app", "POST /api/auth/provider/token",
        "GET /api/auth/provider/callback", "GET /api/auth/provider/pending", "DELETE /api/auth/provider/pending",
        // Signed in another way: a token in the address, an app password.
        "GET /api/livetv/proxy/{token}/{**rest}", "GET,POST,HEAD /rest/{method}", "GET,HEAD /rest/radio/{key}/{file}",
        // Nothing there: 404, and the web app itself.
        "* /api/{**path}", "GET,HEAD {*path:nonfile}",
    ];

    private readonly string _data = Directory.CreateTempSubdirectory("stroopwafelcast-open-").FullName;
    private WebApplicationFactory<Program> _app = null!;

    public ValueTask InitializeAsync()
    {
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("StroopwafelCast:DataDir", _data);
            b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
            b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
            b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
            b.ConfigureTestServices(s => s.RemoveAll<IHostedService>());
        });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_data, recursive: true);
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Parameter { get; }

    private static string Methods(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? string.Join(',', methods) : "*";

    [Fact]
    public async Task Everything_else_needs_someone_signed_in()
    {
        using var client = _app.CreateClient();
        var endpoints = _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.True(endpoints.Count > 200, $"{endpoints.Count} endpoints");

        var open = endpoints.Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null || e.Metadata.GetMetadata<IAuthorizeData>() is null)
            .Select(e => $"{Methods(e)} {e.RoutePattern.RawText!.TrimEnd('/')}").Distinct();
        Assert.Equal(Open.Order(), open.Order());

        // And they do refuse, before anything looks at the request.
        foreach (var endpoint in endpoints.Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null))
        {
            var path = Parameter.Replace(endpoint.RoutePattern.RawText!, p => p.Value.Contains(":guid") ? Guid.Empty.ToString() : p.Value.Contains(":int") || p.Value.Contains(":long") ? "1" : "x");
            using var request = new HttpRequestMessage(new HttpMethod(Methods(endpoint).Split(',')[0]), path);
            request.Headers.Add("X-StroopwafelCast-Request", "1");
            if (request.Method != HttpMethod.Get) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{request.Method} {path}: {(int)response.StatusCode}");
        }
    }
}
