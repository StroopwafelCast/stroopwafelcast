using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Tests.Scanning;

/// <summary>Which libraries the server scans by itself.</summary>
public sealed class ScanServiceTests
{
    private static readonly DateTime Due = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private static readonly Library[] Libraries =
    [
        Make("New", null, null),
        Make("Old", Due.AddHours(-1), ScanStatus.Ok),
        Make("Recent", Due.AddHours(1), ScanStatus.Ok),
        Make("Stopped", Due.AddHours(1), ScanStatus.Cancelled),
        Make("Recordings", null, null, LibraryType.Recordings),
    ];

    private static Library Make(string name, DateTime? lastScan, ScanStatus? status, LibraryType type = LibraryType.Movies) =>
        new() { Name = name, Type = type, LastScanAt = lastScan, LastScanStatus = status };

    private static string[] Overdue(bool interrupted) =>
        [.. ScanService.Overdue(Libraries.AsQueryable(), Due, interrupted).Select(l => l.Name)];

    [Fact]
    public void A_stopped_scan_is_picked_up_after_a_start() => Assert.Equal(["New", "Old", "Stopped"], Overdue(interrupted: true));

    [Fact]
    public void A_stopped_scan_then_waits_its_turn() => Assert.Equal(["New", "Old"], Overdue(interrupted: false));
}
