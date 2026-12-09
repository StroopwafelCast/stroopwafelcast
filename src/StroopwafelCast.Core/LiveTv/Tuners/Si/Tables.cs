namespace StroopwafelCast.Core.LiveTv.Tuners.Si;

/// <summary>Well-known PIDs and table ids (ISO/IEC 13818-1, EN 300 468).</summary>
public static class SiIds
{
    public const int PatPid = 0x0000;
    public const int NitPid = 0x0010;
    public const int SdtPid = 0x0011;
    public const int EitPid = 0x0012;
    public const int TdtPid = 0x0014;

    public const byte PatTable = 0x00;
    public const byte PmtTable = 0x02;
    public const byte NitActual = 0x40;
    public const byte NitOther = 0x41;
    public const byte SdtActual = 0x42;
    public const byte SdtOther = 0x46;
    public const byte EitPfActual = 0x4E;
    public const byte EitPfOther = 0x4F;
    public const byte TdtTable = 0x70;
    public const byte TotTable = 0x73;
}

/// <summary>The common header of a long-form section (table id extension, version, numbering).</summary>
public readonly record struct SectionHeader(byte TableId, int Extension, int Version, bool Current, int Number, int LastNumber)
{
    public static SectionHeader Read(ReadOnlySpan<byte> s) =>
        new(s[0], (s[3] << 8) | s[4], (s[5] >> 1) & 0x1F, (s[5] & 0x01) != 0, s[6], s[7]);

    /// <summary>The section body after the 8-byte header, without the CRC.</summary>
    public static ReadOnlySpan<byte> Body(ReadOnlySpan<byte> s) => s[8..^4];
}

public sealed record PatProgram(int ProgramNumber, int Pid);

public sealed record Pat(int TransportStreamId, int Version, IReadOnlyList<PatProgram> Programs)
{
    public static Pat Parse(ReadOnlySpan<byte> s)
    {
        var header = SectionHeader.Read(s);
        var body = SectionHeader.Body(s);
        var programs = new List<PatProgram>();
        for (var i = 0; i + 4 <= body.Length; i += 4)
            programs.Add(new PatProgram((body[i] << 8) | body[i + 1], ((body[i + 2] & 0x1F) << 8) | body[i + 3]));
        return new Pat(header.Extension, header.Version, programs);
    }
}

public enum EsKind
{
    Video,
    Audio,
    Subtitles,
    Teletext,
    Other,
}

/// <param name="Codec">ffmpeg's name ("hevc", "h264", "mpeg2video", "mp2", "aac", "aac_latm", "ac3", "eac3"), or null.</param>
/// <param name="AudioDescription">Audio for the visually impaired (ISO 639 audio type 3, or a supplementary audio descriptor).</param>
public sealed record PmtStream(int StreamType, int Pid, EsKind Kind, string? Codec, string? Language, bool AudioDescription, bool Encrypted);

public sealed record Pmt(int ProgramNumber, int Version, int PcrPid, IReadOnlyList<PmtStream> Streams, bool Encrypted)
{
    public static Pmt Parse(ReadOnlySpan<byte> s)
    {
        var header = SectionHeader.Read(s);
        var body = SectionHeader.Body(s);
        var pcrPid = ((body[0] & 0x1F) << 8) | body[1];
        var infoLength = ((body[2] & 0x0F) << 8) | body[3];
        var programEncrypted = HasCa(body.Slice(4, Math.Min(infoLength, body.Length - 4)));
        var streams = new List<PmtStream>();
        var i = 4 + infoLength;
        while (i + 5 <= body.Length)
        {
            var type = body[i];
            var pid = ((body[i + 1] & 0x1F) << 8) | body[i + 2];
            var length = ((body[i + 3] & 0x0F) << 8) | body[i + 4];
            var descriptors = body.Slice(i + 5, Math.Min(length, body.Length - i - 5));
            streams.Add(Describe(type, pid, descriptors));
            i += 5 + length;
        }
        return new Pmt(header.Extension, header.Version, pcrPid, streams, programEncrypted);
    }

    private static bool HasCa(ReadOnlySpan<byte> descriptors)
    {
        foreach (var (tag, _) in Descriptors.Each(descriptors))
            if (tag == 0x09)
                return true;
        return false;
    }

    private static PmtStream Describe(int type, int pid, ReadOnlySpan<byte> descriptors)
    {
        var kind = EsKind.Other;
        string? codec = null;
        switch (type)
        {
            case 0x01 or 0x02: kind = EsKind.Video; codec = "mpeg2video"; break;
            case 0x1B: kind = EsKind.Video; codec = "h264"; break;
            case 0x24: kind = EsKind.Video; codec = "hevc"; break;
            case 0x03 or 0x04: kind = EsKind.Audio; codec = "mp2"; break;
            case 0x0F: kind = EsKind.Audio; codec = "aac"; break;
            case 0x11: kind = EsKind.Audio; codec = "aac_latm"; break;
            case 0x81: kind = EsKind.Audio; codec = "ac3"; break;
            case 0x87: kind = EsKind.Audio; codec = "eac3"; break;
        }
        string? language = null;
        var audioDescription = false;
        var encrypted = false;
        foreach (var (tag, raw) in Descriptors.Each(descriptors))
        {
            ReadOnlySpan<byte> data = raw;
            switch (tag)
            {
                case 0x09:
                    encrypted = true;
                    break;
                case 0x0A when data.Length >= 4: // ISO 639 language + audio type
                    language ??= Ascii(data[..3]);
                    if (data[3] == 0x03) audioDescription = true;
                    break;
                case 0x6A when type == 0x06: kind = EsKind.Audio; codec = "ac3"; break;
                case 0x7A when type == 0x06: kind = EsKind.Audio; codec = "eac3"; break;
                case 0x7C when type == 0x06: kind = EsKind.Audio; codec = "aac"; break;
                case 0x56 when type == 0x06: // teletext
                    kind = EsKind.Teletext;
                    if (data.Length >= 3) language ??= Ascii(data[..3]);
                    break;
                case 0x59 when type == 0x06: // DVB subtitles
                    kind = EsKind.Subtitles;
                    if (data.Length >= 3) language ??= Ascii(data[..3]);
                    break;
                case 0x7F when data.Length >= 1: // extension descriptor
                    if (data[0] == 0x06 && data.Length >= 2) // supplementary audio
                    {
                        var editorialClassification = (data[1] >> 2) & 0x1F;
                        if (editorialClassification == 0x01) audioDescription = true;
                        if ((data[1] & 0x01) != 0 && data.Length >= 5) language ??= Ascii(data.Slice(2, 3));
                    }
                    break;
            }
        }
        return new PmtStream(type, pid, kind, codec, language, audioDescription, encrypted);
    }

    private static string? Ascii(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
            if (b is < 0x20 or > 0x7E)
                return null;
        return System.Text.Encoding.ASCII.GetString(bytes).ToLowerInvariant();
    }
}

/// <param name="FreeCaMode">Set when one or more of its streams are scrambled.</param>
public sealed record SdtService(int ServiceId, int ServiceType, string? Provider, string? Name, bool FreeCaMode, int RunningStatus, bool EitSchedule, bool EitPresentFollowing);

public sealed record Sdt(bool Actual, int TransportStreamId, int OriginalNetworkId, int Version, int SectionNumber, int LastSectionNumber, IReadOnlyList<SdtService> Services)
{
    public static Sdt Parse(ReadOnlySpan<byte> s)
    {
        var header = SectionHeader.Read(s);
        var body = SectionHeader.Body(s);
        var onid = (body[0] << 8) | body[1];
        var services = new List<SdtService>();
        var i = 3;
        while (i + 5 <= body.Length)
        {
            var sid = (body[i] << 8) | body[i + 1];
            var schedule = (body[i + 2] & 0x02) != 0;
            var presentFollowing = (body[i + 2] & 0x01) != 0;
            var running = body[i + 3] >> 5;
            var freeCa = (body[i + 3] & 0x10) != 0;
            var length = ((body[i + 3] & 0x0F) << 8) | body[i + 4];
            var descriptors = body.Slice(i + 5, Math.Min(length, body.Length - i - 5));
            int type = 0;
            string? provider = null, name = null;
            foreach (var (tag, raw) in Descriptors.Each(descriptors))
            {
                ReadOnlySpan<byte> data = raw;
                if (tag != 0x48 || data.Length < 2) continue;
                type = data[0];
                var providerLength = data[1];
                if (2 + providerLength >= data.Length) continue;
                provider = DvbText.Decode(data.Slice(2, providerLength));
                var nameLength = data[2 + providerLength];
                var nameStart = 3 + providerLength;
                name = DvbText.Decode(data.Slice(nameStart, Math.Min(nameLength, data.Length - nameStart)));
            }
            services.Add(new SdtService(sid, type, NullIfEmpty(provider), NullIfEmpty(name), freeCa, running, schedule, presentFollowing));
            i += 5 + length;
        }
        return new Sdt(header.TableId == SiIds.SdtActual, header.Extension, onid, header.Version, header.Number, header.LastNumber, services);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

public sealed record LogicalChannel(int ServiceId, int Number, bool Visible);

/// <param name="FrequencyHz">From a terrestrial delivery system descriptor, when there is one.</param>
public sealed record NitTransportStream(int TransportStreamId, int OriginalNetworkId, IReadOnlyList<LogicalChannel> Channels, long? FrequencyHz);

public sealed record Nit(bool Actual, int NetworkId, int Version, int SectionNumber, int LastSectionNumber, string? NetworkName, IReadOnlyList<NitTransportStream> TransportStreams)
{
    public static Nit Parse(ReadOnlySpan<byte> s)
    {
        var header = SectionHeader.Read(s);
        var body = SectionHeader.Body(s);
        var networkLength = ((body[0] & 0x0F) << 8) | body[1];
        string? networkName = null;
        foreach (var (tag, data) in Descriptors.Each(body.Slice(2, Math.Min(networkLength, body.Length - 2))))
            if (tag == 0x40)
                networkName = DvbText.Decode(data);
        var i = 2 + networkLength;
        var streams = new List<NitTransportStream>();
        if (i + 2 > body.Length) return new Nit(header.TableId == SiIds.NitActual, header.Extension, header.Version, header.Number, header.LastNumber, networkName, streams);
        i += 2; // transport_stream_loop_length
        while (i + 6 <= body.Length)
        {
            var tsid = (body[i] << 8) | body[i + 1];
            var onid = (body[i + 2] << 8) | body[i + 3];
            var length = ((body[i + 4] & 0x0F) << 8) | body[i + 5];
            var descriptors = body.Slice(i + 6, Math.Min(length, body.Length - i - 6));
            var channels = new List<LogicalChannel>();
            long? frequency = null;
            uint privateDataSpecifier = 0;
            foreach (var (tag, raw) in Descriptors.Each(descriptors))
            {
                ReadOnlySpan<byte> data = raw;
                switch (tag)
                {
                    case 0x5F when data.Length >= 4:
                        privateDataSpecifier = (uint)((data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3]);
                        break;
                    case 0x5A when data.Length >= 4: // terrestrial delivery system: centre frequency in 10 Hz units
                        frequency = (long)(uint)((data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3]) * 10;
                        break;
                    case 0x83: // logical channel (EACEM/EICTA, used by most of Europe): 10-bit numbers
                        for (var j = 0; j + 4 <= data.Length; j += 4)
                            channels.Add(new LogicalChannel((data[j] << 8) | data[j + 1], ((data[j + 2] & 0x03) << 8) | data[j + 3], (data[j + 2] & 0x80) != 0));
                        break;
                    case 0x87 when privateDataSpecifier == 0x00000029: // NorDig v2: lists per channel list
                        var k = 0;
                        while (k + 2 <= data.Length)
                        {
                            var nameLength = data[k + 1];
                            k += 2 + nameLength + 3; // channel_list_id, name length, name, country code
                            if (k >= data.Length) break;
                            var descriptorLength = data[k++];
                            for (var j = k; j + 4 <= Math.Min(k + descriptorLength, data.Length); j += 4)
                                channels.Add(new LogicalChannel((data[j] << 8) | data[j + 1], ((data[j + 2] & 0x03) << 8) | data[j + 3], (data[j + 2] & 0x80) != 0));
                            k += descriptorLength;
                        }
                        break;
                }
            }
            streams.Add(new NitTransportStream(tsid, onid, channels, frequency));
            i += 6 + length;
        }
        return new Nit(header.TableId == SiIds.NitActual, header.Extension, header.Version, header.Number, header.LastNumber, networkName, streams);
    }
}

/// <param name="Genres">Content descriptor nibbles (level 1 * 16 + level 2), e.g. 0x10 = film, 0x20 = news.</param>
public sealed record EitEvent(int EventId, DateTime StartUtc, TimeSpan Duration, int RunningStatus, bool Scrambled,
    string? Title, string? ShortText, string? ExtendedText, IReadOnlyList<int> Genres, int? ParentalRating)
{
    public DateTime EndUtc => StartUtc + Duration;
}

public sealed record Eit(byte TableId, int ServiceId, int TransportStreamId, int OriginalNetworkId, int Version,
    int SectionNumber, int LastSectionNumber, int SegmentLastSectionNumber, int LastTableId, IReadOnlyList<EitEvent> Events)
{
    public bool IsPresentFollowing => TableId is SiIds.EitPfActual or SiIds.EitPfOther;

    /// <summary>About this multiplex's own services (present/following 0x4E, schedule 0x50–0x5F), not another's.</summary>
    public bool IsActual => TableId is SiIds.EitPfActual or >= 0x50 and <= 0x5F;

    public static bool IsEit(byte tableId) => tableId is >= 0x4E and <= 0x6F;

    public static Eit Parse(ReadOnlySpan<byte> s)
    {
        var header = SectionHeader.Read(s);
        var body = SectionHeader.Body(s);
        var tsid = (body[0] << 8) | body[1];
        var onid = (body[2] << 8) | body[3];
        var segmentLast = body[4];
        var lastTable = body[5];
        var events = new List<EitEvent>();
        var i = 6;
        while (i + 12 <= body.Length)
        {
            var eventId = (body[i] << 8) | body[i + 1];
            var start = DvbTime.Read(body.Slice(i + 2, 5));
            var duration = DvbTime.Duration(body.Slice(i + 7, 3));
            var running = body[i + 10] >> 5;
            var scrambled = (body[i + 10] & 0x10) != 0;
            var length = ((body[i + 10] & 0x0F) << 8) | body[i + 11];
            var descriptors = body.Slice(i + 12, Math.Min(length, body.Length - i - 12));
            string? title = null, shortText = null;
            var extended = new System.Text.StringBuilder();
            var genres = new List<int>();
            int? rating = null;
            foreach (var (tag, raw) in Descriptors.Each(descriptors))
            {
                ReadOnlySpan<byte> data = raw;
                switch (tag)
                {
                    case 0x4D when data.Length >= 5: // short event: language, name, text
                        var nameLength = data[3];
                        if (4 + nameLength >= data.Length) break;
                        title ??= DvbText.Decode(data.Slice(4, nameLength));
                        var textLength = data[4 + nameLength];
                        var textStart = 5 + nameLength;
                        shortText ??= DvbText.Decode(data.Slice(textStart, Math.Min(textLength, data.Length - textStart)));
                        break;
                    case 0x4E when data.Length >= 6: // extended event, in numbered parts: items, then text
                        var itemsLength = data[4];
                        var k = 5 + itemsLength;
                        if (k >= data.Length) break;
                        var extendedLength = data[k];
                        extended.Append(DvbText.Decode(data.Slice(k + 1, Math.Min(extendedLength, data.Length - k - 1))));
                        break;
                    case 0x54: // content (genre)
                        for (var j = 0; j + 2 <= data.Length; j += 2) genres.Add(data[j]);
                        break;
                    case 0x55 when data.Length >= 4: // parental rating: 0x01–0x0F = minimum age − 3
                        if (data[3] is >= 0x01 and <= 0x0F) rating = data[3] + 3;
                        break;
                }
            }
            if (start is { } startUtc)
                events.Add(new EitEvent(eventId, startUtc, duration, running, scrambled, Empty(title), Empty(shortText),
                    Empty(extended.ToString()), genres, rating));
            i += 12 + length;
        }
        return new Eit(header.TableId, header.Extension, tsid, onid, header.Version, header.Number, header.LastNumber, segmentLast, lastTable, events);
    }

    private static string? Empty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>The broadcast's clock (TDT, or TOT).</summary>
public static class Tdt
{
    public static DateTime? Parse(ReadOnlySpan<byte> s) => s.Length >= 8 ? DvbTime.Read(s.Slice(3, 5)) : null;
}

/// <summary>DVB times: a 16-bit Modified Julian Date and BCD hours, minutes, seconds (UTC); BCD durations.</summary>
public static class DvbTime
{
    private static readonly DateTime MjdEpoch = new(1858, 11, 17, 0, 0, 0, DateTimeKind.Utc);

    public static DateTime? Read(ReadOnlySpan<byte> b)
    {
        if (b[0] == 0xFF && b[1] == 0xFF) return null; // undefined
        var mjd = (b[0] << 8) | b[1];
        int h = Bcd(b[2]), m = Bcd(b[3]), s = Bcd(b[4]);
        if (h > 23 || m > 59 || s > 59) return null;
        return MjdEpoch.AddDays(mjd).AddHours(h).AddMinutes(m).AddSeconds(s);
    }

    public static TimeSpan Duration(ReadOnlySpan<byte> b) => new(Bcd(b[0]), Bcd(b[1]), Bcd(b[2]));

    public static void Write(DateTime utc, Span<byte> b)
    {
        var mjd = (int)(utc.Date - MjdEpoch).TotalDays;
        b[0] = (byte)(mjd >> 8);
        b[1] = (byte)mjd;
        b[2] = ToBcd(utc.Hour);
        b[3] = ToBcd(utc.Minute);
        b[4] = ToBcd(utc.Second);
    }

    public static void WriteDuration(TimeSpan duration, Span<byte> b)
    {
        var hours = Math.Min(99, (int)duration.TotalHours);
        b[0] = ToBcd(hours);
        b[1] = ToBcd(duration.Minutes);
        b[2] = ToBcd(duration.Seconds);
    }

    private static int Bcd(byte value) => (value >> 4) * 10 + (value & 0x0F);

    private static byte ToBcd(int value) => (byte)(((value / 10) << 4) | (value % 10));
}

/// <summary>Walks a descriptor loop (tag, length, data).</summary>
public static class Descriptors
{
    public static List<(byte Tag, byte[] Data)> Each(ReadOnlySpan<byte> loop)
    {
        var result = new List<(byte, byte[])>();
        var i = 0;
        while (i + 2 <= loop.Length)
        {
            var tag = loop[i];
            var length = loop[i + 1];
            if (i + 2 + length > loop.Length) break;
            result.Add((tag, loop.Slice(i + 2, length).ToArray()));
            i += 2 + length;
        }
        return result;
    }
}
