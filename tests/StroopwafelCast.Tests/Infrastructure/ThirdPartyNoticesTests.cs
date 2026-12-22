using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Tests.Infrastructure;

/// <summary>The programs in About → Open-source licenses, from a package's own folder of notices.</summary>
public sealed class ThirdPartyNoticesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("third-party-notices-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_package_lists_every_program_it_has_notices_of()
    {
        Write("dotnet/LICENSE.txt", "The license of .NET");
        Write("jellyfin-ffmpeg/README", "What the build is");
        Write("libwafel7/copyright", "On Debian systems: /usr/share/common-licenses/STROOP-1");
        Write("common-licenses/STROOP-1", "The text of STROOP-1");
        Write("dpkg-status", "Package: libwafel7\nStatus: install ok installed\nVersion: 7.1-2\n\n");

        var programs = Read(everyProgram: true);

        Assert.Equal([".NET", "jellyfin-ffmpeg", "libwafel7"], programs.Packages.Select(p => p.Name));
        var library = programs.Packages.Single(p => p.Name == "libwafel7");
        Assert.Equal("7.1-2", library.Version);
        Assert.Contains(library.Texts, id => programs.Texts[id].Contains("The text of STROOP-1"));
    }

    [Fact]
    public void The_image_lists_only_the_programs_it_adds()
    {
        Write("jellyfin-ffmpeg/README", "What the build is");
        Write("libwafel7/copyright", "A library of the base image");

        Assert.Equal(["jellyfin-ffmpeg"], Read(everyProgram: false).Packages.Select(p => p.Name));
    }

    private ThirdPartyList Read(bool everyProgram) => ThirdPartyNotices.Read(new ThirdPartySources(
        _dir, "none.deps.json", Path.Combine(_dir, "dotnet"), _dir, Path.Combine(_dir, "common-licenses"),
        Path.Combine(_dir, "dpkg-status"), everyProgram)).Programs;

    private void Write(string file, string text)
    {
        var path = Path.Combine(_dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
