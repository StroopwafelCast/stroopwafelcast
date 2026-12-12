using StroopwafelCast.Core.Music;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Hosts <see cref="LoudnessService"/>, with a pass a minute after startup (songs added while it was down).</summary>
public sealed class LoudnessBackgroundService(LoudnessService loudness) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(loudness.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct); // keep startup quick
            loudness.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
