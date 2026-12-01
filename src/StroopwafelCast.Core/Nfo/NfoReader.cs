using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Nfo;

public enum NfoKind
{
    Unknown,
    Movie,
    TvShow,
    Season,
    Episode,
}

/// <summary>What StroopwafelCast takes from a Kodi/Jellyfin NFO file. Everything is optional.</summary>
public sealed class NfoData
{
    public NfoKind Kind { get; set; }
    public string? Title { get; set; }
    public string? OriginalTitle { get; set; }
    public string? SortTitle { get; set; }
    public string? Plot { get; set; }
    public string? Tagline { get; set; }
    public int? Year { get; set; }
    public DateOnly? Premiered { get; set; }
    public DateOnly? EndDate { get; set; }
    public int? RuntimeMinutes { get; set; }
    public double? Rating { get; set; }
    public string? Mpaa { get; set; }
    public string? Status { get; set; }
    public List<string> Genres { get; } = [];
    public List<string> Studios { get; } = [];
    public DateTime? DateAddedUtc { get; set; }
    public bool Locked { get; set; }

    public string? ImdbId { get; set; }
    public int? TmdbId { get; set; }
    public int? TvdbId { get; set; }

    public string? ShowTitle { get; set; }
    public int? Season { get; set; }
    public int? Episode { get; set; }
    public int? EpisodeEnd { get; set; }
    public int? SeasonNumber { get; set; }

    public ProviderIds Ids => new(ImdbId, TmdbId, TvdbId);
}

/// <summary>
/// Reads NFO files as written by Jellyfin, Emby and Kodi. Read-only and tolerant: a BOM, DOCTYPE, junk after the root
/// element, over-escaped entities or a plain-text "URL NFO" (just an IMDb/TMDB link) are all fine.
/// </summary>
public static partial class NfoReader
{
    private const int MaxNfoBytes = 2 * 1024 * 1024;

    public static NfoData? ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
            if (stream.Length is 0 or > MaxNfoBytes) return null;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return Parse(reader.ReadToEnd());
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static NfoData? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var data = new NfoData();
        var trimmed = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith('<'))
            ReadXml(trimmed, data);

        // Kodi "URL NFO", or links after the XML: take ids from links when the XML didn't have them.
        ScanLinks(text, data);

        return data.Kind == NfoKind.Unknown && data.Ids.IsEmpty && data.Title is null ? null : data;
    }

    private static void ReadXml(string xml, NfoData data)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            CheckCharacters = false,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            XmlResolver = null,
        };
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            if (reader.MoveToContent() != XmlNodeType.Element) return;
            data.Kind = reader.LocalName.ToLowerInvariant() switch
            {
                "movie" => NfoKind.Movie,
                "tvshow" => NfoKind.TvShow,
                "season" => NfoKind.Season,
                "episodedetails" => NfoKind.Episode,
                _ => NfoKind.Unknown,
            };
            if (reader.IsEmptyElement) return;
            reader.Read();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.EndElement) break; // end of the root element
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }
                // Reads one child element with everything inside it and moves past it.
                if (XNode.ReadFrom(reader) is XElement element)
                    ReadElement(element, data);
            }
        }
        catch (XmlException)
        {
            // Keep whatever was read before the error (e.g. junk after the root element).
        }
    }

    private static void ReadElement(XElement element, NfoData data)
    {
        var name = element.Name.LocalName.ToLowerInvariant();
        if (element.HasElements) return; // art, actor, fileinfo, ratings, set, resume, ...

        if (name == "uniqueid")
        {
            var value = Text(element);
            switch (element.Attribute("type")?.Value.ToLowerInvariant())
            {
                case "imdb": data.ImdbId ??= Imdb(value); break;
                case "tmdb": data.TmdbId ??= Int(value); break;
                case "tvdb": data.TvdbId ??= Int(value); break;
            }
            return;
        }

        var text = Text(element);
        if (text is null) return;
        switch (name)
        {
            case "title": data.Title ??= text; break;
            case "originaltitle": data.OriginalTitle ??= text; break;
            case "sorttitle": data.SortTitle ??= text; break;
            case "plot": data.Plot ??= text; break;
            case "outline": data.Plot ??= text; break;
            case "tagline": data.Tagline ??= text; break;
            case "year": data.Year ??= Int(text) is { } y and > 1800 and < 2200 ? y : null; break;
            case "premiered" or "aired" or "releasedate": data.Premiered ??= Date(text); break;
            case "enddate": data.EndDate ??= Date(text); break;
            case "runtime": data.RuntimeMinutes ??= Int(text) is { } r and > 0 ? r : null; break;
            case "rating": data.Rating ??= Double(text); break;
            case "mpaa": data.Mpaa ??= text; break;
            case "status": data.Status ??= text; break;
            case "genre": AddDistinct(data.Genres, text); break;
            case "studio": AddDistinct(data.Studios, text); break;
            case "dateadded": data.DateAddedUtc ??= LocalDateTime(text); break;
            case "lockdata": data.Locked = text.Equals("true", StringComparison.OrdinalIgnoreCase); break;
            case "imdbid" or "imdb_id" or "imdb": data.ImdbId ??= Imdb(text); break;
            case "tmdbid" or "tmdb": data.TmdbId ??= Int(text); break;
            case "tvdbid" or "tvdb": data.TvdbId ??= Int(text); break;
            case "id":
                // <id> means different things per file type: tt… is always IMDb.
                if (Imdb(text) is { } imdb) data.ImdbId ??= imdb;
                else if (data.Kind is NfoKind.TvShow or NfoKind.Episode or NfoKind.Season) data.TvdbId ??= Int(text);
                else if (data.Kind is NfoKind.Movie) data.TmdbId ??= Int(text);
                break;
            case "showtitle": data.ShowTitle ??= text; break;
            case "season": data.Season ??= Int(text) is { } s and >= 0 ? s : null; break;
            case "episode": data.Episode ??= Int(text) is { } e and >= 0 ? e : null; break;
            case "episodenumberend": data.EpisodeEnd ??= Int(text); break;
            case "seasonnumber": data.SeasonNumber ??= Int(text) is { } sn and >= 0 ? sn : null; break;
        }
    }

    /// <summary>Element text, entity-decoded until stable ("&amp;amp;amp;" → "&amp;"), or null when empty.</summary>
    private static string? Text(XElement element)
    {
        var text = element.Value;
        for (var i = 0; i < 4 && text.Contains('&'); i++)
        {
            var decoded = WebUtility.HtmlDecode(text);
            if (decoded == text) break;
            text = decoded;
        }
        text = text.Trim();
        return text.Length == 0 ? null : text;
    }

    private static void ScanLinks(string text, NfoData data)
    {
        if (data.ImdbId is null && ImdbLinkRegex().Match(text) is { Success: true } imdb)
            data.ImdbId = imdb.Groups["id"].Value;
        if (data.TmdbId is null && TmdbLinkRegex().Match(text) is { Success: true } tmdb)
            data.TmdbId = Int(tmdb.Groups["id"].Value);
    }

    private static void AddDistinct(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.OrdinalIgnoreCase))
            list.Add(value);
    }

    private static string? Imdb(string? s) => s is not null && ImdbIdRegex().IsMatch(s.Trim()) ? s.Trim() : null;

    private static int? Int(string? s) =>
        int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static double? Double(string? s) =>
        double.TryParse(s?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static DateOnly? Date(string s) =>
        DateOnly.TryParseExact(s.Trim().Split(' ', 'T')[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Jellyfin writes &lt;dateadded&gt; in server-local time without a zone.</summary>
    private static DateTime? LocalDateTime(string s) =>
        DateTime.TryParseExact(s.Trim(), ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc)
            : null;

    [GeneratedRegex(@"^tt\d{5,10}$")]
    private static partial Regex ImdbIdRegex();

    [GeneratedRegex(@"(?:imdb\.com/title/)?(?<![\w])(?<id>tt\d{7,10})(?!\d)")]
    private static partial Regex ImdbLinkRegex();

    [GeneratedRegex(@"themoviedb\.org/(?:movie|tv)/(?<id>\d+)")]
    private static partial Regex TmdbLinkRegex();
}
