using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Logs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Tests.Logs;

/// <summary>Nobody writes a log line of their own through a value in one.</summary>
public sealed class OneLineValuesTests
{
    [Theory]
    [InlineData("Films/Café (2020).mkv", "Films/Café (2020).mkv")]
    [InlineData("first\nsecond\r\nthird\r", "first | second | third")]
    [InlineData("\n\none\n\n\ntwo", "one | two")]
    [InlineData("one\u2028two\u2029three\u0085four", "one | two | three | four")]
    [InlineData("a\tb\u001b[31mc\0", "a b [31mc ")]
    [InlineData("\n", "")]
    public void A_value_stays_on_its_line(string value, string logged) => Assert.Equal(logged, OneLineValues.Clean(value));

    [Fact]
    public async Task The_log_of_the_app_has_no_forged_lines()
    {
        var data = Directory.CreateTempSubdirectory("stroopwafelcast-lines-").FullName;
        try
        {
            await using (var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Production");
                b.UseSetting("StroopwafelCast:DataDir", data);
                b.UseSetting("StroopwafelCast:Transcoding:DetectAtStartup", "false");
                b.UseSetting("StroopwafelCast:LiveTv:Tuners:Enabled", "false");
                b.UseSetting("StroopwafelCast:Radio:Tuners:Enabled", "false");
                b.ConfigureTestServices(s => s.RemoveAll<IHostedService>());
            }))
            {
                const string forged = "2026-11-16 00:06:08.314 +01:00 [WRN] StroopwafelCast.SignIn: Sign-in failed for baker from 203.0.113.9 (outside)";
                app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("StroopwafelCast.Test")
                    .LogWarning(new InvalidOperationException("Made up"), "Could not read {Path} of {Size} bytes", "film\n" + forged, 12);
            }

            var entries = LogParser.Parse(await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(Path.Combine(data, "logs"))), TestContext.Current.CancellationToken));
            Assert.DoesNotContain(entries, e => e.Source == "StroopwafelCast.SignIn" && e.Message.StartsWith("Sign-in failed", StringComparison.Ordinal));
            var entry = Assert.Single(entries, e => e.Source == "StroopwafelCast.Test");
            Assert.StartsWith("Could not read film | 2026-11-16 00:06:08.314", entry.Message, StringComparison.Ordinal);
            Assert.EndsWith("(outside) of 12 bytes", entry.Message, StringComparison.Ordinal);
            Assert.Contains("Made up", entry.Detail);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(data, recursive: true);
        }
    }
}
