using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>
/// An agency's configuration as a file, for copying a test setup to production or a vendor's starter configuration to an
/// agency (roadmap 1.26). Holds no ids, users, records, audit or secrets. Version 1 carries the settings section; picklists
/// and roles follow in a later version of this item.
/// </summary>
/// <param name="Format">Always <see cref="FormatName"/>.</param>
/// <param name="Version">The document version; this build reads <see cref="CurrentVersion"/>.</param>
/// <param name="Sections">What the file holds. Only a listed section can be imported.</param>
/// <param name="Settings">The agency's stored settings, the required ones always at their effective value. An optional setting that is absent means its default.</param>
public sealed record AgencyConfigurationDocument(
    string Format,
    int Version,
    DateTime ExportedAtUtc,
    ConfigurationSource Source,
    IReadOnlyList<string> Sections,
    IReadOnlyList<ExportedSetting>? Settings)
{
    public const string FormatName = "authority-records.agency-configuration";
    public const int CurrentVersion = 1;

    /// <summary>Most settings a document may hold: every declared setting fits many times over.</summary>
    public const int MaxSettings = 500;

    /// <summary>The longest value a file may carry before it is put in stored form (spaces around it included).</summary>
    public const int MaxRawValueLength = 2 * ConfigurationKeys.MaxValueLength;
}

/// <summary>Where a document came from, for the preview; never used to choose the target agency.</summary>
public sealed record ConfigurationSource(string? AgencyName, string State);

public sealed record ExportedSetting(string Key, string Value);

/// <summary>The sections a document may hold.</summary>
public static class ConfigurationSections
{
    public const string Settings = "settings";

    public static readonly IReadOnlyList<string> All = [Settings];
}

/// <summary>The shape every import and preview checks before comparing anything.</summary>
/// <remarks><see cref="AgencyConfigurationDocument.MaxRawValueLength"/> is the file's bound; the stored form's is the column's.</remarks>
public sealed class AgencyConfigurationDocumentValidator : AbstractValidator<AgencyConfigurationDocument>
{
    public AgencyConfigurationDocumentValidator()
    {
        RuleFor(d => d.Format)
            .Equal(AgencyConfigurationDocument.FormatName)
            .WithMessage($"This is not an agency configuration file (format must be \"{AgencyConfigurationDocument.FormatName}\").");

        RuleFor(d => d.Version)
            .Equal(AgencyConfigurationDocument.CurrentVersion)
            .WithMessage(d => $"This file is version {d.Version}; this version of the application reads version {AgencyConfigurationDocument.CurrentVersion}.");

        RuleFor(d => d.Sections)
            .NotNull()
            .Must(s => s is not null && s.All(ConfigurationSections.All.Contains) && s.Distinct().Count() == s.Count)
            .WithMessage($"Sections must be distinct and among: {string.Join(", ", ConfigurationSections.All)}.");

        RuleFor(d => d.Settings)
            .NotNull()
            .When(d => d.Sections?.Contains(ConfigurationSections.Settings) == true)
            .WithMessage("The file lists a settings section but holds no settings.");

        RuleFor(d => d.Settings!.Count)
            .LessThanOrEqualTo(AgencyConfigurationDocument.MaxSettings)
            .When(d => d.Settings is not null)
            .WithMessage($"A file can hold at most {AgencyConfigurationDocument.MaxSettings} settings.");

        // The value's stored form is measured against the column when the rows are compared; this only bounds the file.
        RuleForEach(d => d.Settings)
            .Must(s => s is not null && !string.IsNullOrWhiteSpace(s.Key) && s.Key.Length <= 100 && s.Value is not null && s.Value.Length <= AgencyConfigurationDocument.MaxRawValueLength)
            .When(d => d.Settings is not null)
            .WithMessage($"Each setting needs a key of at most 100 characters and a value of at most {AgencyConfigurationDocument.MaxRawValueLength}.");

        RuleFor(d => d.Settings)
            .Must(s => s!.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() == s!.Count)
            .When(d => d.Settings is not null && d.Settings.All(s => s is not null))
            .WithMessage("A setting appears more than once in the file.");
    }
}
