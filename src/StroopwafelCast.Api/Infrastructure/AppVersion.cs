using System.Reflection;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// The running version: <c>&lt;Version&gt;</c> from Directory.Build.props (the image build sets it from the git tag) and
/// the commit the SDK appends to the informational version (<c>0.1.0+abc1234…</c>; the image build passes it).
/// </summary>
public static class AppVersion
{
    private static readonly string Informational =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public static string Version { get; } = Informational.Split('+')[0];

    /// <summary>The commit's first 7 characters, when the build knew it.</summary>
    public static string? Commit { get; } = Informational.Split('+') is [_, { Length: > 0 } sha, ..] ? sha[..Math.Min(7, sha.Length)] : null;
}
