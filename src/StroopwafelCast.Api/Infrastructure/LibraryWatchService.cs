using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Runs <see cref="LibraryWatcher"/> (when <c>StroopwafelCast:Scan:Watch</c> is on).</summary>
public sealed class LibraryWatchService(LibraryWatcher watcher) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => watcher.RunAsync(stoppingToken);
}
