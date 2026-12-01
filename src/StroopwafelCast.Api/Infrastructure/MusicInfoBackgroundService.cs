using StroopwafelCast.Core.Music.Online;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Runs <see cref="MusicInfoService"/>, and asks for one pass a few minutes after startup, so artists due for a lookup
/// (new ones a lost connection left, ones to refresh) get it without waiting for the next scan.
/// </summary>
public sealed class MusicInfoBackgroundService(MusicInfoService musicInfo) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(musicInfo.RunAsync(stoppingToken), StartupAsync(stoppingToken));

    private async Task StartupAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct); // keep startup quick
            musicInfo.Request();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
