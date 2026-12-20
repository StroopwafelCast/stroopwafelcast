using StroopwafelCast.Core.Images;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Runs <see cref="ArtworkPrefetcher"/>, and asks for one pass shortly after startup, so artwork earlier versions only
/// fetched on first view (or a lost connection left) comes in without waiting for the next scan.
/// </summary>
public sealed class ArtworkPrefetchService(ArtworkPrefetcher prefetcher) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(prefetcher.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Startup.JobsDelay, ct);
            prefetcher.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
