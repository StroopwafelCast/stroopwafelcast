using System.Threading.Channels;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// Where a station's sound comes from while it streams: an internet stream, FM from our demodulator (PCM), or DAB+ from
/// welle-cli. ffmpeg either reads <see cref="Data"/> on stdin (with <see cref="InputArgs"/> describing it) or opens the
/// input itself. Disposing it lets go of the tuner (or the connection).
/// </summary>
public interface IRadioInput : IAsyncDisposable
{
    /// <summary>ffmpeg's input arguments, ending with <c>-i …</c>.</summary>
    IReadOnlyList<string> InputArgs { get; }

    /// <summary>Bytes for ffmpeg's stdin; null when ffmpeg opens the input itself.</summary>
    ChannelReader<byte[]>? Data { get; }

    /// <summary>For logs and the admin: "MP3 · stream.example", "FM 98.9 MHz", "DAB+ 11C".</summary>
    string Summary { get; }

    /// <summary>Cancelled when the input ended (the connection dropped, the tuner went); <see cref="EndReason"/> says why.</summary>
    CancellationToken Ended { get; }

    string? EndReason { get; }
}

/// <summary>A station that can't play now, with the reason to show.</summary>
public sealed class StationUnavailableException(string message) : Exception(message);

/// <summary>Every radio tuner that could play the station is busy with other stations.</summary>
public sealed class RadioTunerBusyException(string message, string deviceKey) : Exception(message)
{
    public string DeviceKey { get; } = deviceKey;
}
