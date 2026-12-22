using StroopwafelCast.Core.Music.Online;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Runs <see cref="ListenBrainzService"/>: sends plays as they come, and those from before a restart.</summary>
public sealed class ListenBrainzBackgroundService(ListenBrainzService listenBrainz) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => listenBrainz.RunAsync(stoppingToken);
}
