using StroopwafelCast.Api.Auth;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Removes the devices nobody used for a year (docs/devices.md), at startup and then once a day.</summary>
public sealed class DeviceCleanupService(Devices devices, TimeProvider time, ILogger<DeviceCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), time);
        do
        {
            try
            {
                await devices.RemoveOldAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Couldn't remove old devices");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
