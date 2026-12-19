using StroopwafelCast.Core.Music;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Hosts <see cref="LoudnessService"/>, with a pass shortly after startup (songs added while it was down).</summary>
public sealed class LoudnessBackgroundService(LoudnessService loudness) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(loudness.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Startup.JobsDelay, ct);
            loudness.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
