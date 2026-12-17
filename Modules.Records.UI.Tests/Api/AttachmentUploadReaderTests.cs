using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.UI.Api;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.8 PR 5: what the upload reader answers for refusals the test server never makes, read off a request of its own.
/// </summary>
public sealed class AttachmentUploadReaderTests
{
    [Fact]
    public async Task TheServersOwnSizeLimit_IsAnsweredAsTheReadersOwn()
    {
        // Kestrel refuses a body whose Content-Length is past the route's RequestSizeLimit at its first read.
        var http = new DefaultHttpContext();
        http.Request.ContentType = "multipart/form-data; boundary=b";
        http.Request.Body = new RefusingBody(new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));

        var (form, refusal) = await AttachmentUploadReader.ReadAsync(http.Request, new NoBuffer(), 1024, 1, CancellationToken.None);

        Assert.Null(form);
        var problem = Assert.IsType<ProblemHttpResult>(refusal);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, problem.StatusCode);
        Assert.Equal(ApiProblems.TooLargeCode, problem.ProblemDetails.Extensions["code"]);
        Assert.Contains("Upload", Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails).Errors.Keys);
    }

    [Fact]
    public async Task TheServersOtherRefusalsOfTheBody_PassAsTheyAre()
    {
        // Its data rate (408) is the server's to answer, as on any route.
        var http = new DefaultHttpContext();
        http.Request.ContentType = "multipart/form-data; boundary=b";
        var slow = new BadHttpRequestException("Reading the request body timed out due to data arriving too slowly.", StatusCodes.Status408RequestTimeout);
        http.Request.Body = new RefusingBody(slow);

        Assert.Same(slow, await Assert.ThrowsAsync<BadHttpRequestException>(() =>
            AttachmentUploadReader.ReadAsync(http.Request, new NoBuffer(), 1024, 1, CancellationToken.None)));
    }

    private sealed class RefusingBody(Exception refusal) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw refusal;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw refusal;
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw refusal;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NoBuffer : IAttachmentUploadBuffer
    {
        public Task<AttachmentUpload?> TryBufferAsync(Stream source, string declaredFileName, long maxBytes, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing reached the buffer in these tests.");
    }
}
