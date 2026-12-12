namespace StroopwafelCast.Core.Discs;

/// <summary>
/// A title's program chain as one MPEG program stream for ffmpeg's stdin, from the VOBU at or before a start time.
/// Only the video and the audio streams asked for are kept: one for a stream to watch (no NAV packs, subpictures or other
/// audio, so ffmpeg never has to discover streams), every one for a download. Every pack's SCR, PTS and DTS are moved onto the title's own timeline (plus
/// <see cref="Base"/>): cells may restart their clocks, and ffmpeg then sees one rising timeline. Cells are read for
/// one angle by <see cref="DvdCellReader"/>.
/// </summary>
public sealed class DvdTitleStream : Stream
{
    /// <summary>Added to every timestamp, so audio that starts a little before the first picture never goes negative.</summary>
    public const double Base = 1.0;

    private const int ChunkSectors = 128;
    private const long Wrap = 1L << 33;

    private readonly SectorReader _vobs;
    private readonly DvdCellReader _reader;
    private readonly (int StreamId, int Substream)[] _audio;
    private readonly int? _subpicture;
    private bool _announced;
    private readonly byte[] _chunk = new byte[ChunkSectors * DvdSource.SectorSize];
    private readonly byte[] _out = new byte[(ChunkSectors + 1) * DvdSource.SectorSize]; // + the empty unit at the head
    private int _outAt, _outLength;
    private int _offsetCell = -1;
    private long _offset;

    // At the head of the stream, audio before the first picture is dropped, so the stream starts with its picture and
    // ffmpeg's -ss (relative to the stream's first timestamp) lands exactly.
    private bool _head = true;
    private readonly long _floor;

    /// <param name="pgcn">The title PGC (1-based) in <paramref name="vts"/>.</param>
    /// <param name="audio">The DVD logical audio stream (0–7).</param>
    /// <param name="angle">The angle (1–9) played in the title's angle blocks.</param>
    /// <param name="subpicture">
    /// A physical subpicture stream (0–31) kept too, for the transcode to draw in: an empty unit at the head tells ffmpeg
    /// it's there (the pipe isn't searched for streams) and gives the overlay a first, empty picture.
    /// </param>
    public DvdTitleStream(DvdSource source, DvdTitleSet vts, int pgcn, int audio, double start, int angle = 1, int? subpicture = null)
        : this(source, vts, pgcn, [audio], start, angle, subpicture)
    {
    }

    /// <param name="audio">The DVD logical audio streams (0–7) to keep.</param>
    public DvdTitleStream(DvdSource source, DvdTitleSet vts, int pgcn, IReadOnlyList<int> audio, double start, int angle = 1, int? subpicture = null)
    {
        _subpicture = subpicture;
        if (pgcn < 1 || pgcn > vts.Pgcs.Count) throw new DvdException($"The disc has no title {vts.Number}:{pgcn}.");
        var pgc = vts.Pgcs[pgcn - 1];
        _vobs = source.Vobs(vts.Number, menu: false);
        _reader = new DvdCellReader(_vobs, DvdCellReader.CellsOf(pgc, angle));
        if (_reader.Cells.Count == 0) throw new DvdException("The title has no cells.");

        _audio = [.. audio.Distinct().Select(a => AudioIds(vts, pgc, a))];

        var cell = _reader.CellAt(start);
        var (first, cellStart) = _reader.Cells[cell];
        var timeMap = pgcn <= vts.TimeMaps.Count ? vts.TimeMaps[pgcn - 1] : null;
        var nav = _reader.Locate(cell, start, Hint(timeMap, start));
        StartTime = nav is null ? cellStart : cellStart + nav.CellElapsed;
        _reader.Seek(cell, nav?.Sector ?? first.FirstSector);
        if (_audio.Length == 1)
            _audio = [PresentAudio(vts, pgc, cell, nav?.Sector ?? first.FirstSector, Math.Clamp(audio[0], 0, 7))];
        // A pack's PTS is that of the first audio frame starting in it; the tail of the frame before it comes first, up
        // to one frame (32 ms for AC-3) earlier. Audio from 50 ms after the picture on starts after it.
        _floor = (long)Math.Round((StreamStart + 0.05) * 90000);
    }

    /// <summary>How far into a title a stream looks for its audio before falling back to another track.</summary>
    private const int AudioProbeSectors = 2048;

    /// <summary>
    /// The audio stream to keep: the one asked for, or, when the title doesn't carry it (a disc may list a track in the
    /// program chain that only some of its titles have), the first track it does carry. The title is looked at from
    /// where the stream starts, until the track asked for turns up (at once, usually) or for a few MB.
    /// </summary>
    private (int StreamId, int Substream) PresentAudio(DvdTitleSet vts, DvdPgc pgc, int cell, long sector, int audio)
    {
        var wanted = AudioIds(vts, pgc, audio);
        var others = Enumerable.Range(0, Math.Min(8, pgc.AudioStreams.Count)).Where(a => a != audio && pgc.AudioStreams[a] is not null)
            .Select(a => AudioIds(vts, pgc, a)).ToList();
        var seen = new HashSet<(int, int)>();
        var probe = new DvdCellReader(_vobs, _reader.Cells);
        probe.Seek(cell, sector);
        var buffer = new byte[ChunkSectors * DvdSource.SectorSize];
        for (var looked = 0; looked < AudioProbeSectors;)
        {
            var read = probe.Read(buffer, out _);
            if (read == 0) break;
            looked += read;
            for (var i = 0; i < read; i++)
            {
                foreach (var p in ProgramStream.Packets(buffer.AsSpan(i * DvdSource.SectorSize, DvdSource.SectorSize)))
                {
                    if (p.StreamId == wanted.StreamId && (wanted.Substream < 0 || p.SubstreamId == wanted.Substream)) return wanted;
                    seen.Add((p.StreamId, p.IsPrivate1 ? p.SubstreamId : -1));
                }
            }
        }
        foreach (var other in others)
            if (seen.Contains(other)) return other;
        return wanted;
    }

    /// <summary>The time map's VOBU at or before <paramref name="start"/>: where a walk through a plain cell can begin.</summary>
    private static long? Hint(DvdTimeMap? map, double start)
    {
        if (map is not { Unit: > 0 }) return null;
        var k = (int)Math.Floor(start / map.Unit) - 1;
        return k >= 0 && k < map.Sectors.Count ? map.Sectors[k] : null;
    }

    /// <summary>The title time of the VOBU the stream starts at: at or before the start asked for.</summary>
    public double StartTime { get; }

    /// <summary>The timestamp (seconds) that <see cref="StartTime"/> has in the stream.</summary>
    public double StreamStart => StartTime + Base;

    /// <summary>
    /// The id ffmpeg's MPEG demuxer gives a logical audio stream (for <c>-map 0:i:…</c>): the private stream 1 substream
    /// (0x80 AC-3, 0x88 DTS, 0xA0 LPCM), or 0x100 + the stream id for MPEG audio.
    /// </summary>
    public static int FfmpegId(DvdTitleSet vts, DvdPgc pgc, int audio)
    {
        var (streamId, substream) = AudioIds(vts, pgc, audio);
        return substream >= 0 ? substream : 0x100 + streamId;
    }

    /// <summary>The (stream id, private stream 1 substream or -1) of a logical audio stream.</summary>
    public static (int StreamId, int Substream) AudioIds(DvdTitleSet vts, DvdPgc pgc, int audio)
    {
        audio = Math.Clamp(audio, 0, 7);
        var physical = pgc.AudioStreams[audio] ?? audio;
        var coding = audio < vts.Audio.Count ? vts.Audio[audio].Coding : "ac3";
        return coding switch
        {
            "dts" => (0xBD, 0x88 + physical),
            "lpcm" => (0xBD, 0xA0 + physical),
            "mpeg1" or "mpeg2" => (0xC0 + physical, -1),
            _ => (0xBD, 0x80 + physical),
        };
    }

    /// <summary>What to add to a cell's timestamps to put them on the title's timeline (+ <see cref="Base"/>).</summary>
    private long CellOffset((DvdCell Cell, double Start) entry)
    {
        // The cell's first VOBU (its own, also in an interleaved block: each angle's cell starts at its first unit).
        var buffer = new byte[DvdSource.SectorSize];
        var first = 0L;
        if (_vobs.Read(entry.Cell.FirstSector, buffer) > 0 && NavPack.Is(buffer))
            first = NavPack.Parse(buffer, entry.Cell.FirstSector).VobuStartPtm;
        return (long)Math.Round((entry.Start + Base) * 90000) - first;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        while (_outAt >= _outLength)
        {
            if (!Fill()) return 0;
        }
        var n = Math.Min(buffer.Length, _outLength - _outAt);
        _out.AsSpan(_outAt, n).CopyTo(buffer);
        _outAt += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(Read(buffer, offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Read(buffer.Span));

    /// <summary>Reads the next chunk of the current cell (moving on to the next cell at its end) and keeps what's wanted.</summary>
    private bool Fill()
    {
        _outAt = _outLength = 0;
        while (true)
        {
            var read = _reader.Read(_chunk, out var cell);
            if (read == 0) return false; // the title's end, or the VOBs end early (a damaged copy)
            if (cell != _offsetCell)
            {
                _offset = CellOffset(_reader.Cells[cell]);
                _offsetCell = cell;
            }
            for (var i = 0; i < read; i++)
            {
                var sector = _chunk.AsSpan(i * DvdSource.SectorSize, DvdSource.SectorSize);
                if (!Keep(sector)) continue;
                var target = _out.AsSpan(_outLength, DvdSource.SectorSize);
                sector.CopyTo(target);
                Retime(target, _offset);
                if (_head && EarlyAudio(target)) continue;
                if (_subpicture is { } stream && !_announced)
                {
                    // Before the first pack: the empty unit, with that pack's clock.
                    _announced = true;
                    var announce = EmptyUnit(target, stream, (long)Math.Round(StreamStart * 90000));
                    target.CopyTo(_out.AsSpan(_outLength + DvdSource.SectorSize, DvdSource.SectorSize));
                    announce.CopyTo(target);
                    _outLength += DvdSource.SectorSize;
                }
                _outLength += DvdSource.SectorSize;
            }
            if (_outLength > 0) return true;
        }
    }

    private bool Keep(ReadOnlySpan<byte> sector)
    {
        foreach (var p in ProgramStream.Packets(sector))
        {
            if (p.IsVideo) return true;
            if (_subpicture is { } stream && p.IsPrivate1 && p.SubstreamId == 0x20 + stream) return true;
            foreach (var (streamId, substream) in _audio)
                if (p.StreamId == streamId && (substream < 0 || p.SubstreamId == substream)) return true;
        }
        return false;
    }

    /// <summary>At the head: an audio-only pack timed before the first picture (dropped); a later one ends the head.</summary>
    private bool EarlyAudio(ReadOnlySpan<byte> sector)
    {
        foreach (var p in ProgramStream.Packets(sector))
        {
            if (p.IsVideo) return false;
            if (p.PtsAt < 0) continue;
            var early = ProgramStream.ReadTimestamp(sector[p.PtsAt..]) < _floor;
            // A subtitle before the picture is dropped too (ffmpeg would start the stream at it), but doesn't end the head.
            if (p.IsPrivate1 && p.SubstreamId is >= 0x20 and <= 0x3F) return early;
            if (early) return true;
            _head = false;
            return false;
        }
        return false;
    }

    /// <summary>
    /// A pack holding an empty subpicture unit (shown at <paramref name="pts"/>: nothing, then stop) of
    /// <paramref name="stream"/>, with the pack header (and so the clock) of <paramref name="next"/>.
    /// </summary>
    internal static byte[] EmptyUnit(ReadOnlySpan<byte> next, int stream, long pts)
    {
        var s = new byte[DvdSource.SectorSize];
        next[..14].CopyTo(s); // pack header: start code, SCR, mux rate (MPEG-2, no stuffing)
        s[13] &= 0xF8;
        byte[] unit = [0x00, 0x0A, 0x00, 0x04, 0x00, 0x00, 0x00, 0x04, 0x02, 0xFF]; // size 10; commands at 4: stop display, end
        var at = 14;
        s[at] = 0; s[at + 1] = 0; s[at + 2] = 1; s[at + 3] = 0xBD;
        var length = 3 + 5 + 1 + unit.Length;
        s[at + 4] = (byte)(length >> 8); s[at + 5] = (byte)length;
        s[at + 6] = 0x81; s[at + 7] = 0x80; s[at + 8] = 5; // MPEG-2 PES, PTS only
        s[at + 9] = 0x21;
        ProgramStream.WriteTimestamp(s.AsSpan(at + 9), pts);
        s[at + 14] = (byte)(0x20 + stream);
        unit.CopyTo(s.AsSpan(at + 15));
        // The rest is a padding packet.
        var pad = at + 6 + length;
        var padLength = DvdSource.SectorSize - pad - 6;
        s[pad] = 0; s[pad + 1] = 0; s[pad + 2] = 1; s[pad + 3] = 0xBE;
        s[pad + 4] = (byte)(padLength >> 8); s[pad + 5] = (byte)padLength;
        s.AsSpan(pad + 6).Fill(0xFF);
        return s;
    }

    /// <summary>Moves a pack's SCR and its packets' PTS/DTS by <paramref name="offset"/> (90 kHz, modulo 2^33).</summary>
    internal static void Retime(Span<byte> sector, long offset)
    {
        if ((sector[4] & 0xC0) == 0x40)
            ProgramStream.WriteScr(sector, Mod(ProgramStream.ReadScr(sector) + offset));
        foreach (var p in ProgramStream.Packets(sector))
        {
            if (p.PtsAt > 0) ProgramStream.WriteTimestamp(sector[p.PtsAt..], Mod(ProgramStream.ReadTimestamp(sector[p.PtsAt..]) + offset));
            if (p.DtsAt > 0) ProgramStream.WriteTimestamp(sector[p.DtsAt..], Mod(ProgramStream.ReadTimestamp(sector[p.DtsAt..]) + offset));
        }
    }

    private static long Mod(long v) => ((v % Wrap) + Wrap) % Wrap;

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
