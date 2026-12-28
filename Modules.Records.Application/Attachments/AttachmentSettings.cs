using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// The agency's attachment settings (roadmap 1.8, "Settings"), read through the settings catalog, so every attachment
/// command, the client settings and the settings page agree. Changing one refuses new uploads only; it never touches a
/// stored file.
/// </summary>
/// <param name="FileKinds">The <see cref="RecordFileKinds"/> codes that may be attached, at least one.</param>
/// <param name="MaxFileMegabytes">The largest file accepted, 1 to 100 megabytes.</param>
/// <param name="MaxPerRecord">How many attachments one record may hold, per agency and without removed ones.</param>
/// <param name="TypeRequired">Whether an attachment needs a type from the <c>AttachmentType</c> picklist.</param>
public sealed record AttachmentSettings(IReadOnlyList<string> FileKinds, int MaxFileMegabytes, int MaxPerRecord, bool TypeRequired)
{
    /// <summary>The largest file accepted, in bytes.</summary>
    public long MaxFileBytes => MaxFileMegabytes * 1024L * 1024L;

    public bool Allows(string? fileKind) => fileKind is not null && FileKinds.Contains(fileKind);

    public static async Task<AttachmentSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        From(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));

    /// <summary>The attachment settings from the agency's settings already read.</summary>
    public static AttachmentSettings From(AgencySettings settings) => new(
        AttachmentSettingValues.FileKindsFromSetting(settings.Effective(ConfigurationKeys.AttachmentFileKinds)),
        settings.EffectiveInt(ConfigurationKeys.AttachmentMaxFileMegabytes),
        settings.EffectiveInt(ConfigurationKeys.AttachmentMaxPerRecord),
        AttachmentSettingValues.ParseOnOff(settings.Effective(ConfigurationKeys.AttachmentTypeRequired)) != AttachmentSettingValues.Off);
}

/// <summary>Parsing the stored forms of the attachment settings, shared by the catalog and the reader.</summary>
public static class AttachmentSettingValues
{
    public const string On = "On";
    public const string Off = "Off";

    /// <summary>What an agency takes until it says otherwise: images and PDFs (the owner's question 2 of 7 December 2026).</summary>
    public static readonly IReadOnlyList<string> DefaultFileKinds = [RecordFileKinds.Image, RecordFileKinds.Pdf];

    public static string DefaultFileKindsValue => string.Join(",", DefaultFileKinds);

    /// <summary>An On or Off value in its stored form, any case; null when it is neither.</summary>
    public static string? ParseOnOff(string? value) => value?.Trim() switch
    {
        { } v when v.Equals(On, StringComparison.OrdinalIgnoreCase) => On,
        { } v when v.Equals(Off, StringComparison.OrdinalIgnoreCase) => Off,
        _ => null,
    };

    public static string FileKindLabel(string code) => code switch
    {
        RecordFileKinds.Image => "Images (JPEG, PNG, WebP, GIF, TIFF, HEIC)",
        RecordFileKinds.Pdf => "PDF documents",
        RecordFileKinds.OfficeDocument => "Word and Excel documents (DOCX, XLSX)",
        RecordFileKinds.Text => "Plain text files",
        RecordFileKinds.Audio => "Sound recordings (MP3, WAV, M4A)",
        _ => code,
    };

    /// <summary>
    /// Parses a comma-separated list of <see cref="RecordFileKinds"/> codes, matched without regard to case, into catalog
    /// order. At least one kind: an agency that takes no files at all leaves its users nothing to add.
    /// </summary>
    public static bool TryParseFileKinds(string? value, out IReadOnlyList<string> kinds, out string? error)
    {
        kinds = [];
        error = null;
        var parts = (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = $"Give at least one kind of file: {string.Join(", ", RecordFileKinds.All)}.";
            return false;
        }

        var parsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var kind = RecordFileKinds.All.FirstOrDefault(k => string.Equals(k, part, StringComparison.OrdinalIgnoreCase));
            if (kind is null)
            {
                error = $"'{part}' is not a kind of file that can be attached. Use {string.Join(", ", RecordFileKinds.All)}.";
                return false;
            }
            parsed.Add(kind);
        }

        kinds = RecordFileKinds.All.Where(parsed.Contains).ToList();
        return true;
    }

    /// <summary>The agency's kinds, or <see cref="DefaultFileKinds"/> when the value is unset or invalid.</summary>
    public static IReadOnlyList<string> FileKindsFromSetting(string? value) =>
        value is not null && TryParseFileKinds(value, out var kinds, out _) ? kinds : DefaultFileKinds;
}
