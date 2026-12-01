using StroopwafelCast.Core.Discs;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Hosts <see cref="DvdMenuPreparer"/>, with a pass a minute after startup (menus of discs added while it was down).</summary>
public sealed class DvdMenuPrepareService(DvdMenuPreparer preparer) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(preparer.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct); // keep startup quick
            preparer.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
