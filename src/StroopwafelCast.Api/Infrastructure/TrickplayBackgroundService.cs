using StroopwafelCast.Core.Trickplay;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Hosts <see cref="TrickplayService"/>, with a pass shortly after startup (videos added while it was down).</summary>
public sealed class TrickplayBackgroundService(TrickplayService trickplay) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(trickplay.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Startup.JobsDelay, ct);
            trickplay.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
