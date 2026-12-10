using System.Collections;
using System.Runtime.CompilerServices;

namespace StroopwafelCast.Tests.Support;

/// <summary>
/// Runs before any test: drops every STROOPWAFELCAST_* and StroopwafelCast__* variable from this process, so a shell set up
/// for the dev server (STROOPWAFELCAST_DATA_DIR above all, which the app reads before its config) can't point a test at
/// real data, a real stick or a real service.
/// </summary>
internal static class TestEnvironment
{
    /// <summary>Set (to 1) in CI, where a test that can't find its tools fails instead of skipping.</summary>
    public const string RequireTools = "STROOPWAFELCAST_REQUIRE_TOOLS";

    public static bool ToolsRequired { get; private set; }

    [ModuleInitializer]
    internal static void Clear()
    {
        ToolsRequired = Environment.GetEnvironmentVariable(RequireTools) == "1";
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var name = (string)entry.Key;
            if (name.StartsWith("STROOPWAFELCAST_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("StroopwafelCast__", StringComparison.OrdinalIgnoreCase))
                Environment.SetEnvironmentVariable(name, null);
        }
    }
}
