using System.Buffers.Binary;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// A Blu-ray film as one MPEG transport stream for ffmpeg's stdin, from the picture at or before a start time that
/// decoding can begin at (the disc's seek table says where it is). Only the tracks asked for are kept, announced in tables
/// of our own, so ffmpeg never has to discover streams. Every PTS and DTS is moved onto the film's own timeline (plus
/// <see cref="Base"/>): each clip has its own clock, and ffmpeg then sees one rising timeline.
/// </summary>
public sealed class BlurayStream : Stream
{
    /// <summary>Added to every timestamp, so a first picture's DTS never goes negative.</summary>
    public const double Base = 1.0;

    private const long BaseTicks = (long)(Base * BlurayDisc.Clock);
    private const int TsPacket = 188;
    private const int ChunkPackets = 5 * 1024; // just under 1 MB
    private const int TablesPid = 0x100;
    private const long Wrap = 1L << 33;

    private readonly BlurayDisc _disc;
    private readonly bool _onePicture;
    private readonly Track?[] _byPid = new Track?[0x2000];
    private readonly byte[] _chunk = new byte[ChunkPackets * ClipReader.PacketSize];
    private readonly byte[] _out = new byte[ChunkPackets * TsPacket];
    private readonly byte[] _tables;
    private int _outAt, _outLength, _tablesAt;

    private int _part;
    private long _packet, _endPacket;
    private FileStream? _image;

    /// <summary>The film time the stream starts at: what's timed before it is dropped (90 kHz).</summary>
    private long _floor;
    private int _pictures;
    private bool _ended;
    private bool _playing;

    private sealed class Track(string type)
    {
        public bool IsVideo { get; } = type == "video";

        /// <summary>Whether the PES packet being read is wanted (decided at its start).</summary>
        public bool Keep { get; set; }
        public int Counter { get; set; }
    }

    /// <param name="tracks">The tracks to keep, from <see cref="BlurayDisc.Tracks"/>.</param>
    /// <param name="onePicture">End after the first picture (a seek preview needs no more).</param>
    public BlurayStream(BlurayDisc disc, IReadOnlyList<BlurayTrack> tracks, double start, bool onePicture = false)
    {
        _disc = disc;
        _onePicture = onePicture;
        foreach (var track in tracks) _byPid[track.Pid] = new Track(track.Type);
        _tables = Tables(tracks);

        var at = (long)Math.Round(Math.Clamp(start, 0, Math.Max(0, disc.Duration - 0.1)) * BlurayDisc.Clock);
        _part = disc.PartAt(at);
        var part = disc.Parts[_part];
        var key = part.KeyAt(at - part.Start);
        (_packet, _endPacket) = (key.Packet, part.EndPacket);
        _floor = Math.Max(part.Start, part.Start + key.Pts - part.In);
        try
        {
            // The first picture's own time (the seek table's is cut to 6 ms).
            if (tracks.Any(t => t.Type == "video")) Fill();
        }
        catch
        {
            _image?.Dispose();
            throw;
        }
        _playing = !onePicture && tracks.Any(t => t.Type == "video");
        if (_playing) disc.AddPlaying(1);
    }

    /// <summary>Ends a read that finds nothing to keep for long (subtitles alone can be minutes apart).</summary>
    public CancellationToken Cancel { get; init; }

    /// <summary>Asked after every megabyte with the film time read up to; false ends the stream there.</summary>
    public Func<double, bool>? GoOn { get; init; }

    /// <summary>The film time of the stream's first picture: at or before the start asked for.</summary>
    public double StartTime => _floor / (double)BlurayDisc.Clock;

    public override int Read(Span<byte> buffer)
    {
        if (_tablesAt < _tables.Length)
        {
            var head = Math.Min(buffer.Length, _tables.Length - _tablesAt);
            _tables.AsSpan(_tablesAt, head).CopyTo(buffer);
            _tablesAt += head;
            return head;
        }
        while (_outAt >= _outLength)
            if (!Fill()) return 0;
        var n = Math.Min(buffer.Length, _outLength - _outAt);
        _out.AsSpan(_outAt, n).CopyTo(buffer);
        _outAt += n;
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(Read(buffer, offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Read(buffer.Span));

    /// <summary>Reads chunks (moving on to the next clip at a part's end) until one has something to keep.</summary>
    private bool Fill()
    {
        _outAt = _outLength = 0;
        while (_outLength == 0 && !_ended)
        {
            Cancel.ThrowIfCancellationRequested();
            var part = _disc.Parts[_part];
            var wanted = (int)Math.Min(ChunkPackets, _endPacket - _packet);
            var read = wanted <= 0 ? 0 : part.File.Read(_image ??= part.File.Open(), _packet, _chunk.AsSpan(0, wanted * ClipReader.PacketSize));
            if (read == 0)
            {
                // A part that ends early (a damaged copy) ends the film there, rather than jumping ahead in it.
                if (wanted > 0 || _part + 1 >= _disc.Parts.Count) return false;
                part = _disc.Parts[++_part];
                (_packet, _endPacket) = (part.KeyAt(0).Packet, part.EndPacket);
                foreach (var track in _byPid) track?.Keep = false;
                continue;
            }
            _packet += read;
            for (var i = 0; i < read && !_ended; i++) Take(_chunk.AsSpan(i * ClipReader.PacketSize + 4, TsPacket), part);
            if (GoOn is { } goOn && !goOn((part.Start + Math.Clamp(part.TimeAt(_packet) - part.In, 0, part.Length)) / (double)BlurayDisc.Clock)) _ended = true;
        }
        return _outLength > 0;
    }

    /// <summary>Copies a packet to the output when its track and time are wanted.</summary>
    private void Take(ReadOnlySpan<byte> packet, BlurayPart part)
    {
        if (packet[0] != 0x47 || _byPid[(packet[1] & 0x1F) << 8 | packet[2]] is not { } track) return;
        var hasPayload = (packet[3] & 0x10) != 0;
        var payload = (packet[3] & 0x20) != 0 ? 5 + packet[4] : 4;
        if (!hasPayload || payload >= TsPacket) return;

        long? pts = null;
        var starts = (packet[1] & 0x40) != 0;
        if (starts)
        {
            if (track.IsVideo && _onePicture && _pictures > 0)
            {
                _ended = true;
                return;
            }
            pts = Pts(packet[payload..]);
            if (pts is { } clip)
            {
                var inPart = Signed(clip - part.In);
                var film = part.Start + inPart;
                if (track.IsVideo && _pictures == 0) _floor = Math.Max(part.Start, film);
                // Pictures that show before the first one but come after it need pictures from before it: they can't be
                // decoded. Sound and subtitles start with the picture too, or ffmpeg would start the stream at them.
                track.Keep = inPart >= 0 && inPart < part.Length && film >= _floor && (_pictures > 0 || track.IsVideo || !HasVideo);
            }
        }
        if (!track.Keep) return;
        if (starts && track.IsVideo) _pictures++;

        var target = _out.AsSpan(_outLength, TsPacket);
        packet.CopyTo(target);
        // Packets are left out, so the counters that would show a loss are our own.
        target[3] = (byte)(target[3] & 0xF0 | track.Counter);
        track.Counter = track.Counter + 1 & 0x0F;
        if (pts is not null) Retime(target[payload..], part.Start + BaseTicks - part.In);
        _outLength += TsPacket;
    }

    private bool HasVideo => _hasVideo ??= _byPid.Any(t => t is { IsVideo: true });
    private bool? _hasVideo;

    /// <summary>The PTS in a PES header at the start of a payload, or null.</summary>
    public static long? Pts(ReadOnlySpan<byte> pes) =>
        pes.Length >= 14 && pes[0] == 0 && pes[1] == 0 && pes[2] == 1 && (pes[6] & 0xC0) == 0x80 && (pes[7] & 0x80) != 0
            ? ProgramStream.ReadTimestamp(pes[9..]) : null;

    private static void Retime(Span<byte> pes, long offset)
    {
        ProgramStream.WriteTimestamp(pes[9..], Mod(ProgramStream.ReadTimestamp(pes[9..]) + offset));
        if ((pes[7] & 0x40) != 0 && pes.Length >= 19)
            ProgramStream.WriteTimestamp(pes[14..], Mod(ProgramStream.ReadTimestamp(pes[14..]) + offset));
    }

    private static long Mod(long v) => (v % Wrap + Wrap) % Wrap;

    /// <summary>A difference of two 33-bit times, which start over after 26 hours.</summary>
    private static long Signed(long v) => Mod(v + Wrap / 2) - Wrap / 2;

    // ---- Tables ------------------------------------------------------------------------------------

    /// <summary>The program tables (PAT and PMT) that announce the tracks, as packets.</summary>
    private static byte[] Tables(IReadOnlyList<BlurayTrack> tracks)
    {
        // "HDMV" makes ffmpeg read the stream types as a Blu-ray's. No clock packets: the program has none (0x1FFF).
        List<byte> map = [0xFF, 0xFF, 0xF0, 6, 0x05, 4, (byte)'H', (byte)'D', (byte)'M', (byte)'V'];
        foreach (var track in tracks) map.AddRange([track.Coding, (byte)(0xE0 | track.Pid >> 8), (byte)track.Pid, 0xF0, 0]);
        return [.. Packets(0, Section(0x00, [0, 1, 0xE0 | TablesPid >> 8, TablesPid & 0xFF])), .. Packets(TablesPid, Section(0x02, [.. map]))];
    }

    private static byte[] Section(byte table, byte[] body)
    {
        var length = 5 + body.Length + 4;
        byte[] section = [table, (byte)(0xB0 | length >> 8), (byte)length, 0, 1, 0xC1, 0, 0, .. body, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(section.AsSpan(section.Length - 4), Crc(section.AsSpan(0, section.Length - 4)));
        return section;
    }

    private static List<byte> Packets(int pid, byte[] section)
    {
        byte[] payload = [0, .. section]; // the pointer to the section's start
        var packets = new List<byte>();
        for (int at = 0, n = 0; at < payload.Length; at += TsPacket - 4, n++)
        {
            packets.AddRange([0x47, (byte)((n == 0 ? 0x40 : 0) | pid >> 8), (byte)pid, (byte)(0x10 | n & 0x0F)]);
            var part = payload.AsSpan(at, Math.Min(TsPacket - 4, payload.Length - at));
            packets.AddRange(part);
            packets.AddRange(Enumerable.Repeat((byte)0xFF, TsPacket - 4 - part.Length));
        }
        return packets;
    }

    /// <summary>The CRC-32 of MPEG tables (most significant bit first, no final inversion).</summary>
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= (uint)b << 24;
            for (var i = 0; i < 8; i++) crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
        }
        return crc;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _image?.Dispose();
            if (_playing) _disc.AddPlaying(-1);
            _playing = false;
        }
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
