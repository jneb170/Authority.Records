using FluentValidation;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Mugshots;

public sealed class UploadMugshotValidatorTests
{
    private readonly IValidator<UploadMugshotCommand> _validator = new UploadMugshotValidator();

    [Fact]
    public void Validate_WithSupportedImageUpload_IsValid()
    {
        var command = new UploadMugshotCommand(
            MugshotOwnerTypes.Name,
            Guid.NewGuid(),
            "booking-photo.jpg",
            "image/jpeg",
            Jpeg,
            MakePrimary: true);

        var result = _validator.Validate(command);

        Assert.True(result.IsValid);
    }

    // The bytes each type of image begins with, and some after (1.25 PR 12b).
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00];
    private static readonly byte[] WebP = [.."RIFF"u8, 0x24, 0x00, 0x00, 0x00, .."WEBPVP8 "u8];

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    [InlineData("IMAGE/PNG")]
    public void Validate_AnImageThatBeginsAsItsTypeDoes_IsValid(string contentType)
    {
        var content = contentType.ToLowerInvariant() switch { "image/jpeg" => Jpeg, "image/png" => Png, _ => WebP };
        Assert.True(_validator.Validate(new UploadMugshotCommand(MugshotOwnerTypes.Name, Guid.NewGuid(), "photo", contentType, content)).IsValid);
    }

    /// <summary>
    /// 1.25 PR 12b: the declared type is the client's word. A file that is not a JPEG, PNG or WebP image (an HTML page
    /// sent as a PNG, a WAVE file in a RIFF wrapper) is refused, so nothing stored and served as an image is anything else.
    /// </summary>
    [Fact]
    public void Validate_AFileThatIsNotAnImage_IsInvalid()
    {
        foreach (var (contentType, content) in new (string, byte[])[]
                 {
                     ("image/jpeg", [1, 2, 3, 4]),
                     ("image/png", "<html><script>alert(1)</script></html>"u8.ToArray()),
                     ("image/jpeg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()),
                     ("image/webp", [.."RIFF"u8, 0, 0, 0, 0, .."WAVE"u8]),
                 })
        {
            var result = _validator.Validate(new UploadMugshotCommand(MugshotOwnerTypes.Name, Guid.NewGuid(), "photo", contentType, content));
            Assert.Contains(result.Errors, e => e.PropertyName == nameof(UploadMugshotCommand.Content));
        }
    }

    /// <summary>
    /// A browser declares the type its file name says, which can be wrong: a PNG saved as .jpg is still an image, taken
    /// and stored as the type its bytes are (the handler's <c>MugshotImages.DetectContentType</c>), 1.25 PR 12b review.
    /// </summary>
    [Fact]
    public void Validate_AnImageDeclaredAsAnotherSupportedType_IsValid()
    {
        var result = _validator.Validate(new UploadMugshotCommand(MugshotOwnerTypes.Name, Guid.NewGuid(), "photo.jpg", "image/jpeg", Png));
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Validate_WithUnsupportedOwnerType_IsInvalid()
    {
        var command = new UploadMugshotCommand(
            "Incident",
            Guid.NewGuid(),
            "booking-photo.jpg",
            "image/jpeg",
            Jpeg);

        var result = _validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(command.OwnerType));
    }

    [Fact]
    public void Validate_WithUnsupportedContentType_IsInvalid()
    {
        var command = new UploadMugshotCommand(
            MugshotOwnerTypes.Arrest,
            Guid.NewGuid(),
            "booking-photo.gif",
            "image/gif",
            [1, 2, 3, 4]);

        var result = _validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(command.ContentType));
    }

    [Fact]
    public void Validate_WithOversizedPayload_IsInvalid()
    {
        var content = new byte[5 * 1024 * 1024 + 1];
        var command = new UploadMugshotCommand(
            MugshotOwnerTypes.Name,
            Guid.NewGuid(),
            "booking-photo.png",
            "image/png",
            content);

        var result = _validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(command.Content));
    }
}
