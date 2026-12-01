using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Logs;

/// <summary>Serilog's levels, as the file writes them (<c>VRB</c> … <c>FTL</c>).</summary>
public enum LogEntryLevel
{
    Verbose,
    Debug,
    Information,
    Warning,
    Error,
    Fatal,
}

/// <summary>
/// One event from a log file. <c>Offset</c> is where its first line starts in the file (a stable key, and where to read
/// from). <c>Source</c> is the logger's category (<c>StroopwafelCast.Core.Scanning.LibraryScanner</c>), absent in lines written
/// before the file had it. <c>Detail</c> is the lines after the first: an exception, or the rest of a multi-line message.
/// </summary>
public sealed record LogEntry(long Offset, DateTime Time, LogEntryLevel Level, string? Source, string Message, string? Detail);

/// <summary>A daily log file: <c>stroopwafelcast-20261116.log</c> (Serilog adds <c>_001</c> when it couldn't take the first).</summary>
public sealed record LogFile(string Name, DateOnly Day, long Size, DateTime ModifiedAt);

/// <summary>
/// A run of whole entries read from a file: <c>Start</c> is the first entry's offset (read up to it for earlier ones),
/// <c>End</c> where the last complete line ends (read from it for newer ones), <c>Size</c> the file's length then.
/// </summary>
public sealed record LogWindow(long Start, long End, long Size, IReadOnlyList<LogEntry> Entries);

/// <summary>
/// Reads the daily files the file sink writes (<c>{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}</c>)
/// while Serilog keeps appending to them. Only names matching <see cref="NamePattern"/> are ever opened.
/// </summary>
public static partial class LogFiles
{
    /// <summary>How much a window holds when the caller doesn't say: a busy day's last few hours.</summary>
    public const int DefaultWindow = 4 << 20;

    [GeneratedRegex(@"^stroopwafelcast-(\d{8})(?:_(\d{3}))?\.log$")]
    private static partial Regex NamePattern();

    /// <summary>The log files, newest first.</summary>
    public static IReadOnlyList<LogFile> List(string logsDir)
    {
        if (!Directory.Exists(logsDir)) return [];
        var files = new List<(LogFile File, int Part)>();
        foreach (var info in new DirectoryInfo(logsDir).EnumerateFiles("stroopwafelcast-*.log"))
        {
            var match = NamePattern().Match(info.Name);
            if (!match.Success
                || !DateOnly.TryParseExact(match.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
            var part = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            files.Add((new LogFile(Path.GetFileNameWithoutExtension(info.Name), day, info.Length, info.LastWriteTimeUtc), part));
        }
        return files.OrderByDescending(f => f.File.Day).ThenByDescending(f => f.Part).Select(f => f.File).ToList();
    }

    /// <summary>The file for a name from <see cref="List"/> (without <c>.log</c>), or null for anything else.</summary>
    public static string? PathOf(string logsDir, string name)
    {
        var file = name + ".log";
        return NamePattern().IsMatch(file) && File.Exists(Path.Combine(logsDir, file)) ? Path.Combine(logsDir, file) : null;
    }

    /// <summary>Opens a log file for reading while Serilog writes it.</summary>
    public static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);

    /// <summary>
    /// The whole entries in <c>[from, to)</c>, at most <paramref name="maxBytes"/> of them: without <paramref name="from"/>
    /// the last <paramref name="maxBytes"/> before <paramref name="to"/> (or the end), without either the file's end.
    /// A window that starts inside an entry skips to the next one; one that ends inside a line (Serilog mid-write) stops
    /// before it. A <paramref name="from"/> past the end (the file was replaced) reads from the start.
    /// </summary>
    public static LogWindow Read(string path, long? from = null, long? to = null, int maxBytes = DefaultWindow)
    {
        using var stream = Open(path);
        var size = stream.Length;
        var end = Math.Clamp(to ?? size, 0, size);
        long start;
        if (from is { } f)
        {
            start = f > size ? 0 : Math.Max(0, f);
            if (start > end) end = size;
            end = Math.Min(end, start + maxBytes);
        }
        else start = Math.Max(0, end - maxBytes);

        var buffer = new byte[end - start];
        stream.Position = start;
        stream.ReadExactly(buffer);
        var complete = Array.LastIndexOf(buffer, (byte)'\n') + 1;
        var entries = LogParser.Parse(buffer.AsSpan(0, complete), start);
        // With no entry in it (one entry longer than the window), the next read before it starts before this window.
        return new LogWindow(entries.Count > 0 ? entries[0].Offset : start, start + complete, size, entries);
    }

    /// <summary>How many entries of each level the file has (for "3 warnings today"); reads at most the last 16 MB.</summary>
    public static IReadOnlyDictionary<LogEntryLevel, int> CountLevels(string path)
    {
        var counts = new Dictionary<LogEntryLevel, int>();
        var window = Read(path, maxBytes: 16 << 20);
        foreach (var entry in window.Entries)
            counts[entry.Level] = counts.GetValueOrDefault(entry.Level) + 1;
        return counts;
    }
}

/// <summary>Turns the file sink's text into entries (pure).</summary>
public static partial class LogParser
{
    // The category must be namespaced (a dot), so an older line without one, like "Scanning: Films", stays a message.
    // An event without a category is written as "[INF] : message".
    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[([A-Z]{3})\] (?:((?:[A-Za-z_][\w`<>,]*\.)+[A-Za-z_][\w`<>,]*)?: )?(.*)$")]
    private static partial Regex EntryPattern();

    /// <summary>
    /// The entries in <paramref name="text"/> (whole lines, UTF-8), with offsets counted from <paramref name="baseOffset"/>.
    /// Lines before the first entry (the window started inside one) are left out.
    /// </summary>
    public static List<LogEntry> Parse(ReadOnlySpan<byte> text, long baseOffset = 0)
    {
        var entries = new List<LogEntry>();
        Pending? current = null;
        var position = 0;
        while (position < text.Length)
        {
            var length = text[position..].IndexOf((byte)'\n');
            var lineEnd = length < 0 ? text.Length : position + length;
            var line = Encoding.UTF8.GetString(text[position..lineEnd]).TrimEnd('\r');
            if (Header(line, baseOffset + position) is { } header)
            {
                if (current is not null) entries.Add(current.ToEntry());
                current = header;
            }
            else current?.Detail.Add(line);
            position = lineEnd + 1;
        }
        if (current is not null) entries.Add(current.ToEntry());
        return entries;
    }

    private static Pending? Header(string line, long offset)
    {
        var match = EntryPattern().Match(line);
        if (!match.Success || LevelOf(match.Groups[2].Value) is not { } level
            || !DateTimeOffset.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return null;
        return new Pending(offset, time.UtcDateTime, level, match.Groups[3].Success ? match.Groups[3].Value : null, match.Groups[4].Value);
    }

    private static LogEntryLevel? LevelOf(string code) => code switch
    {
        "VRB" => LogEntryLevel.Verbose,
        "DBG" => LogEntryLevel.Debug,
        "INF" => LogEntryLevel.Information,
        "WRN" => LogEntryLevel.Warning,
        "ERR" => LogEntryLevel.Error,
        "FTL" => LogEntryLevel.Fatal,
        _ => null,
    };

    private sealed class Pending(long offset, DateTime time, LogEntryLevel level, string? source, string message)
    {
        public List<string> Detail { get; } = [];

        public LogEntry ToEntry()
        {
            // The exception's own trailing newline leaves an empty last line.
            var last = Detail.Count;
            while (last > 0 && Detail[last - 1].Length == 0) last--;
            return new LogEntry(offset, time, level, source, message, last > 0 ? string.Join('\n', Detail.Take(last)) : null);
        }
    }
}
