using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace StroopwafelCast.Tests.Infrastructure;

public sealed class HealthTests
{
    [Fact]
    public async Task Only_someone_signed_in_sees_the_commit()
    {
        var data = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-health-{Guid.NewGuid():N}");
        Directory.CreateDirectory(data);
        try
        {
            await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Production");
                b.UseSetting("StroopwafelCast:DataDir", data);
                b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
                b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
                b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
                b.ConfigureTestServices(s => s.RemoveAll<IHostedService>());
            });
            using var client = app.CreateClient();
            var stranger = await client.GetFromJsonAsync<JsonElement>("/api/health");
            Assert.Equal(AppVersion.Version, stranger.GetProperty("version").GetString());
            Assert.Null(stranger.GetProperty("commit").GetString());

            var user = new User { Username = "bakker", NormalizedUsername = User.Normalize("bakker") };
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<StroopwafelCastDbContext>();
                db.Users.Add(user);
                await db.SaveChangesAsync();
            }
            var token = await app.Services.GetRequiredService<AppTokens>().IssueAsync(user, "Test", default);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.NotNull(AppVersion.Commit);
            Assert.Equal(AppVersion.Commit, (await client.GetFromJsonAsync<JsonElement>("/api/health")).GetProperty("commit").GetString());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(data, recursive: true);
        }
    }
}
