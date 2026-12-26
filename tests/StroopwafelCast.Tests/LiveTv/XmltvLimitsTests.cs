using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Tests.LiveTv;

/// <summary>Guides made to fill the memory are refused with a reason; what a normal guide says stays the same.</summary>
public sealed class XmltvLimitsTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly HashSet<string> Wanted = ["wafel.test"];
    private static readonly XmltvReader.Limits Small = new(Unpacked: 3L << 30, Entry: 1 << 20, Channels: 100, Kept: 100_000);

    private static Stream Guide(string body) => new MemoryStream(Encoding.UTF8.GetBytes($"<tv>{body}</tv>"));

    private static string Programme(DateTime start, DateTime? stop, string title, string rest = "") =>
        $"<programme channel=\"wafel.test\" start=\"{start:yyyyMMddHHmmss} +0000\"{(stop is { } s ? $" stop=\"{s:yyyyMMddHHmmss} +0000\"" : "")}><title>{title}</title>{rest}</programme>";

    /// <summary>A guide with one long run of letters in it, unpacked as it's read: nothing holds it whole.</summary>
    private static MemoryStream Packed(string before, long letters)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(before));
            var run = new byte[1 << 20];
            Array.Fill(run, (byte)'w');
            for (var left = letters; left > 0; left -= run.Length) gzip.Write(run);
        }
        output.Position = 0;
        return output;
    }

    [Theory]
    [InlineData("<tv><channel id=\"wafel.test\"><display-name>")]
    [InlineData("<tv><channel id=\"")]
    [InlineData("<tv><url>")]
    [InlineData("<tv><!-- ")]
    [InlineData("<tv><")]
    public void An_entry_that_never_ends_is_refused(string before)
    {
        using var packed = Packed(before, 64L << 20);
        var earlier = GC.GetAllocatedBytesForCurrentThread();

        var error = Assert.Throws<XmltvException>(() => XmltvReader.ReadChannels(XmltvReader.Decompress(packed)));

        Assert.Equal("The guide has an entry larger than 4 MB.", error.Message);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - earlier < 64L << 20);
    }

    [Fact]
    public void Too_many_channels_or_programmes_are_refused()
    {
        var channels = string.Concat(Enumerable.Range(0, 101).Select(i => $"<channel id=\"{i}\"/>"));
        var programmes = string.Concat(Enumerable.Range(0, 200).Select(i => Programme(Now.AddMinutes(i), Now.AddMinutes(i + 1), "Wafels", $"<desc>{new string('w', 500)}</desc>")));

        Assert.Contains("more than 100 channels", Assert.Throws<XmltvException>(() => XmltvReader.ReadChannels(Guide(channels), limits: Small)).Message);
        Assert.Contains("more programmes", Assert.Throws<XmltvException>(
            () => XmltvReader.ReadProgrammes(Guide(programmes), Wanted, Now, Now.AddDays(1), limits: Small)).Message);
    }

    [Fact]
    public void Programmes_of_other_days_cost_little_and_still_end_the_one_before()
    {
        var long_ = $"<desc>{new string('w', 4000)}</desc>";
        var past = string.Concat(Enumerable.Range(1, 100).Select(i => Programme(Now.AddDays(-10).AddMinutes(i), Now.AddDays(-10).AddMinutes(i + 1), "Gisteren", long_)));

        var kept = XmltvReader.ReadProgrammes(
            Guide(past + Programme(Now, Now.AddHours(1), "Wafels bakken") + Programme(Now.AddHours(1), null, "Stroop koken") + Programme(Now.AddHours(30), null, "Morgen", long_)),
            Wanted, Now, Now.AddDays(1), limits: Small);

        Assert.Equal(["Wafels bakken", "Stroop koken"], kept.Select(p => p.Title));
        Assert.Equal(Now.AddHours(30), kept[1].End);
    }

    [Fact]
    public void An_episode_number_made_to_be_slow_is_not()
    {
        var clock = Stopwatch.StartNew();
        var slow = $"<episode-num system=\"onscreen\">S1{new string(' ', 900_000)}x</episode-num>";

        var kept = XmltvReader.ReadProgrammes(Guide(Programme(Now, Now.AddHours(1), "Wafels", slow)
            + Programme(Now.AddHours(1), Now.AddHours(2), "Stroop", "<episode-num>S2 E10</episode-num>")), Wanted, Now, Now.AddDays(1), limits: Small);

        Assert.Equal([(null, null), (2, 10)], kept.Select(p => (p.Season, p.Episode)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [Fact]
    public void Reading_stops_when_it_is_cancelled()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => XmltvReader.ReadChannels(Guide("<channel id=\"a\"/>"), ct: stop.Token));
    }

    [Fact]
    public void A_playlist_that_names_millions_of_channels_is_refused() =>
        Assert.Contains("more than", Assert.Throws<LiveTvException>(
            () => M3uParser.Parse(new StringReader(string.Concat(Enumerable.Repeat("a\n", M3uParser.MaxEntries + 1))))).Message);
}
