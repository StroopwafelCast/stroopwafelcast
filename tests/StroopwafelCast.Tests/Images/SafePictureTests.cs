using System.Buffers.Binary;
using System.IO.Compression;
using SkiaSharp;
using StroopwafelCast.Core.Images;

namespace StroopwafelCast.Tests.Images;

/// <summary>Pictures from outside: what they say about their size is judged before they are decoded.</summary>
public sealed class SafePictureTests
{
    /// <summary>A real picture of one colour: tiny as a file, however large it is.</summary>
    private static byte[] Png(int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 1; // one bit for each pixel, black or white
        Chunk("IHDR", header);
        using (var data = new MemoryStream())
        {
            using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            {
                var row = new byte[1 + (width + 7) / 8];
                for (var y = 0; y < height; y++) zlib.Write(row);
            }
            Chunk("IDAT", data.ToArray());
        }
        Chunk("IEND", []);
        return output.ToArray();

        void Chunk(string type, byte[] content)
        {
            var body = new byte[4 + content.Length];
            System.Text.Encoding.ASCII.GetBytes(type, body);
            content.CopyTo(body, 4);
            var number = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
            output.Write(number);
            output.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc(body));
            output.Write(number);
        }
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    [Theory]
    [InlineData(10_000, 10_000)]
    [InlineData(1, 100_000_000)]
    [InlineData(65_000, 65_000)]
    public void A_small_file_of_a_huge_picture_is_refused(int width, int height)
    {
        // The header is enough: its rows would take the test a while to write.
        var png = Png(width, Math.Min(height, 10));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc(png.AsSpan(12, 17)));
        using (var codec = SKCodec.Create(new MemoryStream(png)))
            if (codec is not null) Assert.Equal((width, height), (codec.Info.Width, codec.Info.Height));

        Assert.Null(SafePicture.Decode(png));
        Assert.Null(UserImages.Render(png));
    }

    [Fact]
    public void A_picture_is_decoded_no_larger_than_its_use_needs()
    {
        var jpeg = Jpeg(4000, 3000);

        using var small = SafePicture.Decode(jpeg, size => size.Width >= 500);
        using var whole = SafePicture.Decode(jpeg);

        Assert.Equal((500, 375), (small!.Bitmap.Width, small.Bitmap.Height));
        Assert.Equal((4000, 3000), (small.Original.Width, small.Original.Height));
        Assert.Equal((4000, 3000), (whole!.Bitmap.Width, whole.Bitmap.Height));
    }

    [Fact]
    public void A_phones_largest_photo_still_becomes_a_users_picture()
    {
        var kept = UserImages.Render(Jpeg(8064, 6048));

        using var bitmap = SKBitmap.Decode(kept);
        Assert.Equal((UserImages.Size, UserImages.Size), (bitmap.Width, bitmap.Height));
    }

    [Fact]
    public async Task Large_pictures_take_turns_and_give_theirs_back()
    {
        var large = Jpeg(5000, 4000);
        var broken = large[..200]; // its header is there, its pixels are not

        for (var i = 0; i < 3; i++) SafePicture.Decode(broken)?.Dispose();
        var first = SafePicture.Decode(large)!;
        var second = Task.Run(() => SafePicture.Decode(large, size => size.Width >= 100), TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);

        first.Dispose();
        using var turn = await second.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.NotNull(turn);
    }

    [Theory]
    [InlineData("/abC123_-x.jpg", "abC123_-x.jpg")]
    [InlineData("logo.png", "logo.png")]
    public void Tmdbs_file_names_stay_as_they_are(string path, string name) => Assert.Equal(name, ImageStore.TmdbName(path));

    [Theory]
    [InlineData("/../../../stroopwafelcast.db")]
    [InlineData("/..")]
    [InlineData("/a/b.jpg")]
    [InlineData("/C:\\wafels.jpg")]
    [InlineData("/wafel.jpg\n")]
    [InlineData("")]
    public void A_path_from_tmdb_never_leaves_its_folder(string path) =>
        Assert.Matches("^[0-9a-f]{64}$", ImageStore.TmdbName(path));
}
