using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Scanning;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Runs <see cref="LibraryHealth"/> every <see cref="ScanOptions.CheckFoldersSeconds"/>.</summary>
public sealed class LibraryHealthService(LibraryHealth health, IOptions<StroopwafelCastOptions> options, ILogger<LibraryHealthService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = options.Value.Scan.CheckFoldersSeconds;
        if (seconds <= 0) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); // keep startup quick
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
            do
            {
                try
                {
                    await health.CheckAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not check the library folders");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
