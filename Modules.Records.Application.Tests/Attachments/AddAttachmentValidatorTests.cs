using FluentValidation;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Common;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// Roadmap 1.8, "Upload" step 2 and A6: what an upload must be before its record is asked about. The owner types of the first
/// half (A1); a title of one line with no control character or text-direction mark, a description that may break lines; a
/// taken-at not in the future; a file name that keeps no folder; the agency's size (the <c>too-large</c> code) and the demo's;
/// and bytes of a kind the agency takes.
/// </summary>
public sealed class AddAttachmentValidatorTests : IAsyncDisposable
{
    private static readonly Guid AgencyId = Guid.NewGuid();
    private readonly RecordPageSaveTestDbContext _db = RecordPageSaveTestDbContextFactory.Create();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "attachment-validator-" + Guid.NewGuid().ToString("N"));
    private readonly List<AttachmentUpload> _uploads = [];
    private readonly DemoUser _user = new();
    private readonly AddAttachmentValidator _validator;

    public AddAttachmentValidatorTests() =>
        _validator = new AddAttachmentValidator(new SameContext(_db), new TestTenantProvider(Guid.NewGuid(), AgencyId, Guid.NewGuid()), _user,
            Options.Create(new DemoRateLimitOptions { MaxAttachmentBytes = 8_192 }));

    public async ValueTask DisposeAsync()
    {
        foreach (var upload in _uploads)
            await upload.DisposeAsync();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task An_image_with_a_title_on_a_report_is_valid()
    {
        foreach (var ownerType in AttachmentOwnerTypes.Reports)
            Assert.True((await ValidateAsync(ownerType: ownerType)).IsValid, ownerType);
    }

    [Fact]
    public async Task An_image_with_a_title_on_an_index_record_is_valid()
    {
        foreach (var ownerType in AttachmentOwnerTypes.IndexRecords)
            Assert.True((await ValidateAsync(ownerType: ownerType)).IsValid, ownerType);
    }

    [Theory]
    [InlineData("Warrant")]
    [InlineData("EvidenceItem")]
    [InlineData("name")]
    [InlineData("")]
    public async Task An_unknown_owner_type_takes_no_file(string ownerType)
    {
        var result = await ValidateAsync(ownerType: ownerType);

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(AddAttachmentCommand.OwnerType)
                                            && e.ErrorMessage == AttachmentOwnerRules.UnsupportedOwnerMessage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Front\tdoor")]
    [InlineData("Front\r\ndoor")]
    [InlineData("Front\ndoor")]
    [InlineData("photo\u202Egpj.exe")]
    [InlineData("Front\u0000door")]
    [InlineData("Front\u001B[31mdoor")]
    public async Task A_title_is_one_line_of_plain_text(string title)
    {
        Assert.Contains((await ValidateAsync(title: title)).Errors, e => e.PropertyName == nameof(AddAttachmentCommand.Title));
    }

    [Fact]
    public async Task A_title_is_at_most_its_length()
    {
        Assert.True((await ValidateAsync(title: new string('a', Attachment.TitleMaxLength))).IsValid);
        Assert.Contains((await ValidateAsync(title: new string('a', Attachment.TitleMaxLength + 1))).Errors,
            e => e.PropertyName == nameof(AddAttachmentCommand.Title));
    }

    [Fact]
    public async Task A_description_may_break_lines_but_holds_no_control_character_or_text_direction_mark()
    {
        Assert.True((await ValidateAsync(description: "Taken from the street.\r\nSecond line.\tIndented.")).IsValid);
        Assert.Contains((await ValidateAsync(description: "Taken from the \u202Estreet")).Errors,
            e => e.PropertyName == nameof(AddAttachmentCommand.Description));
        Assert.Contains((await ValidateAsync(description: new string('a', Attachment.DescriptionMaxLength + 1))).Errors,
            e => e.PropertyName == nameof(AddAttachmentCommand.Description));
    }

    [Fact]
    public async Task When_it_was_taken_is_not_in_the_future()
    {
        Assert.True((await ValidateAsync(takenAtUtc: DateTime.UtcNow.AddMinutes(-10))).IsValid);
        // A camera's clock a minute ahead is not the future.
        Assert.True((await ValidateAsync(takenAtUtc: DateTime.UtcNow.AddMinutes(1))).IsValid);
        Assert.Contains((await ValidateAsync(takenAtUtc: DateTime.UtcNow.AddHours(1))).Errors,
            e => e.PropertyName == nameof(AddAttachmentCommand.TakenAtUtc));
        Assert.Contains((await ValidateAsync(takenAtUtc: new DateTime(1850, 1, 1, 0, 0, 0, DateTimeKind.Utc))).Errors,
            e => e.PropertyName == nameof(AddAttachmentCommand.TakenAtUtc));
    }

    [Theory]
    [InlineData("../")]
    [InlineData("..")]
    [InlineData("C:\\Users\\")]
    [InlineData("\u202E")]
    public async Task A_file_name_with_nothing_left_once_its_folders_go_is_refused(string fileName)
    {
        Assert.Contains((await ValidateAsync(fileName: fileName)).Errors, e => e.PropertyName == nameof(AddAttachmentCommand.Upload));
    }

    [Theory]
    [InlineData("../../etc/passwd.jpg", "passwd.jpg")]
    [InlineData("C:\\Users\\jdoe\\photo.jpg", "photo.jpg")]
    [InlineData("photo\u202Egpj.exe", "photogpj.exe")]
    public async Task A_file_names_folders_and_format_characters_go_and_the_rest_is_kept(string fileName, string kept)
    {
        Assert.True((await ValidateAsync(fileName: fileName)).IsValid);
        Assert.Equal(kept, Attachment.CleanFileName(fileName));
    }

    [Fact]
    public async Task A_file_over_the_agencys_size_is_too_large()
    {
        await SetAsync(ConfigurationKeys.AttachmentMaxFileMegabytes, "1");

        var result = await ValidateAsync(content: Jpeg(1024 * 1024 + 1));

        var failure = Assert.Single(result.Errors);
        Assert.Equal((nameof(AddAttachmentCommand.Upload), AddAttachmentValidator.TooLargeCode), (failure.PropertyName, failure.ErrorCode));
        Assert.True((await ValidateAsync(content: Jpeg(1024 * 1024))).IsValid);
    }

    [Fact]
    public async Task A_demo_accounts_file_over_the_demos_size_is_too_large()
    {
        _user.Demo = true;

        var failure = Assert.Single((await ValidateAsync(content: Jpeg(8_193))).Errors);

        Assert.Equal(AddAttachmentValidator.TooLargeCode, failure.ErrorCode);
        Assert.True((await ValidateAsync(content: Jpeg(8_192))).IsValid);
        _user.Demo = false;
        Assert.True((await ValidateAsync(content: Jpeg(8_193))).IsValid);
    }

    [Fact]
    public async Task A_kind_the_agency_does_not_take_is_refused_by_name()
    {
        await SetAsync(ConfigurationKeys.AttachmentFileKinds, RecordFileKinds.Pdf);

        var failure = Assert.Single((await ValidateAsync()).Errors);

        Assert.Equal(nameof(AddAttachmentCommand.Upload), failure.PropertyName);
        Assert.Contains("does not take Images", failure.ErrorMessage);
    }

    [Fact]
    public async Task A_file_that_is_no_kind_at_all_is_refused()
    {
        var failure = Assert.Single((await ValidateAsync(content: "<html><script>alert(1)</script></html>"u8.ToArray(), fileName: "photo.jpg")).Errors);

        Assert.Equal(nameof(AddAttachmentCommand.Upload), failure.PropertyName);
    }

    [Fact]
    public async Task A_type_comes_from_the_agencys_list_or_its_defaults_while_it_has_none()
    {
        Assert.True((await ValidateAsync(typeCode: "ScenePhotograph")).IsValid);
        Assert.Contains((await ValidateAsync(typeCode: "NoSuchType")).Errors, e => e.PropertyName == nameof(AddAttachmentCommand.TypeCode));

        // Once the agency has items of its own, its list is the list.
        _db.PicklistItems.Add(new PicklistItem(Guid.NewGuid(), AgencyId, PicklistTypes.AttachmentType, "BodyCamStill", "Body camera still", 1));
        await _db.SaveChangesAsync();
        Assert.True((await ValidateAsync(typeCode: "BodyCamStill")).IsValid);
        Assert.Contains((await ValidateAsync(typeCode: "ScenePhotograph")).Errors, e => e.PropertyName == nameof(AddAttachmentCommand.TypeCode));
    }

    private async Task<FluentValidation.Results.ValidationResult> ValidateAsync(
        string ownerType = AttachmentOwnerTypes.Incident, string title = "Front door", string? description = null,
        DateTime? takenAtUtc = null, string fileName = "photo.jpg", byte[]? content = null, string? typeCode = "ScenePhotograph")
    {
        var bytes = content ?? Jpeg(4_096);
        var upload = await AttachmentUpload.TryBufferAsync(new MemoryStream(bytes), fileName, bytes.Length + 1L, _directory, CancellationToken.None)
                     ?? throw new InvalidOperationException("The test upload was refused by the buffer.");
        _uploads.Add(upload);
        return await _validator.ValidateAsync(new AddAttachmentCommand(ownerType, Guid.NewGuid(), upload, typeCode, title, description, takenAtUtc));
    }

    private static byte[] Jpeg(int length)
    {
        var bytes = new byte[length];
        byte[] head = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00];
        head.CopyTo(bytes, 0);
        for (var i = head.Length; i < length; i++)
            bytes[i] = (byte)(i * 7 % 251);
        return bytes;
    }

    private async Task SetAsync(string key, string value)
    {
        _db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), AgencyId, key, value));
        await _db.SaveChangesAsync();
    }

    /// <summary>Hands out the test's own context, which the test disposes.</summary>
    private sealed class SameContext(IApplicationDbContext db) : IApplicationDbContextFactory
    {
        public ApplicationDbContextLease Create() => new(db, ownsContext: false);
    }

    private sealed class DemoUser : ICurrentUserContext
    {
        public bool Demo { get; set; }
        public bool IsInRole(string roleName) => roleName == RoleNames.Officer;
        public bool IsDemoUser => Demo;
    }
}
