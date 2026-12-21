using StroopwafelCast.Core.LiveTv.Hls;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

public sealed class HlsSegmentsTests
{
    [Fact]
    public void Counts_the_segments_a_playlist_lists()
    {
        var folder = Directory.CreateTempSubdirectory("hls-segments").FullName;
        try
        {
            Assert.False(HlsFfmpeg.HasSegments(folder));
            var playlist = Path.Combine(folder, HlsFfmpeg.PlaylistName);
            File.WriteAllText(playlist, "#EXTM3U\n#EXTINF:2.0,\nab-0.ts\n");
            Assert.True(HlsFfmpeg.HasSegments(folder));
            Assert.False(HlsFfmpeg.HasSegments(folder, 2));
            File.AppendAllText(playlist, "#EXTINF:2.0,\nab-1.ts\n");
            Assert.True(HlsFfmpeg.HasSegments(folder, 2));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
