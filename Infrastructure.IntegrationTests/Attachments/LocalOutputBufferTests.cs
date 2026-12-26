using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Where an output is put together on disk (roadmap 1.8, D26): a file its owner alone can read, beside the uploads being buffered, gone
/// once it is let go of, and none at all when it would leave the disk too full for the uploads and the database.
/// </summary>
public sealed class LocalOutputBufferTests : IDisposable
{
    private readonly string _contentRoot = Directory.CreateTempSubdirectory("output-buffer-tests-").FullName;
    private readonly RecordFileStorePaths _paths;

    public LocalOutputBufferTests() => _paths = new RecordFileStorePaths(_contentRoot, Path.Combine("uploads", "attachments"));

    public void Dispose() => Directory.Delete(_contentRoot, recursive: true);

    [Fact]
    public async Task An_output_is_written_read_back_and_deleted_when_it_is_let_go_of()
    {
        var buffer = new LocalOutputBuffer(_paths, _ => long.MaxValue);
        byte[] bytes = [1, 2, 3, 4, 5];
        await using (var output = buffer.TryCreate(bytes.Length)!)
        {
            await output.WriteAsync(bytes);
            output.Position = 0;
            var read = new byte[bytes.Length];
            await output.ReadExactlyAsync(read);
            Assert.Equal(bytes, read);

            var path = Assert.Single(Directory.GetFiles(_paths.Incoming));
            Assert.StartsWith("output-", Path.GetFileName(path));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        Assert.Empty(Directory.GetFiles(_paths.Incoming));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-1, false)]
    public async Task An_output_that_would_leave_too_little_room_is_not_begun(long spare, bool fits)
    {
        const long expected = 50_000_000;
        var asked = "";
        var buffer = new LocalOutputBuffer(_paths, directory =>
        {
            asked = directory;
            return LocalOutputBuffer.ReservedBytes + expected + spare;
        });

        await using var output = buffer.TryCreate(expected);

        Assert.Equal(fits, output is not null);
        Assert.Equal(_paths.Incoming, asked); // the disk it would be on
        Assert.Equal(fits ? 1 : 0, Directory.GetFiles(_paths.Incoming).Length);
    }

    [Fact]
    public async Task An_output_counts_the_room_the_others_were_promised_and_have_not_used_yet()
    {
        const int promised = 400_000;
        var free = LocalOutputBuffer.ReservedBytes + 1_000_000L;
        var buffer = new LocalOutputBuffer(_paths, _ => free);

        var first = buffer.TryCreate(promised)!;
        await using var second = buffer.TryCreate(promised);
        Assert.NotNull(second);
        Assert.Null(buffer.TryCreate(promised)); // room now, but not once the first two are written

        // Written, it is off the free space and not counted twice.
        await first.WriteAsync(new byte[promised]);
        await first.FlushAsync();
        free -= promised;
        Assert.Null(buffer.TryCreate(promised));
        await using (var small = buffer.TryCreate(200_000))
            Assert.NotNull(small);

        // Let go of, it gives its room back.
        await first.DisposeAsync();
        free += promised;
        await using var third = buffer.TryCreate(promised);
        Assert.NotNull(third);
    }
}
