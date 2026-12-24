using System.Runtime.InteropServices;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// libfaad2 (Ubuntu's <c>libfaad2</c>), for the AAC of DAB+: its frames are 960 samples long, and FFmpeg (8.1) loses the high tones
/// (SBR) of those.
/// </summary>
internal static unsafe partial class LibFaad
{
    private const string Lib = "libfaad.so.2";

    private static readonly Lazy<bool> Found = new(() =>
    {
        try
        {
            _ = GetCapabilities();
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    });

    public static bool Available => Found.Value;

    /// <summary>What a decoded frame was like (<c>NeAACDecFrameInfo</c>; C's <c>unsigned long</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FrameInfo
    {
        public CULong BytesConsumed;
        public CULong Samples; // of all channels together
        public byte Channels;
        public byte Error;
        public CULong SampleRate;
        public byte Sbr, ObjectType, HeaderType, Front, Side, Back, Lfe;
        public fixed byte Positions[64];
        public byte ParametricStereo;
        private fixed byte _more[64]; // room for what a newer version adds
    }

    [LibraryImport(Lib, EntryPoint = "NeAACDecGetCapabilities")]
    public static partial CULong GetCapabilities();

    [LibraryImport(Lib, EntryPoint = "NeAACDecOpen")]
    public static partial nint Open();

    [LibraryImport(Lib, EntryPoint = "NeAACDecClose")]
    public static partial void Close(nint decoder);

    /// <summary>Starts with an AudioSpecificConfig; negative when it can't.</summary>
    [LibraryImport(Lib, EntryPoint = "NeAACDecInit2")]
    public static partial sbyte Init2(nint decoder, byte* config, CULong length, out CULong sampleRate, out byte channels);

    /// <summary>A frame's 16-bit samples, valid until the next call; null when it can't be decoded.</summary>
    [LibraryImport(Lib, EntryPoint = "NeAACDecDecode")]
    public static partial short* Decode(nint decoder, out FrameInfo info, byte* buffer, CULong length);
}
