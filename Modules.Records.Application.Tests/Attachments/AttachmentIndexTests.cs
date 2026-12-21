using Modules.Records.Application.Attachments;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>The attachment index's sizes (roadmap 1.8, D25), printed as the attachments section shows them.</summary>
public sealed class AttachmentIndexTests
{
    [Theory]
    [InlineData(1, "1 byte")]
    [InlineData(812, "812 bytes")]
    [InlineData(1_023, "1023 bytes")]
    [InlineData(1_024, "1 KB")]
    [InlineData(251_187, "245.3 KB")]
    [InlineData(1_048_575, "1024 KB")]
    [InlineData(1_048_576, "1 MB")]
    [InlineData(2_516_582, "2.4 MB")]
    public void A_size_is_given_as_the_screen_gives_it(long bytes, string expected) =>
        Assert.Equal(expected, AttachmentIndex.Size(bytes));
}
