using System.Globalization;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Development only, under <c>dotnet watch</c>: the app runs as a child of <c>dotnet run</c>, and when watch restarts it
/// SIGKILLs <c>dotnet run</c>, which can't pass that on. The app would live on as an orphan that still holds the port,
/// so every later restart fails with "address already in use" and the old build keeps serving. This stops the app as
/// soon as its parent is gone. The parent is read first thing in <c>Program</c> (<see cref="Capture"/>): watch can kill
/// it while the app is still starting, and read once the host runs, the parent was already <c>systemd --user</c>, which
/// never goes away (seen while saving files a few seconds apart). A parent that isn't <c>dotnet</c> is gone already.
/// </summary>
internal sealed class ParentProcessWatch(IHostApplicationLifetime lifetime, ILogger<ParentProcessWatch> logger)
    : BackgroundService
{
    private static int? _parent;

    public static bool Applies => OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1";

    /// <summary>Remembers the parent as the process starts.</summary>
    public static void Capture()
    {
        if (Applies) _parent = ParentId();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var parent = _parent ?? ParentId();
        if (parent is null) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            if (ParentId() == parent && IsDotnet(parent.Value)) continue;
            logger.LogWarning("dotnet watch's process {Parent} is gone; stopping", parent);
            lifetime.StopApplication();
            return;
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Field 4 of <c>/proc/self/stat</c>, read after the last <c>)</c> because the name may contain spaces.</summary>
    private static int? ParentId()
    {
        try
        {
            var stat = File.ReadAllText("/proc/self/stat");
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return int.Parse(fields[1], CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Whether the process is dotnet (run or watch); an orphan's parent is init or <c>systemd --user</c>.</summary>
    private static bool IsDotnet(int pid)
    {
        try
        {
            return File.ReadAllText($"/proc/{pid}/comm").Trim() == "dotnet";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
