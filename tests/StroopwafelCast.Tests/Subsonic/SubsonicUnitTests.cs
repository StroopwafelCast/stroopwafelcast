using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using StroopwafelCast.Api.Subsonic;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Music;
using Microsoft.Extensions.Primitives;

namespace StroopwafelCast.Tests.Subsonic;

public sealed class SubsonicUnitTests
{
    private static readonly XNamespace Ns = "http://subsonic.org/restapi";

    private static SubsonicNode Album() =>
        new SubsonicNode("album").Attr("id", "a1").Attr("name", "Lanternfield & more").Attr("songCount", 2).Attr("isDir", true).Attr("starred", null)
            .Text("biography", "A <b>band</b>")
            .List("song", [new SubsonicNode("song").Attr("id", "s1")])
            .List("genres", [])
            .Values("releaseTypes", ["Album"]);

    private static JsonElement Json(SubsonicNode node)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer)) node.WriteJsonBody(json);
        return JsonDocument.Parse(buffer.ToArray()).RootElement.Clone();
    }

    [Fact]
    public void Xml_has_attributes_elements_and_text_children_in_the_subsonic_namespace()
    {
        var doc = XDocument.Parse(SubsonicResult.Ok(Album()).Xml());
        var root = doc.Root!;
        Assert.Equal(Ns + "subsonic-response", root.Name);
        Assert.Equal(("ok", "1.16.1", "stroopwafelcast", "true"),
            (root.Attribute("status")?.Value, root.Attribute("version")?.Value, root.Attribute("type")?.Value, root.Attribute("openSubsonic")?.Value));
        var album = root.Element(Ns + "album")!;
        Assert.Equal(("a1", "Lanternfield & more", "2", "true"),
            (album.Attribute("id")?.Value, album.Attribute("name")?.Value, album.Attribute("songCount")?.Value, album.Attribute("isDir")?.Value));
        Assert.Null(album.Attribute("starred")); // nulls are left out
        Assert.Equal("A <b>band</b>", album.Element(Ns + "biography")?.Value);
        Assert.Equal("s1", album.Element(Ns + "song")?.Attribute("id")?.Value);
        Assert.Equal("Album", album.Element(Ns + "releaseTypes")?.Value);
    }

    [Fact]
    public void Json_has_typed_values_and_lists_as_arrays_even_with_one_or_none()
    {
        var album = Json(Album());
        Assert.Equal("Lanternfield & more", album.GetProperty("name").GetString());
        Assert.Equal(2, album.GetProperty("songCount").GetInt32());
        Assert.True(album.GetProperty("isDir").GetBoolean());
        Assert.False(album.TryGetProperty("starred", out _));
        Assert.Equal(JsonValueKind.Array, album.GetProperty("song").ValueKind);
        Assert.Equal("s1", album.GetProperty("song")[0].GetProperty("id").GetString());
        Assert.Equal(0, album.GetProperty("genres").GetArrayLength());
        Assert.Equal("Album", album.GetProperty("releaseTypes")[0].GetString());
        Assert.Equal("A <b>band</b>", album.GetProperty("biography").GetString());

        var genre = Json(new SubsonicNode("genre").Attr("songCount", 3).Value("Rock"));
        Assert.Equal(("Rock", 3), (genre.GetProperty("value").GetString(), genre.GetProperty("songCount").GetInt32()));
        Assert.Equal("2026-11-24T10:20:30.000Z", SubsonicNode.Format(new DateTime(2026, 11, 24, 10, 20, 30, DateTimeKind.Utc)));
    }

    [Fact]
    public void An_error_says_failed_with_its_code()
    {
        var root = XDocument.Parse(SubsonicResult.Error(40, "Wrong username or password.").Xml()).Root!;
        Assert.Equal("failed", root.Attribute("status")?.Value);
        Assert.Equal(("40", "Wrong username or password."),
            (root.Element(Ns + "error")?.Attribute("code")?.Value, root.Element(Ns + "error")?.Attribute("message")?.Value));
    }

    [Fact]
    public void Parameters_keep_repeats_and_read_numbers_booleans_and_ids()
    {
        var id = Guid.NewGuid();
        var p = new SubsonicParams([
            new("id", new StringValues([id.ToString(), "nonsense", Guid.Empty.ToString()])),
            new("size", "20"), new("submission", "false"), new("u", "alice"),
        ]);
        Assert.Equal([id, Guid.Empty], p.Ids("id"));
        Assert.Equal(3, p.All("id").Count);
        Assert.Equal(20, p.Int("size"));
        Assert.False(p.Bool("submission"));
        Assert.Null(p.Get("p"));
    }

    [Fact]
    public void Passwords_come_plain_or_as_hex_and_tokens_are_md5_of_password_and_salt()
    {
        Assert.Equal("sesame", SubsonicAuth.Decode("enc:736573616d65"));
        Assert.Equal("sesame", SubsonicAuth.Decode("sesame"));
        // The Subsonic documentation's own example.
        Assert.Equal("26719a1196d2a940705a59634eb18eab", SubsonicAuth.Md5Hex("sesame" + "c19b2d"));

        var password = AppPasswords.New();
        Assert.Matches("^([a-hjkmnp-z2-9]{4}-){5}[a-hjkmnp-z2-9]{4}$", password);
        Assert.NotEqual(password, AppPasswords.New());
    }

    [Theory]
    [InlineData("mp3", "mp3", 320_000, null, 128, "mp3", 128)] // lower than the file: the same format, smaller
    [InlineData("flac", "flac", 900_000, null, 192, "aac", 192)]
    [InlineData("flac", "flac", 900_000, "mp3", 0, "mp3", 256)]
    [InlineData("wma", "wmav2", 192_000, null, 0, "aac", 256)] // phones don't play it
    [InlineData("mp3", "mp3", 256_000, null, 320, null, 0)] // asked for more than it has: the file
    [InlineData("mp3", "mp3", 320_000, null, 100, "mp3", 96)] // down to a bitrate conversions are made at
    [InlineData("flac", "flac", 900_000, "raw", 128, null, 0)]
    [InlineData("m4a", "aac", 256_000, "aac", 0, null, 0)]
    public void A_stream_is_the_file_unless_asked_for_less_or_another_format(string container, string codec, long bitrate, string? format, int max,
        string? expectedFormat, int expectedKbps)
    {
        var target = SubsonicMedia.Target(container, codec, bitrate, format, max);
        Assert.Equal(expectedFormat, target?.Format);
        if (target is not null) Assert.Equal(expectedKbps, target.Kbps);
    }

    [Fact]
    public void Conversions_keep_the_old_name_for_aac_256_and_name_the_others()
    {
        var id = Guid.Parse("01a1b6a2-d4e3-7292-88f5-b00732fe3a28");
        var time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var stem = AudioConversions.Stem(id, 1234, time);
        Assert.Equal(stem + ".m4a", AudioConversions.Name(id, 1234, time));
        Assert.Equal(stem + ".m4a", AudioConversions.Name(id, 1234, time, AudioTarget.Default));
        Assert.Equal(stem + "-mp3128.mp3", AudioConversions.Name(id, 1234, time, new AudioTarget("mp3", 128)));
        Assert.Equal(stem, AudioConversions.StemOf(stem + "-aac96.m4a"));
        Assert.Equal(stem, AudioConversions.StemOf(stem + ".m4a"));
        Assert.Contains("libmp3lame", AudioConversions.Arguments("in.flac", "out.mp3", new AudioTarget("mp3", 128)));
        Assert.Contains("128k", AudioConversions.Arguments("in.flac", "out.mp3", new AudioTarget("mp3", 128)));
        Assert.Equal(64, AudioTarget.Round(10));
    }

    [Fact]
    public void Artists_are_indexed_by_their_first_letter_without_accents()
    {
        Assert.Equal("U", SubsonicBrowse.IndexOf("umko"));
        Assert.Equal("E", SubsonicBrowse.IndexOf("Ëwvu"));
        Assert.Equal("#", SubsonicBrowse.IndexOf("50 Cent"));
        Assert.Equal("#", SubsonicBrowse.IndexOf(""));
        var library = Guid.NewGuid();
        Assert.Equal(SubsonicMapping.FolderId(library), SubsonicMapping.FolderId(library));
        Assert.True(SubsonicMapping.FolderId(library) >= 0);
    }

    [Fact]
    public void Radio_links_carry_who_and_which_station_and_tell_a_renewed_password()
    {
        var links = new SubsonicRadioLinks(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        var link = new SubsonicRadioLinks.Link(Guid.NewGuid(), Guid.NewGuid(), SubsonicRadioLinks.Stamp("k7mq-aaaa"), "Amperfy");
        var key = links.Key(link);
        Assert.Matches("^[A-Za-z0-9_-]+$", key); // a path segment as it is
        Assert.Equal(link, links.Read(key));
        Assert.NotEqual(SubsonicRadioLinks.Stamp("k7mq-aaaa"), SubsonicRadioLinks.Stamp("k7mq-aaab"));
        Assert.Null(links.Read(key[..^2] + (key[^2] == 'A' ? "B" : "A") + key[^1]));
        Assert.Null(links.Read("not a key"));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_music_apps_now_playing_lasts_until_the_songs_end()
    {
        var clock = new Clock();
        var tracker = new ActivityTracker(clock);
        var now = clock.Now.UtcDateTime;
        tracker.Report(new ActivitySession(Guid.NewGuid(), "subsonic:Amperfy", ActivityKind.Music, Guid.NewGuid(), null, null, 0, false, null, null,
            null, now, now, now + TimeSpan.FromMinutes(4)));
        tracker.Report(new ActivitySession(Guid.NewGuid(), "web", ActivityKind.Music, Guid.NewGuid(), null, null, 0, false, null, null, null, now, now));
        clock.Now += TimeSpan.FromMinutes(3);
        Assert.Equal(["subsonic:Amperfy"], tracker.Sessions().Select(s => s.Player));
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.Empty(tracker.Sessions());
    }

    [Fact]
    public void A_players_position_goes_on_between_its_reports_unless_paused()
    {
        var now = DateTime.UtcNow;
        var playing = new ActivitySession(Guid.NewGuid(), "web", ActivityKind.Music, Guid.NewGuid(), null, null, TimeSpan.FromSeconds(14).Ticks, false,
            null, null, null, now, now);
        Assert.Equal(TimeSpan.FromSeconds(24).Ticks, playing.PositionAt(now.AddSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(14).Ticks, (playing with { Paused = true }).PositionAt(now.AddSeconds(10)));
        Assert.Null((playing with { PositionTicks = null }).PositionAt(now.AddSeconds(10)));
    }
}
