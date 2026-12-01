using System.Text;

namespace StroopwafelCast.Core.LiveTv.Tuners.Si;

/// <summary>
/// Builds PSI/SI sections (with their CRC): the single-service PAT a channel stream gets, and the SDT, NIT, EIT and TDT
/// the simulated tuner broadcasts (and tests parse).
/// </summary>
public static class SectionWriter
{
    /// <summary>A long-form section: header, body, CRC.</summary>
    public static byte[] Long(byte tableId, int extension, int version, int number, int lastNumber, ReadOnlySpan<byte> body, bool privateIndicator = false)
    {
        var length = 5 + body.Length + 4;
        if (length > 4093) throw new ArgumentException("Section too long.", nameof(body));
        var s = new byte[3 + length];
        s[0] = tableId;
        s[1] = (byte)(0x80 | (privateIndicator ? 0x40 : 0) | 0x30 | ((length >> 8) & 0x0F));
        s[2] = (byte)length;
        s[3] = (byte)(extension >> 8);
        s[4] = (byte)extension;
        s[5] = (byte)(0xC0 | ((version & 0x1F) << 1) | 0x01);
        s[6] = (byte)number;
        s[7] = (byte)lastNumber;
        body.CopyTo(s.AsSpan(8));
        var crc = Crc32Mpeg.Compute(s.AsSpan(0, s.Length - 4));
        s[^4] = (byte)(crc >> 24);
        s[^3] = (byte)(crc >> 16);
        s[^2] = (byte)(crc >> 8);
        s[^1] = (byte)crc;
        return s;
    }

    public static byte[] Pat(int transportStreamId, int version, IEnumerable<PatProgram> programs)
    {
        var body = new List<byte>();
        foreach (var p in programs)
        {
            body.Add((byte)(p.ProgramNumber >> 8));
            body.Add((byte)p.ProgramNumber);
            body.Add((byte)(0xE0 | (p.Pid >> 8)));
            body.Add((byte)p.Pid);
        }
        return Long(SiIds.PatTable, transportStreamId, version, 0, 0, body.ToArray());
    }

    public static byte[] Sdt(bool actual, int transportStreamId, int originalNetworkId, int version, IEnumerable<SdtService> services)
    {
        var body = new List<byte> { (byte)(originalNetworkId >> 8), (byte)originalNetworkId, 0xFF };
        foreach (var service in services)
        {
            var provider = Text(service.Provider);
            var name = Text(service.Name);
            var descriptor = new List<byte> { 0x48, (byte)(3 + provider.Length + name.Length), (byte)service.ServiceType, (byte)provider.Length };
            descriptor.AddRange(provider);
            descriptor.Add((byte)name.Length);
            descriptor.AddRange(name);
            body.Add((byte)(service.ServiceId >> 8));
            body.Add((byte)service.ServiceId);
            body.Add((byte)(0xFC | (service.EitSchedule ? 0x02 : 0) | (service.EitPresentFollowing ? 0x01 : 0)));
            body.Add((byte)((service.RunningStatus << 5) | (service.FreeCaMode ? 0x10 : 0) | (descriptor.Count >> 8)));
            body.Add((byte)descriptor.Count);
            body.AddRange(descriptor);
        }
        return Long(actual ? SiIds.SdtActual : SiIds.SdtOther, transportStreamId, version, 0, 0, body.ToArray());
    }

    public static byte[] Nit(bool actual, int networkId, int version, string? networkName, IEnumerable<NitTransportStream> streams)
    {
        var networkDescriptors = new List<byte>();
        if (networkName is not null)
        {
            var name = Text(networkName);
            networkDescriptors.Add(0x40);
            networkDescriptors.Add((byte)name.Length);
            networkDescriptors.AddRange(name);
        }
        var loop = new List<byte>();
        foreach (var ts in streams)
        {
            var descriptors = new List<byte>();
            if (ts.FrequencyHz is { } hz)
            {
                var units = (uint)(hz / 10);
                descriptors.AddRange([0x5A, 11, (byte)(units >> 24), (byte)(units >> 16), (byte)(units >> 8), (byte)units, 0x1F, 0x83, 0x6F, 0xFF, 0xFF, 0xFF, 0xFF]);
            }
            if (ts.Channels.Count > 0)
            {
                descriptors.AddRange([0x5F, 4, 0x00, 0x00, 0x00, 0x28]); // EACEM
                descriptors.Add(0x83);
                descriptors.Add((byte)(ts.Channels.Count * 4));
                foreach (var c in ts.Channels)
                {
                    descriptors.Add((byte)(c.ServiceId >> 8));
                    descriptors.Add((byte)c.ServiceId);
                    descriptors.Add((byte)((c.Visible ? 0x80 : 0) | 0x7C | ((c.Number >> 8) & 0x03)));
                    descriptors.Add((byte)c.Number);
                }
            }
            loop.Add((byte)(ts.TransportStreamId >> 8));
            loop.Add((byte)ts.TransportStreamId);
            loop.Add((byte)(ts.OriginalNetworkId >> 8));
            loop.Add((byte)ts.OriginalNetworkId);
            loop.Add((byte)(0xF0 | (descriptors.Count >> 8)));
            loop.Add((byte)descriptors.Count);
            loop.AddRange(descriptors);
        }
        var body = new List<byte> { (byte)(0xF0 | (networkDescriptors.Count >> 8)), (byte)networkDescriptors.Count };
        body.AddRange(networkDescriptors);
        body.Add((byte)(0xF0 | (loop.Count >> 8)));
        body.Add((byte)loop.Count);
        body.AddRange(loop);
        return Long(actual ? SiIds.NitActual : SiIds.NitOther, networkId, version, 0, 0, body.ToArray());
    }

    /// <summary>
    /// EIT sections for one service and table: events split over as many sections as needed (4 KB each), numbered
    /// in one segment.
    /// </summary>
    public static List<byte[]> Eit(byte tableId, int serviceId, int transportStreamId, int originalNetworkId, int version, IReadOnlyList<EitEvent> events, string language = "dut")
    {
        var encoded = events.Select(e => EncodeEvent(e, language)).ToList();
        var groups = new List<List<byte[]>> { new() };
        var size = 0;
        foreach (var e in encoded)
        {
            if (size + e.Length > 3800 && groups[^1].Count > 0)
            {
                groups.Add([]);
                size = 0;
            }
            groups[^1].Add(e);
            size += e.Length;
        }
        var last = groups.Count - 1;
        var sections = new List<byte[]>();
        for (var n = 0; n < groups.Count; n++)
        {
            var body = new List<byte>
            {
                (byte)(transportStreamId >> 8), (byte)transportStreamId,
                (byte)(originalNetworkId >> 8), (byte)originalNetworkId,
                (byte)last, tableId,
            };
            foreach (var e in groups[n]) body.AddRange(e);
            sections.Add(Long(tableId, serviceId, version, n, last, body.ToArray()));
        }
        return sections;
    }

    private static byte[] EncodeEvent(EitEvent e, string language)
    {
        var descriptors = new List<byte>();
        var lang = Encoding.ASCII.GetBytes(language.PadRight(3)[..3]);
        var title = Text(e.Title, 120);
        var text = Text(e.ShortText, 120);
        descriptors.Add(0x4D);
        descriptors.Add((byte)(3 + 1 + title.Length + 1 + text.Length));
        descriptors.AddRange(lang);
        descriptors.Add((byte)title.Length);
        descriptors.AddRange(title);
        descriptors.Add((byte)text.Length);
        descriptors.AddRange(text);
        if (e.ExtendedText is { Length: > 0 })
        {
            var extended = Text(e.ExtendedText, 240);
            descriptors.Add(0x4E);
            descriptors.Add((byte)(1 + 3 + 1 + 1 + extended.Length));
            descriptors.Add(0x00); // descriptor 0 of 0
            descriptors.AddRange(lang);
            descriptors.Add(0); // no items
            descriptors.Add((byte)extended.Length);
            descriptors.AddRange(extended);
        }
        if (e.Genres.Count > 0)
        {
            descriptors.Add(0x54);
            descriptors.Add((byte)(e.Genres.Count * 2));
            foreach (var g in e.Genres)
            {
                descriptors.Add((byte)g);
                descriptors.Add(0);
            }
        }
        var bytes = new byte[12 + descriptors.Count];
        bytes[0] = (byte)(e.EventId >> 8);
        bytes[1] = (byte)e.EventId;
        DvbTime.Write(e.StartUtc, bytes.AsSpan(2, 5));
        DvbTime.WriteDuration(e.Duration, bytes.AsSpan(7, 3));
        bytes[10] = (byte)((e.RunningStatus << 5) | (e.Scrambled ? 0x10 : 0) | (descriptors.Count >> 8));
        bytes[11] = (byte)descriptors.Count;
        descriptors.CopyTo(bytes, 12);
        return bytes;
    }

    /// <summary>The TDT: the broadcast's UTC clock (a short section, no CRC).</summary>
    public static byte[] Tdt(DateTime utc)
    {
        var s = new byte[8];
        s[0] = SiIds.TdtTable;
        s[1] = 0x70;
        s[2] = 5;
        DvbTime.Write(utc, s.AsSpan(3, 5));
        return s;
    }

    /// <summary>A DVB string: plain when ASCII, else UTF-8 with its 0x15 table byte.</summary>
    public static byte[] Text(string? value, int maxBytes = 255)
    {
        if (string.IsNullOrEmpty(value)) return [];
        var ascii = value.All(c => c is >= ' ' and <= '~');
        var bytes = ascii ? Encoding.ASCII.GetBytes(value) : [0x15, .. Encoding.UTF8.GetBytes(value)];
        return bytes.Length <= maxBytes ? bytes : bytes[..maxBytes];
    }
}

/// <summary>Cuts sections into TS packets on one PID, keeping its continuity counter.</summary>
public sealed class TsSectionPacketizer(int pid)
{
    private int _cc;

    public int Pid => pid;

    public List<byte[]> Packets(ReadOnlySpan<byte> section)
    {
        var packets = new List<byte[]>();
        var offset = 0;
        var first = true;
        while (offset < section.Length || first)
        {
            var p = new byte[TsPacket.Size];
            p.AsSpan().Fill(0xFF);
            p[0] = TsPacket.Sync;
            p[1] = (byte)((first ? 0x40 : 0) | (pid >> 8));
            p[2] = (byte)pid;
            p[3] = (byte)(0x10 | _cc);
            _cc = (_cc + 1) & 0x0F;
            var i = 4;
            if (first) p[i++] = 0; // pointer field
            var take = Math.Min(TsPacket.Size - i, section.Length - offset);
            section.Slice(offset, take).CopyTo(p.AsSpan(i));
            offset += take;
            first = false;
            packets.Add(p);
        }
        return packets;
    }
}
