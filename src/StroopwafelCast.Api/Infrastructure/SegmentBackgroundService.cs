using StroopwafelCast.Core.Segments;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Hosts <see cref="SegmentService"/>, with a pass shortly after startup (episodes added while it was down).</summary>
public sealed class SegmentBackgroundService(SegmentService segments) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(segments.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Startup.JobsDelay, ct);
            segments.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
