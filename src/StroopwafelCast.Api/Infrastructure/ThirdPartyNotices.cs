using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// The open-source licenses of what the server ships, for About → Open-source licenses (docs/third-party-licenses.md):
/// <list type="bullet">
/// <item>the NuGet packages with files in the app, from its own deps.json (a publish lists exactly what it ships), each
/// with the .nuspec and license files the build copied to <c>third-party/{id}/{version}/</c>
/// (<c>CollectThirdPartyNotices</c> in the project file); a package without a license file gets the standard text of
/// its license, MIT with the .nuspec's copyright line;</item>
/// <item>the programs next to it whose notices are on disk: .NET's, and in the image jellyfin-ffmpeg's, welle-cli's
/// and the apt packages the Dockerfile adds (their Debian copyright files, plus the common licenses they point to); in
/// the Windows and Synology packages the same from their own folder.</item>
/// </list>
/// Read once. Identical texts are stored once, keyed by their hash.
/// </summary>
public sealed class ThirdPartyNotices
{
    readonly Lazy<LicensesResponse> all = new(() => Read(Directory.Exists(PackagedPrograms) ? PackageSources() : new ThirdPartySources(
        AppContext.BaseDirectory,
        DepsFile,
        Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")),
        "/usr/share/doc",
        "/usr/share/common-licenses",
        "/var/lib/dpkg/status")));

    static string DepsFile => typeof(ThirdPartyNotices).Assembly.GetName().Name + ".deps.json";

    /// <summary>
    /// The Windows and Synology packages (docs/windows.md, docs/synology.md): their programs' notices in
    /// <c>third-party-programs</c> next to the app, in the image's layout (jellyfin-ffmpeg/README, …), and .NET's in its
    /// <c>dotnet</c> folder (the app carries its own .NET). Synology's also has the Debian files, Windows has none.
    /// </summary>
    static ThirdPartySources PackageSources()
    {
        var common = Path.Combine(PackagedPrograms, "common-licenses");
        return new ThirdPartySources(AppContext.BaseDirectory, DepsFile, Path.Combine(PackagedPrograms, "dotnet"), PackagedPrograms,
            Directory.Exists(common) ? common : "", Path.Combine(PackagedPrograms, "dpkg-status"), EveryProgram: true);
    }

    static string PackagedPrograms => Path.Combine(AppContext.BaseDirectory, "third-party-programs");

    public LicensesResponse Get() => all.Value;

    /// <summary>What the image adds next to the app: the folder its notices are in under /usr/share/doc.</summary>
    static readonly ProgramEntry[] ProgramEntries =
    [
        new("jellyfin-ffmpeg", "jellyfin-ffmpeg", "GPL-3.0-or-later", "https://github.com/jellyfin/jellyfin-ffmpeg"),
        new("welle.io", "welle-cli (welle.io)", "GPL-2.0-or-later", "https://github.com/AlbrechtL/welle.io"),
        new("librtlsdr0", "librtlsdr", "GPL-2.0-or-later", "https://gitea.osmocom.org/sdr/rtl-sdr"),
        // welle-cli's libraries, and the rest of the Dockerfile's apt line: their copyright files name their licenses.
        new("libairspy0", "libairspy0", null, null),
        new("libfaad2", "libfaad2", null, null),
        new("libsoapysdr0.8", "libsoapysdr0.8", null, null),
        new("libfftw3-single3", "libfftw3-single3", null, null),
        new("libmp3lame0", "libmp3lame0", null, null),
        new("libmpg123-0t64", "libmpg123-0t64", null, null),
        new("libasound2t64", "libasound2t64", null, null),
        new("tini", "tini", null, null),
        new("curl", "curl", null, null),
        new("tzdata", "tzdata", null, null),
        new("ca-certificates", "ca-certificates", null, null),
        // What jellyfin-ffmpeg's .deb pulls in from Ubuntu (its own libraries and drivers are in jellyfin-ffmpeg's notices).
        // The packages installing it added to the image (8.1.3-2 on resolute); check again when the version changes.
        .. new[]
        {
            "fontconfig-config", "fonts-dejavu-core", "fonts-dejavu-mono", "libbluray3", "libelf1t64", "libexpat1", "libfontconfig1",
            "libfreetype6", "libnuma1", "libogg0", "libopenmpt0t64", "libopus0", "libpciaccess0", "libpng16-16t64", "libsharpyuv0",
            "libudfread3", "libvorbis0a", "libvorbisenc2", "libvorbisfile3", "libvpx12", "libwebp7", "libwebpmux3", "libx264-165",
            "libx265-215", "libxml2-16", "libzvbi0t64", "libzvbi-common", "ocl-icd-libopencl1",
        }.Select(p => new ProgramEntry(p, p, null, null)),
    ];

    sealed record ProgramEntry(string Doc, string Name, string? License, string? Url);

    public static LicensesResponse Read(ThirdPartySources sources) =>
        new(ReadPackages(sources), ReadPrograms(sources));

    static ThirdPartyList ReadPackages(ThirdPartySources sources)
    {
        var list = new ListBuilder();
        AddData(list);
        var depsPath = Path.Combine(sources.AppDirectory, sources.DepsFile);
        if (!File.Exists(depsPath)) return list.Build();

        using var deps = JsonDocument.Parse(File.ReadAllText(depsPath));
        var root = deps.RootElement;
        var targetName = root.GetProperty("runtimeTarget").GetProperty("name").GetString();
        if (targetName == null || !root.GetProperty("targets").TryGetProperty(targetName, out var target)) return list.Build();
        var libraries = root.GetProperty("libraries");

        foreach (var entry in target.EnumerateObject())
        {
            if (!libraries.TryGetProperty(entry.Name, out var library) || library.GetProperty("type").GetString() != "package") continue;
            if (!Ships(entry.Value)) continue;
            var slash = entry.Name.IndexOf('/');
            var (id, version) = (entry.Name[..slash], entry.Name[(slash + 1)..]);
            list.Packages.Add(ReadPackage(list, Path.Combine(sources.AppDirectory, "third-party", id, version), id, version));
        }
        return list.Build();
    }

    /// <summary>
    /// Others' data built into the server: the list of passwords too common to set (<c>Auth/CommonPasswords</c>), from
    /// SecLists (MIT). Its commit is the one the list was taken from (docs/sign-in-security.md).
    /// </summary>
    static void AddData(ListBuilder list)
    {
        const string copyright = "Copyright (c) 2018 Daniel Miessler";
        list.Packages.Add(new ThirdPartyPackage("SecLists (common passwords)", "913b327", "MIT", copyright,
            "https://github.com/danielmiessler/SecLists", [list.Text(StandardText("MIT", copyright)!)]));
    }

    /// <summary>A package ships when it puts files in the app (assemblies, native libraries, resources).</summary>
    static bool Ships(JsonElement target) =>
        target.TryGetProperty("runtime", out _) || target.TryGetProperty("native", out _) ||
        target.TryGetProperty("runtimeTargets", out _) || target.TryGetProperty("resources", out _);

    static ThirdPartyPackage ReadPackage(ListBuilder list, string folder, string id, string version)
    {
        string? license = null, copyright = null, authors = null, url = null;
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        if (files.FirstOrDefault(f => f.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)) is { } nuspec)
        {
            var metadata = XDocument.Load(nuspec).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
            string? Field(string name) => metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } v ? v : null;
            var licenseElement = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "license");
            license = licenseElement?.Attribute("type")?.Value == "expression" ? licenseElement.Value.Trim() : null;
            copyright = Field("copyright");
            authors = Field("authors");
            url = Field("projectUrl") ?? metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "repository")?.Attribute("url")?.Value;
        }

        var texts = files
            .Where(f => !f.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => LicenseFirst(Path.GetFileName(f)))
            .ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .Select(f => list.Text(File.ReadAllText(f)))
            .ToList();
        if (texts.Count == 0 && StandardText(license, copyright ?? (authors != null ? $"Copyright (c) {authors}" : null)) is { } standard)
            texts.Add(list.Text(standard));

        return new ThirdPartyPackage(id, version, license, copyright, url, texts);
    }

    /// <summary>The license itself before notices about others' code.</summary>
    static int LicenseFirst(string file) =>
        Regex.IsMatch(file, "^(licen[cs]e|copying)", RegexOptions.IgnoreCase) ? 0 : 1;

    /// <summary>MIT (with the package's copyright line) or Apache-2.0, for packages without a license file.</summary>
    static string? StandardText(string? license, string? copyright)
    {
        var text = license switch
        {
            "MIT" => Resource("MIT.txt"),
            "Apache-2.0" => Resource("Apache-2.0.txt"),
            _ => null,
        };
        if (text == null) return null;
        if (license != "MIT" || copyright == null) return text;
        var line = Regex.IsMatch(copyright, @"^(copyright|\(c\)|©)", RegexOptions.IgnoreCase) ? copyright : $"Copyright (c) {copyright}";
        return $"{line}\n\n{text}";
    }

    static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Licenses." + name)
                           ?? throw new InvalidOperationException($"The {name} license text isn't in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>A package's folder has only what it ships, so the libraries that aren't in the image's list count too.</summary>
    static IEnumerable<ProgramEntry> OtherPrograms(string root) =>
        Directory.GetDirectories(root).Select(f => Path.GetFileName(f))
            .Where(name => name is not ("dotnet" or "common-licenses") && !ProgramEntries.Any(p => p.Doc == name))
            .Order(StringComparer.Ordinal)
            .Select(name => new ProgramEntry(name, name, null, null));

    static ThirdPartyList ReadPrograms(ThirdPartySources sources)
    {
        var list = new ListBuilder();

        var dotnetTexts = new[] { "LICENSE.txt", "ThirdPartyNotices.txt" }
            .Select(f => Path.Combine(sources.DotnetRoot, f))
            .Where(File.Exists)
            .Select(f => list.Text(File.ReadAllText(f)))
            .ToList();
        if (dotnetTexts.Count > 0)
            list.Packages.Add(new ThirdPartyPackage(".NET", Environment.Version.ToString(), "MIT", null, "https://github.com/dotnet/dotnet", dotnetTexts));

        var versions = DpkgVersions(sources.DpkgStatus);
        foreach (var program in sources.EveryProgram ? ProgramEntries.Concat(OtherPrograms(sources.DocRoot)) : ProgramEntries)
        {
            var folder = Path.Combine(sources.DocRoot, program.Doc);
            if (!Directory.Exists(folder)) continue;
            var files = Directory.GetFiles(folder)
                .Where(f => !f.EndsWith(".gz", StringComparison.Ordinal) && Resolves(f))
                .OrderBy(f => Path.GetFileName(f) == "README" ? 0 : Path.GetFileName(f) == "copyright" ? 1 : 2)
                .ThenBy(f => f, StringComparer.Ordinal)
                .ToList();
            if (files.Count == 0) continue;

            var texts = new List<string>();
            var common = new List<string>();
            foreach (var file in files)
            {
                var text = File.ReadAllText(file);
                texts.Add(list.Text(text));
                common.AddRange(CommonLicenses(text));
            }
            foreach (var name in sources.CommonLicenses.Length > 0 ? common.Distinct(StringComparer.Ordinal) : [])
            {
                var path = Path.Combine(sources.CommonLicenses, name);
                if (File.Exists(path)) texts.Add(list.Text(File.ReadAllText(path)));
            }

            var version = versions.GetValueOrDefault(program.Doc) ?? ReadmeVersion(folder);
            list.Packages.Add(new ThirdPartyPackage(program.Name, version, program.License, null, program.Url, texts.Distinct().ToList()));
        }
        return list.Build();
    }

    /// <summary>Not a link to nothing: links to what the base image leaves out of /usr/share/doc (fonts-dejavu-core's
    /// README.md) dangle, and File.Exists is true for those.</summary>
    static bool Resolves(string path)
    {
        var info = new FileInfo(path);
        return info.LinkTarget is null || info.ResolveLinkTarget(returnFinalTarget: true) is { Exists: true };
    }

    /// <summary>The common licenses a Debian copyright file points to ("/usr/share/common-licenses/GPL-2").</summary>
    public static IEnumerable<string> CommonLicenses(string text) =>
        Regex.Matches(text, @"/usr/share/common-licenses/([A-Za-z0-9][A-Za-z0-9.+-]*[A-Za-z0-9+])")
            .Select(m => m.Groups[1].Value);

    /// <summary>jellyfin-ffmpeg's version, from the README get-ffmpeg.sh writes ("jellyfin-ffmpeg 8.1.3-2: …").</summary>
    static string? ReadmeVersion(string folder)
    {
        var readme = Path.Combine(folder, "README");
        if (!File.Exists(readme)) return null;
        var m = Regex.Match(File.ReadLines(readme).FirstOrDefault() ?? "", @"^\S+ (\S+):");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>Installed packages' versions from dpkg's status file, by name.</summary>
    static Dictionary<string, string> DpkgVersions(string statusPath)
    {
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(statusPath)) return versions;
        string? name = null;
        foreach (var line in File.ReadLines(statusPath))
        {
            if (line.StartsWith("Package: ", StringComparison.Ordinal)) name = line[9..].Trim();
            else if (line.StartsWith("Version: ", StringComparison.Ordinal) && name != null) versions[name] = line[9..].Trim();
            else if (line.Length == 0) name = null;
        }
        return versions;
    }

    sealed class ListBuilder
    {
        readonly Dictionary<string, string> texts = new(StringComparer.Ordinal);

        public List<ThirdPartyPackage> Packages { get; } = [];

        /// <summary>Keeps a text once and returns its id: the start of its SHA-256.</summary>
        public string Text(string text)
        {
            text = text.TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd();
            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
            texts.TryAdd(id, text);
            return id;
        }

        public ThirdPartyList Build() =>
            new(Packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(), texts);
    }
}

/// <summary>Where <see cref="ThirdPartyNotices"/> reads from; the defaults in production, folders of their own in tests.</summary>
public sealed record ThirdPartySources(
    string AppDirectory, string DepsFile, string DotnetRoot, string DocRoot, string CommonLicenses, string DpkgStatus,
    bool EveryProgram = false);

/// <summary>The server's packages and the programs next to it (only those whose notices are on disk).</summary>
public sealed record LicensesResponse(ThirdPartyList Server, ThirdPartyList Programs);

/// <summary>Packages, and their license texts by id (a text many packages share is there once).</summary>
public sealed record ThirdPartyList(IReadOnlyList<ThirdPartyPackage> Packages, IReadOnlyDictionary<string, string> Texts);

/// <summary>One package: <c>License</c> is its SPDX expression when it has one; <c>Texts</c> are ids into the list's texts.</summary>
public sealed record ThirdPartyPackage(
    string Name, string? Version, string? License, string? Copyright, string? Url, IReadOnlyList<string> Texts);
