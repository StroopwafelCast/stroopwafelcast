using StroopwafelCast.Core.Music.Online;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Runs <see cref="MusicInfoService"/>, and asks for one pass shortly after startup, so artists due for a lookup
/// (new ones a lost connection left, ones to refresh) get it without waiting for the next scan.
/// </summary>
public sealed class MusicInfoBackgroundService(MusicInfoService musicInfo) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(musicInfo.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Startup.JobsDelay, ct);
            musicInfo.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
