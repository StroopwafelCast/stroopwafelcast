using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// Copies a Blu-ray film's PGS subtitles into <c>.sup</c> files, one per track. They're spread through the whole film, so
/// all of it is read, slowly while it plays (<see cref="Pace"/>): from where someone watches first (<see cref="BlurayDisc.Watching"/>,
/// also when they seek meanwhile), then the rest. So the files aren't in order and repeat a little; the players sort what
/// they get. Our own reader drops the picture and the sound without ffmpeg, which would wait for the size of a subtitle
/// that comes an hour in.
/// </summary>
public static class BluraySubtitles
{
    /// <summary>How far before a place reading starts, so a subtitle already on screen there is whole.</summary>
    private const double Lead = 5;

    /// <summary>Someone who seeks ahead less than this waits: reading gets there in seconds.</summary>
    private const double Near = 5;

    /// <summary>
    /// How many seconds of the film are read each second while it plays. Reading at full speed filled the line to a
    /// network share, which the film itself plays over. The first <see cref="Lead"/> on both sides of a place goes at full
    /// speed, so this stays ahead of the viewer.
    /// </summary>
    public static double Pace { get; set; } = 1.5;

    /// <summary>After a seek the film has the line to itself for this long.</summary>
    public static TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(1);

    /// <param name="files">The file of each track (<see cref="BlurayTrack.Index"/>), written as the film is read.</param>
    /// <param name="shift">Seconds added to every time, as the readers of these files expect.</param>
    public static void Write(BlurayDisc disc, IReadOnlyDictionary<int, string> files, double shift, CancellationToken ct)
    {
        var tracks = disc.Tracks.Where(t => files.ContainsKey(t.Index)).ToList();
        var writers = new Dictionary<int, Writer>();
        try
        {
            foreach (var track in tracks)
                writers[track.Pid] = new Writer(new FileStream(files[track.Index], FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), shift);
            var done = new Ranges(disc.Duration);
            var packet = new byte[188];
            while (true)
            {
                if (disc.Playing) Wait(Settle - disc.SinceWatching, ct); // first: they may seek on meanwhile
                if (done.Next(disc.Watching) is not { } run) break;
                var stopped = run.To;
                var (last, clock) = (run.From + Lead, Stopwatch.StartNew());
                using var film = new BlurayStream(disc, tracks, run.From - Lead)
                {
                    Cancel = ct,
                    GoOn = at =>
                    {
                        if (at >= run.To) return false;
                        var watching = disc.Watching;
                        if (!done.Contains(watching) && (watching < run.From || watching > at + Near) && at > run.From)
                        {
                            stopped = at;
                            return false;
                        }
                        if (disc.Playing)
                        {
                            Wait(Settle - disc.SinceWatching, ct);
                            if (at > last) Wait(TimeSpan.FromSeconds((at - last) / Pace) - clock.Elapsed, ct);
                        }
                        last = Math.Max(last, at);
                        clock.Restart();
                        return true;
                    },
                };
                while (film.ReadAtLeast(packet, packet.Length, throwOnEndOfStream: false) == packet.Length)
                    if (writers.TryGetValue((packet[1] & 0x1F) << 8 | packet[2], out var writer)) writer.Add(packet);
                foreach (var writer in writers.Values) writer.EndRun(stopped);
                done.Add(run.From, stopped);
            }
        }
        finally
        {
            foreach (var writer in writers.Values) writer.Dispose();
        }
    }

    private static void Wait(TimeSpan time, CancellationToken ct)
    {
        if (time > TimeSpan.Zero) ct.WaitHandle.WaitOne(time);
    }

    /// <summary>The stretches of the film read so far (seconds).</summary>
    public sealed class Ranges(double duration)
    {
        /// <summary>A gap shorter than this counts as read: times along the film are exact to a key picture.</summary>
        private const double Sliver = 0.05;

        private readonly List<(double From, double To)> _done = []; // in order, not touching

        public bool Contains(double at) => _done.Any(r => at >= r.From && at < r.To);

        /// <summary>The next stretch to read: the first unread one from <paramref name="near"/> on, else the film's first.</summary>
        public (double From, double To)? Next(double near)
        {
            near = Math.Clamp(near, 0, duration);
            return Unread(near) ?? (near > 0 ? Unread(0) : null);
        }

        private (double, double)? Unread(double from)
        {
            foreach (var (start, end) in _done)
            {
                if (start - from > Sliver) return (from, start);
                from = Math.Max(from, end);
            }
            return duration - from > Sliver ? (from, duration) : null;
        }

        public void Add(double from, double to)
        {
            _done.Add((from, Math.Max(to, from + Sliver)));
            _done.Sort();
            for (var i = _done.Count - 1; i > 0; i--)
            {
                if (_done[i].From > _done[i - 1].To + Sliver) continue;
                _done[i - 1] = (_done[i - 1].From, Math.Max(_done[i - 1].To, _done[i].To));
                _done.RemoveAt(i);
            }
        }
    }

    /// <summary>One track: its PES packets put together, each written as PGS segments with the "PG" header of a <c>.sup</c>.</summary>
    private sealed class Writer(FileStream file, double shift) : IDisposable
    {
        private readonly List<byte> _pes = [];
        private byte[]? _size; // the frame's width and height, from the first subtitle

        public void Add(ReadOnlySpan<byte> packet)
        {
            if ((packet[1] & 0x40) != 0) End();
            _pes.AddRange(packet[((packet[3] & 0x20) != 0 ? 5 + packet[4] : 4)..]);
            // Written as soon as its last piece is there, not when the next subtitle comes.
            if (_pes.Count >= 6 && (_pes[4] << 8 | _pes[5]) is > 0 and var length && _pes.Count >= 6 + length) End();
        }

        private void End()
        {
            var pes = CollectionsMarshal.AsSpan(_pes);
            if (pes.Length > 9 && BlurayStream.Pts(pes) is { } pts)
            {
                var length = pes[4] << 8 | pes[5];
                var body = pes[Math.Min(pes.Length, 9 + pes[8])..(length > 0 ? Math.Min(pes.Length, 6 + length) : pes.Length)];
                while (body.Length >= 3 && 3 + (body[1] << 8 | body[2]) is var segment && segment <= body.Length)
                {
                    if (body[0] == 0x16 && segment >= 7) _size ??= body[3..7].ToArray();
                    Segment(pts / (double)BlurayDisc.Clock - BlurayStream.Base, body[..segment]);
                    body = body[segment..];
                }
                file.Flush();
            }
            _pes.Clear();
        }

        /// <summary>
        /// Clears the screen where a run stops: the next one may be from another place, and a subtitle lasts until the next
        /// in the file.
        /// </summary>
        public void EndRun(double at)
        {
            End();
            if (_size is null) return;
            Segment(at, [0x16, 0, 11, .. _size, 0x10, 0, 0, 0, 0, 0, 0]);
            Segment(at, [0x80, 0, 0]);
            file.Flush();
        }

        private void Segment(double at, ReadOnlySpan<byte> segment)
        {
            Span<byte> head = stackalloc byte[10];
            head.Clear();
            (head[0], head[1]) = ((byte)'P', (byte)'G');
            BinaryPrimitives.WriteUInt32BigEndian(head[2..], (uint)Math.Max(0, Math.Round((at + shift) * BlurayDisc.Clock)));
            file.Write(head);
            file.Write(segment);
        }

        public void Dispose() => file.Dispose();
    }
}
