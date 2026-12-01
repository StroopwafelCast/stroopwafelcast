using StroopwafelCast.Core.Trickplay;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Hosts <see cref="TrickplayService"/>, with a pass a minute after startup (videos added while it was down).</summary>
public sealed class TrickplayBackgroundService(TrickplayService trickplay) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(trickplay.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct); // keep startup quick
            trickplay.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
