using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>What a file is called in words (roadmap 1.8, D25), from the content type read from its bytes.</summary>
public sealed class RecordFileKindsTests
{
    [Theory]
    [InlineData("image/jpeg", RecordFileKinds.Image, "JPEG image")]
    [InlineData("image/png", RecordFileKinds.Image, "PNG image")]
    [InlineData("image/tiff", RecordFileKinds.Image, "TIFF image")]
    [InlineData("application/pdf", RecordFileKinds.Pdf, "PDF")]
    [InlineData("application/x-unknown", RecordFileKinds.Pdf, "PDF")]
    [InlineData(null, RecordFileKinds.Image, "Image")]
    [InlineData(null, "OfficeDocument", "File")]
    [InlineData(null, null, "File")]
    [InlineData(null, " ", "File")]
    public void A_file_is_described_by_its_sniffed_content_type_else_its_kind_in_words(string? contentType, string? kind, string expected) =>
        Assert.Equal(expected, RecordFileKinds.Describe(contentType, kind));

    [Fact]
    public void Every_content_type_a_kind_has_is_described_in_words()
    {
        foreach (var contentType in RecordFileKinds.ContentTypes)
            Assert.NotEqual(RecordFileKinds.KindOf(contentType), RecordFileKinds.Describe(contentType, RecordFileKinds.KindOf(contentType)));
    }
}
