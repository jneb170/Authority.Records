using Microsoft.AspNetCore.Http;
using Modules.Records.UI.Api;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The NIBRS response upload reads the body itself (roadmap 1.15 PR 6a): never more than one byte past the limit, whatever the
/// client sends, so the buffer stays bounded where Kestrel's request size limit is not applied (the test server), and a body
/// that states its length is read into one buffer of that size.
/// </summary>
public sealed class NibrsSubmissionUploadReadTests
{
    [Fact]
    public async Task A_body_of_unknown_length_is_read_no_further_than_the_limit()
    {
        var body = new CountingStream(new byte[10_000]);
        var request = new DefaultHttpContext().Request;
        request.Body = body;

        var read = await NibrsSubmissionApiEndpoints.ReadBoundedAsync(request, 101, CancellationToken.None);

        Assert.Equal((101, 101L), (read.Length, body.BytesRead));
    }

    [Fact]
    public async Task A_body_that_states_its_length_is_read_to_that_length()
    {
        var body = new CountingStream(new byte[10_000]);
        var request = new DefaultHttpContext().Request;
        request.Body = body;
        request.ContentLength = 64;

        var read = await NibrsSubmissionApiEndpoints.ReadBoundedAsync(request, 101, CancellationToken.None);

        Assert.Equal((64, 64L), (read.Length, body.BytesRead));
    }

    [Fact]
    public async Task A_body_shorter_than_it_states_is_read_as_it_is()
    {
        var body = new CountingStream(new byte[10]);
        var request = new DefaultHttpContext().Request;
        request.Body = body;
        request.ContentLength = 64;

        var read = await NibrsSubmissionApiEndpoints.ReadBoundedAsync(request, 101, CancellationToken.None);

        Assert.Equal(10, read.Length);
    }

    /// <summary>
    /// A body that counts the bytes the server took from it. Only <see cref="Read(byte[], int, int)"/> is overridden, so every
    /// read, the asynchronous ones included (the base class routes them here), is counted once.
    /// </summary>
    private sealed class CountingStream(byte[] content) : Stream
    {
        private readonly MemoryStream _inner = new(content);

        public long BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
