using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace StroopwafelCast.Core.LiveTv;

public sealed record XmltvChannel(string Id, IReadOnlyList<string> DisplayNames, string? IconUrl);

public sealed record XmltvProgramme(
    string ChannelId,
    DateTime Start,
    DateTime End,
    string Title,
    string? SubTitle,
    string? Description,
    IReadOnlyList<string> Categories,
    string? IconUrl,
    int? Season,
    int? Episode,
    int? Year,
    bool IsLive,
    bool IsNew,
    bool IsRepeat);

/// <summary>A guide that couldn't be read; the message says where (line and position for XML errors).</summary>
public sealed class XmltvException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Streams XMLTV guides (plain or gzip, told apart by the 1f 8b magic, never the extension). DTDs are ignored and
/// nothing is resolved, so a guide can't make us fetch anything, and a guide that is too large anywhere is refused
/// (<see cref="Limits"/>): 1 MB of gzip can unpack to 1 GB. Times are "yyyyMMddHHmm[ss] [±hhmm]", stored as UTC; no
/// zone means UTC.
/// </summary>
public static partial class XmltvReader
{
    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        CheckCharacters = false, // control characters are common in guide descriptions
        IgnoreWhitespace = true,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>
    /// What a guide may take. <paramref name="Unpacked"/>: bytes in all; <paramref name="Entry"/>: bytes of one channel or
    /// programme, the most that is ever in memory at once; <paramref name="Channels"/>; <paramref name="Kept"/>: about
    /// how many bytes of programmes are kept in memory.
    /// </summary>
    public sealed record Limits(long Unpacked, int Entry, int Channels, long Kept)
    {
        /// <summary>A quarter of the memory there is for the programmes, between 256 MB and 1 GB.</summary>
        public static readonly Limits Default = new(4L << 30, 4 << 20, 200_000,
            Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4, 256L << 20, 1L << 30));
    }

    /// <summary>Opens a guide file, gunzipping when it starts with the gzip magic.</summary>
    public static Stream Open(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, FileOptions.SequentialScan);
        return Decompress(file);
    }

    /// <summary>Wraps a stream in a gzip reader when it starts with the gzip magic; works on unseekable streams too.</summary>
    public static Stream Decompress(Stream stream)
    {
        var magic = new byte[2];
        var read = 0;
        while (read < 2 && stream.Read(magic, read, 2 - read) is var n and > 0) read += n;
        Stream rest;
        if (stream.CanSeek)
        {
            stream.Seek(0, SeekOrigin.Begin);
            rest = stream;
        }
        else
        {
            rest = new PrefixedStream(magic.AsMemory(0, read), stream);
        }
        return read == 2 && magic[0] == 0x1f && magic[1] == 0x8b ? new GZipStream(rest, CompressionMode.Decompress) : rest;
    }

    /// <summary>The guide's channels (ids de-duplicated, first wins), with names and the first icon Skia can show (not SVG).</summary>
    public static List<XmltvChannel> ReadChannels(Stream stream, bool stopAtFirstProgramme = false, CancellationToken ct = default, Limits? limits = null)
    {
        limits ??= Limits.Default;
        var channels = new List<XmltvChannel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var guide = new LimitedStream(stream, limits, ct);
        using var reader = XmlReader.Create(guide, Settings);
        try
        {
            // ReadFrom and Skip already move to the next node, so only other nodes call Read (else a sibling is skipped).
            reader.MoveToContent();
            while (!reader.EOF)
            {
                guide.NextEntry();
                if (reader.NodeType != XmlNodeType.Element || reader.Depth == 0)
                {
                    reader.Read();
                    continue;
                }
                if (reader.Name == "programme")
                {
                    if (stopAtFirstProgramme) break;
                    reader.Skip();
                    continue;
                }
                if (reader.Name != "channel")
                {
                    reader.Skip();
                    continue;
                }
                var element = (XElement)XNode.ReadFrom(reader);
                var id = element.Attribute("id")?.Value.Trim();
                if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                var names = element.Elements("display-name").Select(e => e.Value.Trim()).Where(n => n.Length > 0).Distinct().ToList();
                if (channels.Count >= limits.Channels) throw new XmltvException($"The guide has more than {limits.Channels} channels.");
                channels.Add(new XmltvChannel(id, names, FirstIcon(element)));
            }
        }
        catch (XmlException ex)
        {
            throw new XmltvException($"The guide isn't valid XML (line {ex.LineNumber}, position {ex.LinePosition}): {ex.Message}", ex);
        }
        return channels;
    }

    /// <summary>
    /// The programmes of the wanted channels that overlap [from, to], sorted per channel. A missing stop is the next
    /// programme's start; programmes without a usable time range or with a duplicate start are dropped.
    /// </summary>
    public static List<XmltvProgramme> ReadProgrammes(Stream stream, IReadOnlySet<string> wanted, DateTime from, DateTime to,
        CancellationToken ct = default, Limits? limits = null)
    {
        limits ??= Limits.Default;
        var raw = new List<(XmltvProgramme Programme, bool HasStop)>();
        long kept = 0;
        using var guide = new LimitedStream(stream, limits, ct);
        using var reader = XmlReader.Create(guide, Settings);
        try
        {
            reader.MoveToContent();
            while (!reader.EOF)
            {
                guide.NextEntry();
                if (reader.NodeType != XmlNodeType.Element || reader.Depth == 0)
                {
                    reader.Read();
                    continue;
                }
                if (reader.Name != "programme")
                {
                    reader.Skip();
                    continue;
                }
                var channel = reader.GetAttribute("channel")?.Trim();
                if (channel is null || !wanted.Contains(channel))
                {
                    reader.Skip();
                    continue;
                }
                var element = (XElement)XNode.ReadFrom(reader);
                if (ParseProgramme(channel, element) is not { } parsed) continue;
                // Outside the days wanted, only its times matter (another programme can end where it starts).
                var (programme, hasStop) = parsed;
                if (programme.Start >= to || hasStop && programme.End <= from) programme = Bare(programme);
                kept += Size(programme);
                if (kept > limits.Kept) throw new XmltvException("The guide has more programmes than this server can hold.");
                raw.Add((programme, hasStop));
            }
        }
        catch (XmlException ex)
        {
            throw new XmltvException($"The guide isn't valid XML (line {ex.LineNumber}, position {ex.LinePosition}): {ex.Message}", ex);
        }

        var result = new List<XmltvProgramme>(raw.Count);
        // Entries with a stop that isn't after the start are placeholders: drop them before they can end another one.
        foreach (var group in raw.Where(r => !r.HasStop || r.Programme.End > r.Programme.Start).GroupBy(r => r.Programme.ChannelId, StringComparer.Ordinal))
        {
            var sorted = group.OrderBy(r => r.Programme.Start).ToList();
            DateTime? previousStart = null;
            for (var i = 0; i < sorted.Count; i++)
            {
                var (programme, hasStop) = sorted[i];
                if (programme.Start == previousStart) continue; // duplicate entry
                previousStart = programme.Start;
                if (!hasStop)
                {
                    var next = sorted.Skip(i + 1).Select(s => s.Programme.Start).FirstOrDefault(s => s > programme.Start);
                    if (next == default) continue; // the last one without a stop: no end to show
                    programme = programme with { End = next };
                }
                if (programme.End <= programme.Start) continue;
                if (programme.End <= from || programme.Start >= to) continue;
                result.Add(programme);
            }
        }
        return result;
    }

    private static XmltvProgramme Bare(XmltvProgramme p) =>
        new(p.ChannelId, p.Start, p.End, "", null, null, [], null, null, null, null, false, false, false);

    /// <summary>About what a programme takes in memory: its strings (two bytes for each character) and the rest.</summary>
    private static long Size(XmltvProgramme p) =>
        240 + 2L * (p.Title.Length + (p.SubTitle?.Length ?? 0) + (p.Description?.Length ?? 0) + (p.IconUrl?.Length ?? 0) + p.Categories.Sum(c => c.Length + 12));

    private static (XmltvProgramme, bool HasStop)? ParseProgramme(string channel, XElement e)
    {
        if (ParseTime(e.Attribute("start")?.Value) is not { } start) return null;
        var stop = ParseTime(e.Attribute("stop")?.Value);
        var title = First(e, "title");
        if (title is null) return null;
        var categories = e.Elements("category").Select(c => Trim(c.Value.Trim(), 128)!).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        var (season, episode) = EpisodeNumber(e);
        int? year = e.Element("date")?.Value.Trim() is { Length: >= 4 } date && int.TryParse(date[..4], out var y) && y is > 1800 and < 2200 ? y : null;
        return (new XmltvProgramme(
            channel, start, stop ?? start, Trim(title, 512)!, Trim(First(e, "sub-title"), 512), Trim(First(e, "desc"), 4000),
            categories, e.Elements("icon").Select(i => i.Attribute("src")?.Value.Trim()).FirstOrDefault(s => s is { Length: > 0 and <= 2048 }),
            season, episode, year, e.Element("live") is not null, e.Element("new") is not null, e.Element("previously-shown") is not null), stop is not null);
    }

    private static string? First(XElement e, string name) =>
        e.Elements(name).Select(x => x.Value.Trim()).FirstOrDefault(v => v.Length > 0);

    private static string? Trim(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

    private static string? FirstIcon(XElement channel) =>
        channel.Elements("icon").Select(i => i.Attribute("src")?.Value.Trim())
            .FirstOrDefault(s => !string.IsNullOrEmpty(s) && !IsSvg(s));

    private static bool IsSvg(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
        return path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"20261108172100 +0000", "202611081721", "20261108172100Z"; no zone = UTC.</summary>
    public static DateTime? ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim();
        var digits = 0;
        while (digits < s.Length && char.IsAsciiDigit(s[digits])) digits++;
        var format = digits switch { 14 => "yyyyMMddHHmmss", 12 => "yyyyMMddHHmm", _ => null };
        if (format is null || !DateTime.TryParseExact(s[..digits], format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        var zone = s[digits..].Trim();
        if (zone.Length == 0 || zone is "Z" or "UTC" or "GMT") return DateTime.SpecifyKind(local, DateTimeKind.Utc);
        var match = ZonePattern().Match(zone);
        if (!match.Success) return DateTime.SpecifyKind(local, DateTimeKind.Utc);
        var offset = new TimeSpan(int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value), 0);
        if (match.Groups[1].Value == "-") offset = -offset;
        return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
    }

    [GeneratedRegex(@"^([+-])(\d{2}):?(\d{2})$")]
    private static partial Regex ZonePattern();

    [GeneratedRegex(@"S(\d{1,4})\s*[.:x-]?\s*E(\d{1,5})", RegexOptions.IgnoreCase)]
    private static partial Regex OnScreenSeasonEpisode();

    [GeneratedRegex(@"^\s*E(?:p(?:isode)?)?\.?\s*(\d{1,5})\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex OnScreenEpisode();

    /// <summary>xmltv_ns (zero-based "S.E.P", parts may be "n/total" or empty) wins over onscreen ("S16 E12", "S08E06").</summary>
    public static (int? Season, int? Episode) EpisodeNumber(XElement programme)
    {
        (int?, int?)? onscreen = null;
        foreach (var e in programme.Elements("episode-num"))
        {
            var system = e.Attribute("system")?.Value.Trim().ToLowerInvariant() ?? "onscreen";
            var text = Trim(e.Value.Trim(), 64)!; // longer isn't a number, and these patterns are slow on long ones
            if (system == "xmltv_ns" && ParseXmltvNs(text) is { } ns) return ns;
            if (system == "onscreen" && onscreen is null)
            {
                if (OnScreenSeasonEpisode().Match(text) is { Success: true } m)
                    onscreen = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
                else if (OnScreenEpisode().Match(text) is { Success: true } ep)
                    onscreen = (null, int.Parse(ep.Groups[1].Value));
            }
        }
        return onscreen ?? (null, null);
    }

    public static (int? Season, int? Episode)? ParseXmltvNs(string text)
    {
        var parts = text.Split('.');
        if (parts.Length < 2) return null;
        int? Part(string p)
        {
            var number = p.Split('/')[0].Trim();
            return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n + 1 : null;
        }
        var season = Part(parts[0]);
        var episode = Part(parts[1]);
        return season is null && episode is null ? null : (season, episode);
    }

    /// <summary>
    /// A guide as it is read, unpacked: stops at the limits. XmlReader holds a whole text or attribute in memory, so what
    /// counts is how much is read before the next entry (<see cref="NextEntry"/>).
    /// </summary>
    private sealed class LimitedStream(Stream inner, Limits limits, CancellationToken ct) : Stream
    {
        private long _total;
        private long _entry;

        public void NextEntry() => _entry = 0;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ct.ThrowIfCancellationRequested();
            var n = inner.Read(buffer);
            _total += n;
            _entry += n;
            if (_total > limits.Unpacked) throw new XmltvException($"The guide is larger than {limits.Unpacked >> 30} GB unpacked.");
            if (_entry > limits.Entry) throw new XmltvException($"The guide has an entry larger than {limits.Entry >> 20} MB.");
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Puts already-read bytes back in front of an unseekable stream.</summary>
    private sealed class PrefixedStream(ReadOnlyMemory<byte> prefix, Stream inner) : Stream
    {
        private ReadOnlyMemory<byte> _prefix = prefix;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_prefix.IsEmpty) return inner.Read(buffer);
            var n = Math.Min(buffer.Length, _prefix.Length);
            _prefix.Span[..n].CopyTo(buffer);
            _prefix = _prefix[n..];
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_prefix.IsEmpty) return await inner.ReadAsync(buffer, cancellationToken);
            return Read(buffer.Span);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
