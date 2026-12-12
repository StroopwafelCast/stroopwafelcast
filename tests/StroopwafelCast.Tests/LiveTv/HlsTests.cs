using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Tests.LiveTv;

public sealed class HlsTests
{
    private static string Proxy(Uri uri) => "P[" + uri.AbsoluteUri + "]";

    [Fact]
    public void Rewrites_every_uri_against_the_final_url()
    {
        var master = """
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-INDEPENDENT-SEGMENTS
            #EXT-X-CONTENT-STEERING:SERVER-URI="https://steer.test/s.json"
            #EXT-X-SESSION-KEY:METHOD=AES-128,URI="key.bin"
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="audio",NAME="Original Audio",DEFAULT=YES,URI="Stream(06)/prog_index.m3u8?sourcetimestamps=1&returnType=hls"
            #EXT-X-STREAM-INF:BANDWIDTH=312093,RESOLUTION=1280x720,AUDIO="audio"
            Stream(01)/prog_index.m3u8?sourcetimestamps=1&returnType=hls
            #EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=19505,URI="Stream(01)/prog_index.m3u8?keyframes=1"
            ../../../../manifest/abc/0.m3u8
            /root/1.m3u8
            https://other.test/2.m3u8

            """;
        var final = new Uri("https://cdn.test/v1/master/a/b/c/index.m3u8"); // after a redirect
        var rewritten = HlsRewriter.Rewrite(master, final, Proxy);

        Assert.DoesNotContain("CONTENT-STEERING", rewritten);
        Assert.Contains("URI=\"P[https://cdn.test/v1/master/a/b/c/key.bin]\"", rewritten);
        Assert.Contains("URI=\"P[https://cdn.test/v1/master/a/b/c/Stream(06)/prog_index.m3u8?sourcetimestamps=1&returnType=hls]\"", rewritten);
        Assert.Contains("\nP[https://cdn.test/v1/master/a/b/c/Stream(01)/prog_index.m3u8?sourcetimestamps=1&returnType=hls]\n", rewritten);
        Assert.Contains("URI=\"P[https://cdn.test/v1/master/a/b/c/Stream(01)/prog_index.m3u8?keyframes=1]\"", rewritten);
        Assert.Contains("\nP[https://cdn.test/v1/manifest/abc/0.m3u8]\n", rewritten); // like SBS6: four levels up from the master
        Assert.Contains("\nP[https://cdn.test/root/1.m3u8]\n", rewritten);
        Assert.Contains("\nP[https://other.test/2.m3u8]\n", rewritten);
        Assert.Contains("RESOLUTION=1280x720,AUDIO=\"audio\"", rewritten); // other attributes untouched
        Assert.EndsWith("\n", rewritten);
    }

    [Fact]
    public void Media_playlist_uris_map_and_other_schemes_stay()
    {
        var media = "#EXTM3U\r\n#EXT-X-TARGETDURATION:2\r\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"skd://key-id\",KEYFORMAT=\"com.apple.streamingkeydelivery\"\r\n"
                    + "#EXT-X-MAP:URI=\"init.mp4\"\r\n#EXTINF:2.000,\r\nseg-1.ts\r\n#EXT-X-PART:DURATION=0.5,URI=\"part-2.0.mp4\"\r\n"
                    + "#EXT-X-PRELOAD-HINT:TYPE=PART,URI=\"part-2.1.mp4\"\r\n#EXT-X-RENDITION-REPORT:URI=\"../low/index.m3u8\",LAST-MSN=2\r\n"
                    + "#EXTINF:2.000,\r\nhttps://siloh.test/mp4/v1/c(ts)/p(9cb%2F6ae8%2F720p)/seg.ts?m=1\r\n";
        var rewritten = HlsRewriter.Rewrite(media, new Uri("http://h.test/live/hi/index.m3u8"), Proxy);
        Assert.Contains("URI=\"skd://key-id\"", rewritten);
        Assert.Contains("URI=\"P[http://h.test/live/hi/init.mp4]\"", rewritten);
        Assert.Contains("P[http://h.test/live/hi/seg-1.ts]", rewritten);
        Assert.Contains("URI=\"P[http://h.test/live/hi/part-2.0.mp4]\"", rewritten);
        Assert.Contains("URI=\"P[http://h.test/live/hi/part-2.1.mp4]\"", rewritten);
        Assert.Contains("URI=\"P[http://h.test/live/low/index.m3u8]\"", rewritten);
        Assert.Contains("P[https://siloh.test/mp4/v1/c(ts)/p(9cb%2F6ae8%2F720p)/seg.ts?m=1]", rewritten); // %2F survives
    }

    [Fact]
    public void Inspect_tells_masters_media_playlists_vod_and_non_playlists()
    {
        Assert.Equal(new HlsInfo(true, true, false, 0), HlsPlaylist.Inspect("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nlow.m3u8\n"));
        var vod = HlsPlaylist.Inspect("﻿#EXTM3U\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:2.000\na.mp4\n#EXTINF:2.000,\nb.mp4\n#EXTINF:0.080\nc.mp4\n#EXT-X-ENDLIST\n");
        Assert.True(vod is { IsPlaylist: true, IsMaster: false, HasEndList: true });
        Assert.Equal(4.08, vod.Duration, 3);
        Assert.False(HlsPlaylist.Inspect("<html>nope</html>").IsPlaylist);
        Assert.True(HlsPlaylist.LooksLikePlaylist("\r\n#EXTM3U\n"u8));
        Assert.False(HlsPlaylist.LooksLikePlaylist([0x47, 0x40, 0x00, 0x10])); // an MPEG-TS packet
    }

    [Fact]
    public void A_master_keeps_its_best_common_variant_up_to_1080p_with_its_renditions()
    {
        var master = """
            #EXTM3U
            #EXT-X-INDEPENDENT-SEGMENTS
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aac",NAME="Nederlands",DEFAULT=YES,URI="audio/nl.m3u8"
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aac",NAME="English",URI="audio/en.m3u8"
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="ac3",NAME="Dolby",URI="audio/ac3.m3u8"
            #EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subs",NAME="NL",URI="subs/nl.m3u8"
            #EXT-X-STREAM-INF:BANDWIDTH=1200000,RESOLUTION=1280x720,CODECS="avc1.4d401f,mp4a.40.2",AUDIO="aac",SUBTITLES="subs"
            720p.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=5000000,RESOLUTION=1920x1080,CODECS="avc1.640028,mp4a.40.2",AUDIO="aac",SUBTITLES="subs"
            1080p.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=6000000,RESOLUTION=1920x1080,CODECS="avc1.640028,ac-3",AUDIO="ac3"
            1080p-ac3.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=9000000,RESOLUTION=1920x1080,CODECS="hvc1.2.4.L123.B0,mp4a.40.2",AUDIO="aac"
            1080p-hevc.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=16000000,RESOLUTION=3840x2160,CODECS="avc1.640033,mp4a.40.2",AUDIO="aac"
            2160p.m3u8
            #EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=90000,URI="iframes.m3u8"

            """;
        var pinned = HlsPlaylist.PinBestVariant(master);

        var uris = pinned.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.Equal(["1080p.m3u8"], uris);
        Assert.Single(pinned.Split('\n'), l => l.StartsWith("#EXT-X-STREAM-INF"));
        Assert.Contains("audio/nl.m3u8", pinned);
        Assert.Contains("audio/en.m3u8", pinned); // other languages stay: a viewer may pick one
        Assert.Contains("subs/nl.m3u8", pinned);
        Assert.DoesNotContain("ac3.m3u8", pinned);
        Assert.DoesNotContain("I-FRAME", pinned);
        Assert.StartsWith("#EXTM3U\n#EXT-X-INDEPENDENT-SEGMENTS\n", pinned);
    }

    [Fact]
    public void Without_common_codecs_or_resolutions_the_highest_bandwidth_wins_and_media_playlists_stay()
    {
        var hevc = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2000,CODECS=\"hvc1.1\"\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=8000,CODECS=\"hvc1.1\"\nhigh.m3u8\n";
        Assert.Equal("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=8000,CODECS=\"hvc1.1\"\nhigh.m3u8\n", HlsPlaylist.PinBestVariant(hevc));
        var plain = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\na.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=3\nb.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=2\nc.m3u8\n";
        Assert.EndsWith("BANDWIDTH=3\nb.m3u8\n", HlsPlaylist.PinBestVariant(plain));
        var media = "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\na.ts\n";
        Assert.Equal(media, HlsPlaylist.PinBestVariant(media));
        Assert.Equal(6, HlsPlaylist.TargetDuration(media));
        Assert.Null(HlsPlaylist.TargetDuration(plain));
    }

    [Fact]
    public void Low_latency_tags_are_dropped()
    {
        var ll = "#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXT-X-SERVER-CONTROL:CAN-BLOCK-RELOAD=YES,PART-HOLD-BACK=1.0\n#EXT-X-PART-INF:PART-TARGET=0.33\n"
            + "#EXTINF:4,\na.ts\n#EXT-X-PART:DURATION=0.33,URI=\"a.0.ts\"\n#EXT-X-PRELOAD-HINT:TYPE=PART,URI=\"a.1.ts\"\n#EXT-X-RENDITION-REPORT:URI=\"../2/x.m3u8\"\n";
        Assert.Equal("#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\na.ts\n", HlsPlaylist.WithoutLowLatency(ll));
        var normal = "#EXTM3U\n#EXTINF:4,\na.ts\n";
        Assert.Same(normal, HlsPlaylist.WithoutLowLatency(normal));
    }

    [Fact]
    public void Ad_breaks_are_pluto_filler_and_cue_out_spans_dated_from_the_playlist()
    {
        // A free ad-supported channel as a playlist site hands it out: one date at the top, then content, a pod of its own ad bumper, content again.
        const string pluto = """
            #EXTM3U
            #EXT-X-VERSION:5
            #EXT-X-TARGETDURATION:5
            #EXT-X-MEDIA-SEQUENCE:1837
            #EXT-X-PROGRAM-DATE-TIME:2026-11-08T22:20:30.000Z
            #EXTINF:4.5,
            https://stream.test/live/v1/prd/channel-a/ts_aes/20260929_095051/video/240p-300000/161475875100000.ts
            #EXTINF:4.5,
            https://stream.test/live/v1/prd/channel-a/ts_aes/20260929_095051/video/240p-300000/161475875550000.ts
            #EXT-X-DISCONTINUITY
            #EXTINF:5,
            https://filler.test/443_pluto_tv_oando/clip/58e5371aad8e9c364d55f5d3_ptv-7424adbumperanimationdotsinverted30_30fps/1080pDRM/x/0.ts
            #EXTINF:5,
            https://filler.test/443_pluto_tv_oando/clip/58e5371aad8e9c364d55f5d3_ptv-7424adbumperanimationdotsinverted30_30fps/1080pDRM/x/1.ts
            #EXT-X-DISCONTINUITY
            #EXTINF:4.5,
            https://stream.test/live/v1/prd/channel-a/ts_aes/20260929_095051/video/240p-300000/161475876000000.ts
            """;
        var start = new DateTime(2026, 11, 8, 22, 20, 39, DateTimeKind.Utc);
        Assert.Equal([new AdBreak(start, start.AddSeconds(10))], HlsPlaylist.AdBreaks(pluto));

        const string cue = """
            #EXTM3U
            #EXT-X-PROGRAM-DATE-TIME:2026-11-08T20:00:00Z
            #EXTINF:2,
            a.ts
            #EXT-X-CUE-OUT:DURATION=4
            #EXTINF:2,
            b.ts
            #EXT-X-CUE-OUT-CONT:ElapsedTime=2,Duration=4
            #EXTINF:2,
            c.ts
            #EXT-X-CUE-IN
            #EXTINF:2,
            d.ts
            """;
        var at = new DateTime(2026, 11, 8, 20, 0, 2, DateTimeKind.Utc);
        Assert.Equal([new AdBreak(at, at.AddSeconds(4))], HlsPlaylist.AdBreaks(cue));

        // Without a date nothing can be placed.
        Assert.Empty(HlsPlaylist.AdBreaks(pluto.Replace("#EXT-X-PROGRAM-DATE-TIME:2026-11-08T22:20:30.000Z\n", "")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)] // a stream that starts mid-packet
    public void Raw_mpeg_ts_is_told_by_its_sync_bytes_from_any_offset(int offset)
    {
        var bytes = new byte[offset + 188 * 3];
        for (var i = offset; i < bytes.Length; i += 188) bytes[i] = 0x47;
        Assert.True(MpegTs.LooksLikeTs(bytes));
        Assert.False(MpegTs.LooksLikeTs(bytes.AsSpan(0, 100))); // too little to tell
        Assert.False(MpegTs.LooksLikeTs("#EXTM3U\n#EXTINF:2,\na.ts\n"u8));
        Assert.False(MpegTs.LooksLikeTs(new byte[600]));
        Assert.True(MpegTs.IsTsType("video/MP2T"));
    }

    [Fact]
    public void A_master_needs_converting_only_when_every_variant_names_a_codec_browsers_cant_decode()
    {
        const string hevc = "#EXT-X-STREAM-INF:BANDWIDTH=6000000,RESOLUTION=1920x1080,CODECS=\"hvc1.2.4.L123.B0,mp4a.40.2\"\nhevc.m3u8\n";
        const string ac3 = "#EXT-X-STREAM-INF:BANDWIDTH=4000000,RESOLUTION=1280x720,CODECS=\"avc1.64001f,ac-3\"\nac3.m3u8\n";
        const string avc = "#EXT-X-STREAM-INF:BANDWIDTH=2000000,RESOLUTION=1280x720,CODECS=\"avc1.64001f,mp4a.40.2\"\navc.m3u8\n";
        const string bare = "#EXT-X-STREAM-INF:BANDWIDTH=2000000\nbare.m3u8\n";
        Assert.True(HlsPlaylist.NeedsConversion("#EXTM3U\n" + hevc + ac3));
        Assert.False(HlsPlaylist.NeedsConversion("#EXTM3U\n" + hevc + avc)); // the H.264 one is pinned instead
        Assert.False(HlsPlaylist.NeedsConversion("#EXTM3U\n" + hevc + bare)); // no CODECS: taken as playable
        Assert.False(HlsPlaylist.NeedsConversion("#EXTM3U\n#EXTINF:2,\na.ts\n")); // a media playlist
    }

    [Fact]
    public void A_conversion_reads_the_best_variant_up_to_1080p_whatever_its_codecs_with_its_own_audio_rendition()
    {
        var master = """
            #EXTM3U
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud",NAME="English",DEFAULT=NO,URI="audio/en.m3u8"
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud",NAME="Nederlands",DEFAULT=YES,URI="audio/nl.m3u8"
            #EXT-X-STREAM-INF:BANDWIDTH=20000000,RESOLUTION=3840x2160,CODECS="hvc1.2.4.L153.B0,ec-3",AUDIO="aud"
            uhd/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=8000000,RESOLUTION=1920x1080,CODECS="hvc1.2.4.L123.B0,ec-3",AUDIO="aud"
            fhd/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3000000,RESOLUTION=1280x720,CODECS="hvc1.2.4.L93.B0,ec-3",AUDIO="aud"
            hd/index.m3u8
            """;
        var (variant, audio) = HlsPlaylist.BestVariantUris(master, new Uri("https://cdn.test/live/master.m3u8"))!.Value;
        Assert.Equal("https://cdn.test/live/fhd/index.m3u8", variant.AbsoluteUri);
        Assert.Equal("https://cdn.test/live/audio/nl.m3u8", audio?.AbsoluteUri);
        Assert.Null(HlsPlaylist.BestVariantUris("#EXTM3U\n#EXTINF:2,\na.ts\n", new Uri("https://cdn.test/a.m3u8")));
    }
}
