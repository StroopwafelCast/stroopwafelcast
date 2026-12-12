using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Tests.Playback;

public sealed class GrowingFileTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"growing-{Guid.NewGuid():N}.part");
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

    public void Dispose() => File.Delete(_path);

    private FileStream Writer() => new(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);

    private static byte[] Bytes(int count, byte value) => Enumerable.Repeat(value, count).ToArray();

    [Fact]
    public async Task Sends_what_comes_while_it_grows_and_the_rest_once_finished()
    {
        await using var writer = Writer();
        await writer.WriteAsync(Bytes(1000, 1));
        await writer.FlushAsync();
        var growth = Growth.Growing;
        await using var reader = SharedFile.OpenRead(_path, async: true);
        reader.Seek(400, SeekOrigin.Begin);
        using var output = new MemoryStream();
        var copy = GrowingFile.CopyAsync(reader, output, () => growth, TimeSpan.FromSeconds(10), Poll, CancellationToken.None);

        await Task.Delay(100);
        await writer.WriteAsync(Bytes(500, 2));
        await writer.FlushAsync();
        await Task.Delay(100);
        Assert.False(copy.IsCompleted); // still waiting for more
        await writer.WriteAsync(Bytes(300, 3)); // the last bytes, written just before the writer says it's done
        await writer.FlushAsync();
        growth = Growth.Finished;

        Assert.Equal(1400, await copy.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([.. Bytes(600, 1), .. Bytes(500, 2), .. Bytes(300, 3)], output.ToArray());
    }

    [Fact]
    public async Task Ends_when_nothing_new_comes_for_the_wait()
    {
        await using var writer = Writer();
        await writer.WriteAsync(Bytes(100, 1));
        await writer.FlushAsync();
        await using var reader = SharedFile.OpenRead(_path, async: true);
        using var output = new MemoryStream();
        var started = DateTime.UtcNow;
        Assert.Equal(100, await GrowingFile.CopyAsync(reader, output, () => Growth.Growing, TimeSpan.FromMilliseconds(300), Poll, CancellationToken.None));
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(280));
    }

    [Fact]
    public async Task Ends_at_once_when_the_writer_stopped()
    {
        await using var writer = Writer();
        await writer.WriteAsync(Bytes(100, 1));
        await writer.FlushAsync();
        await using var reader = SharedFile.OpenRead(_path, async: true);
        using var output = new MemoryStream();
        var copy = GrowingFile.CopyAsync(reader, output, () => Growth.Stopped, TimeSpan.FromSeconds(10), Poll, CancellationToken.None);
        Assert.Equal(100, await copy.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task A_reader_starting_past_what_is_written_gets_it_once_it_is()
    {
        await using var writer = Writer();
        await writer.WriteAsync(Bytes(100, 1));
        await writer.FlushAsync();
        var growth = Growth.Growing;
        await using var reader = SharedFile.OpenRead(_path, async: true);
        reader.Seek(150, SeekOrigin.Begin);
        using var output = new MemoryStream();
        var copy = GrowingFile.CopyAsync(reader, output, () => growth, TimeSpan.FromSeconds(10), Poll, CancellationToken.None);
        await Task.Delay(100);
        await writer.WriteAsync(Bytes(100, 2));
        await writer.FlushAsync();
        growth = Growth.Finished;
        Assert.Equal(50, await copy.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
