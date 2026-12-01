using System.Buffers;
using System.Text;
using StroopwafelCast.Core.LiveTv.Tuners.Si;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// The sound of a station's HLS segment as plain AAC (ADTS frames), so segment after segment is one endless stream, the
/// way an Icecast server sends one: some players only play that (Amperfy's AudioStreaming has no HLS). Our segments
/// are MPEG-TS with one AAC stream, which the TS muxer carries as ADTS already: the PES payloads are the frames, so
/// nothing is converted again.
/// </summary>
public static class AdtsFromTs
{
    /// <summary>The payloads of the first audio stream's PES packets (stream ids 0xC0–0xDF), in order; other packets are left out.</summary>
    public static byte[] Extract(ReadOnlySpan<byte> ts)
    {
        var output = new ArrayBufferWriter<byte>(Math.Max(1, ts.Length));
        var pid = -1;
        var at = 0;
        while (at + TsPacket.Size <= ts.Length)
        {
            if (ts[at] != TsPacket.Sync)
            {
                at++;
                continue;
            }
            var packet = ts.Slice(at, TsPacket.Size);
            at += TsPacket.Size;
            if (TsPacket.TransportError(packet)) continue;
            var payload = TsPacket.Payload(packet);
            if (payload.IsEmpty) continue;
            var id = TsPacket.Pid(packet);
            if (TsPacket.PayloadUnitStart(packet))
            {
                // A PES packet starts: 00 00 01, its stream id, length (2), flags (2), the header's length, the header.
                if (payload.Length < 9 || payload[0] != 0 || payload[1] != 0 || payload[2] != 1 || payload[3] is < 0xC0 or > 0xDF) continue;
                if (pid >= 0 && id != pid) continue;
                pid = id;
                var start = 9 + payload[8];
                if (start < payload.Length) output.Write(payload[start..]);
            }
            else if (id == pid)
            {
                output.Write(payload);
            }
        }
        return output.WrittenSpan.ToArray();
    }
}

/// <summary>
/// SHOUTcast's in-band titles, for a player that asks (<c>Icy-MetaData: 1</c>): after every <see cref="Interval"/>
/// bytes of sound, a block: one byte for its length in 16s, then <c>StreamTitle='…';</c> padded with zeros. The title
/// goes in the first block and whenever it changes; the other blocks are empty (a single zero).
/// </summary>
public sealed class IcyMetadata(int interval)
{
    /// <summary>The longest block: 255 × 16 bytes.</summary>
    private const int MaxBlock = 255 * 16;

    private int _untilBlock = interval;
    private string? _sent;

    public int Interval { get; } = interval;

    /// <summary>Sound, with the blocks that fall inside it, for <paramref name="title"/> as what's playing.</summary>
    public void Write(ReadOnlySpan<byte> audio, string? title, IBufferWriter<byte> output)
    {
        while (!audio.IsEmpty)
        {
            var n = Math.Min(_untilBlock, audio.Length);
            output.Write(audio[..n]);
            audio = audio[n..];
            _untilBlock -= n;
            if (_untilBlock > 0) return;
            _untilBlock = Interval;
            if (title is not null && title != _sent)
            {
                output.Write(Block(title));
                _sent = title;
            }
            else
            {
                output.Write([(byte)0]);
            }
        }
    }

    /// <summary>
    /// A title's block. There's no escaping: a quote would end the title early in some players (Amperfy drops them
    /// all), so it becomes a typographic apostrophe; too long a title is cut (at a whole character).
    /// </summary>
    public static byte[] Block(string title)
    {
        var text = title.Replace('\'', '’');
        var bytes = Encoding.UTF8.GetBytes($"StreamTitle='{text}';");
        while (bytes.Length > MaxBlock && text.Length > 0)
        {
            text = text[..^Math.Min(text.Length, 1 + (bytes.Length - MaxBlock) / 4)];
            if (text.Length > 0 && char.IsHighSurrogate(text[^1])) text = text[..^1];
            bytes = Encoding.UTF8.GetBytes($"StreamTitle='{text}';");
        }
        var length = (bytes.Length + 15) / 16;
        var block = new byte[1 + length * 16];
        block[0] = (byte)length;
        bytes.CopyTo(block, 1);
        return block;
    }
}
