using StroopwafelCast.Core.Segments;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Hosts <see cref="SegmentService"/>, with a pass a minute after startup (episodes added while it was down).</summary>
public sealed class SegmentBackgroundService(SegmentService segments) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(segments.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct); // keep startup quick
            segments.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
