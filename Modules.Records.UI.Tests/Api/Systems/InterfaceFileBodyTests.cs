using Microsoft.AspNetCore.Http;
using Modules.Records.UI.Api;

namespace Modules.Records.UI.Tests.Api.Systems;

/// <summary>What the server itself ends a body with, which the tests' in-memory server never does (roadmap 1G.0 PR 11).</summary>
public sealed class InterfaceFileBodyTests
{
    [Theory]
    [InlineData(StatusCodes.Status408RequestTimeout, nameof(TextBodyRefusal.TookTooLong))] // stalled below the server's least rate
    [InlineData(StatusCodes.Status413PayloadTooLarge, nameof(TextBodyRefusal.TooLarge))]
    public async Task A_body_the_server_ends_is_refused_in_our_words(int status, string refusal)
    {
        var http = new DefaultHttpContext();
        http.Request.ContentType = "application/json";
        http.Request.Body = new Ended(status);

        var (content, refused) = await InterfaceFileBody.ReadTextAsync(http.Request, 100, ["application/json"], TimeSpan.FromMinutes(1), default);

        Assert.Equal((null, refusal), (content, refused.ToString()));
    }

    private sealed class Ended(int status) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new BadHttpRequestException("The server ended it.", status);
    }
}
