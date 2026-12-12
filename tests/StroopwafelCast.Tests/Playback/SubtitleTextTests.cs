using System.Text;
using StroopwafelCast.Core.Playback;

namespace StroopwafelCast.Tests.Playback;

public sealed class SubtitleTextTests
{
    static SubtitleTextTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void Encodings_are_told_apart()
    {
        Assert.Equal("Café", SubtitleText.Decode(Encoding.UTF8.GetBytes("Café"), null));
        Assert.Equal("Café", SubtitleText.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("Café")], null));
        Assert.Equal("Café", SubtitleText.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Café")], null));
        Assert.Equal("Café", SubtitleText.Decode(Encoding.GetEncoding(1252).GetBytes("Café"), "eng"));
        Assert.Equal("Привет", SubtitleText.Decode(Encoding.GetEncoding(1251).GetBytes("Привет"), "rus"));
        Assert.Equal("Καλημέρα", SubtitleText.Decode(Encoding.GetEncoding(1253).GetBytes("Καλημέρα"), "ell"));
    }

    [Fact]
    public void SubRip_becomes_WebVTT()
    {
        const string srt = "﻿1\r\n00:00:01,500 --> 00:00:03,000\r\n<i>Hello</i> <font color=\"red\">there</font>\r\n{\\an8}Up top & more\r\n\r\n\r\n2\r\n00:01:02.003 --> 00:01:04,000\r\nSecond\r\n3\r\n01:00:00,000 --> 01:00:01,000\r\nThird 1 < 2\r\n";
        Assert.Equal(
            "WEBVTT\n\n00:00:01.500 --> 00:00:03.000\n<i>Hello</i> there\nUp top &amp; more\n\n" +
            "00:01:02.003 --> 00:01:04.000\nSecond\n\n" +
            "01:00:00.000 --> 01:00:01.000\nThird 1 &lt; 2\n\n",
            SubtitleText.SrtToVtt(srt));
    }
}
