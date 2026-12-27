using System.Text.Json.Serialization;
using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>
/// An agency's configuration as a file, for copying a test setup to production or a vendor's starter configuration to an
/// agency (roadmap 1.26). Holds no ids, users, records, audit or secrets. Each section is optional: a file lists the
/// sections it holds, and the exporter's permissions decide which those are.
/// </summary>
/// <param name="Format">Always <see cref="FormatName"/>.</param>
/// <param name="Version">The document version; this build reads <see cref="CurrentVersion"/>.</param>
/// <param name="Sections">What the file holds. Only a listed section can be imported.</param>
/// <param name="Settings">The agency's stored settings, the required ones always at their effective value. An optional setting that is absent means none of its own: its region's value, or the default.</param>
/// <param name="Picklists">The agency's picklists, each with all its items, active or not. A picklist the file leaves out is left as it is.</param>
/// <param name="Roles">
/// The default roles the agency changed from their default permissions, and every role it made for itself (roadmap 1.3R, R17). A
/// default role the file leaves out means its default; one of the agency's own it leaves out is left as it is.
/// </param>
/// <param name="Letters">
/// The agency's own opening and closing of each kind of letter to a records requester (roadmap 3.4), only the kinds it wrote
/// its own text for. A kind the file leaves out means the supplied text. Never whether an attorney reviewed the wording: that
/// is said of the wording in one agency, by somebody there.
/// </param>
/// <param name="Inherited">
/// The values the agency had in use from its region (roadmap 3.11, D17). For the preview to compare, never imported, so it is
/// no section of <paramref name="Sections"/>: an earlier version, which knows nothing of it, still reads the file. Null in a
/// file from before it was written.
/// </param>
public sealed record AgencyConfigurationDocument(
    string Format,
    int Version,
    DateTime ExportedAtUtc,
    ConfigurationSource Source,
    IReadOnlyList<string> Sections,
    IReadOnlyList<ExportedSetting>? Settings,
    IReadOnlyList<ExportedPicklist>? Picklists = null,
    IReadOnlyList<ExportedRole>? Roles = null,
    IReadOnlyList<InheritedSetting>? Inherited = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportedLetterWording>? Letters = null) : IAuditSubjects
{
    public const string FormatName = "authority-records.agency-configuration";

    /// <summary>
    /// The agency whose configuration the export holds, for its audit row (roadmap 1.4 PR 4c): the file is an
    /// <see cref="AuditKind.Export"/> of that agency's setup. Set by the export only; never in the file, and never read
    /// from one, so an imported file cannot name an agency.
    /// </summary>
    [JsonIgnore]
    public Guid? ExportedFromAgencyId { get; init; }

    IEnumerable<AuditSubject> IAuditSubjects.GetAuditSubjects() =>
        ExportedFromAgencyId is { } agencyId ? [AuditSubject.ById(AuditSubjects.Agency, agencyId)] : [];
    public const int CurrentVersion = 1;

    /// <summary>Most settings a document may hold: every declared setting fits many times over.</summary>
    public const int MaxSettings = 500;

    /// <summary>Most picklists, items in one picklist, and roles a document may hold.</summary>
    public const int MaxPicklists = 200;
    public const int MaxPicklistItems = 2000;

    /// <summary>Room for every default role and the most an agency may make for itself (roadmap 1.3R, R17 and R18).</summary>
    public const int MaxRoles = 100;

    /// <summary>Most kinds of letter a document may hold: every kind there is fits several times over.</summary>
    public const int MaxLetters = 50;

    /// <summary>The longest opening or closing a file may carry before it is trimmed; the stored form's bound is the column's.</summary>
    public const int MaxRawLetterTextLength = 2 * ReleaseLetters.WordingMaxLength;

    /// <summary>The longest value a file may carry before it is put in stored form (spaces around it included).</summary>
    public const int MaxRawValueLength = 2 * ConfigurationKeys.MaxValueLength;
}

/// <summary>Where a document came from, for the preview; never used to choose the target agency.</summary>
public sealed record ConfigurationSource(string? AgencyName, string State);

/// <summary>One of the agency's own settings in the file.</summary>
/// <param name="Locked">
/// Whether the agency locked it against its roles and people (roadmap 3.11, D20). Written only for a setting that can be locked; one
/// that does not say, as in a file from before locks, leaves the lock of the agency it is imported into as it is.
/// </param>
public sealed record ExportedSetting(
    string Key, string Value, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Locked = null);

/// <summary>A value an agency had in use from its region when its configuration was exported.</summary>
/// <param name="Locked">The region had locked it, so a value of the agency's own (or, for a limit, a looser one) was not used.</param>
public sealed record InheritedSetting(string Key, string Value, bool Locked);

/// <param name="Required">Whether a value must be chosen from the picklist where it is used; null leaves the agency's choice.</param>
/// <param name="Official">An official code table (NCIC, NIBRS): exported for reference, never imported.</param>
public sealed record ExportedPicklist(string Type, bool? Required, bool Official, IReadOnlyList<ExportedPicklistItem>? Items);

public sealed record ExportedPicklistItem(string Value, string Label, int SortOrder, bool IsActive);

/// <summary>
/// One role in the file. A role the agency made for itself is named by <paramref name="Name"/>, which is what an import matches it by
/// (roadmap 1.3R, R17): its key means nothing to another agency, except to the settings of the same file that name roles by key. A
/// file from before an agency could make its own roles holds only default roles, without the fields after <paramref name="Permissions"/>.
/// </summary>
/// <param name="Role">The role's key: a default role's, or the key of a role the file's agency made.</param>
/// <param name="Permissions">Every permission the role holds, each with its scope where that is narrower than the agency.</param>
/// <param name="Name">What the file's agency calls the role: always for one of its own, and for a default role it renamed.</param>
/// <param name="Description">The file's agency's own description of the role, if it wrote one.</param>
/// <param name="BasedOn">For a role of the agency's own: the default role it was made from, if any.</param>
/// <param name="Retired">True when the file's agency has retired the role; left out while it is in use.</param>
public sealed record ExportedRole(
    string Role,
    IReadOnlyList<string>? Permissions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BasedOn = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Retired = null);

/// <summary>An agency's own wording of one kind of letter to a records requester; null where it uses the supplied text.</summary>
public sealed record ExportedLetterWording(string Kind, string? Opening, string? Closing);

/// <summary>The sections a document may hold.</summary>
public static class ConfigurationSections
{
    public const string Settings = "settings";
    public const string Picklists = "picklists";
    public const string Roles = "roles";

    /// <summary>The wording of the letters to records requesters (roadmap 3.4): edited under <c>admin.config</c> alone, as the settings are.</summary>
    public const string Letters = "letters";

    /// <summary>
    /// Every section this version knows. A file need not hold each: <see cref="Letters"/> is written only for an agency that
    /// worded a letter itself, so an import names the sections of its file (<see cref="AgencyConfigurationDocument.Sections"/>),
    /// and one that names a section the file lacks is refused.
    /// </summary>
    public static readonly IReadOnlyList<string> All = [Settings, Picklists, Roles, Letters];

    /// <summary>
    /// The permission a section needs beyond <see cref="Permissions.AdminConfig"/>, to export it or import it: the one
    /// that edits it on its own page.
    /// </summary>
    public static string? PermissionFor(string section) => section switch
    {
        Picklists => Abstractions.Permissions.AdminPicklists,
        Roles => Abstractions.Permissions.AdminRoles,
        _ => null,
    };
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

        // Never imported, but shown beside the agency's own: held to the bounds the settings are.
        RuleFor(d => d.Inherited)
            .Must(i => i!.Count <= AgencyConfigurationDocument.MaxSettings
                && i.All(s => s is not null && !string.IsNullOrWhiteSpace(s.Key) && s.Key.Length <= 100
                    && s.Value is not null && s.Value.Length <= AgencyConfigurationDocument.MaxRawValueLength)
                && i.Select(s => s.Key).Distinct(StringComparer.Ordinal).Count() == i.Count)
            .When(d => d.Inherited is not null)
            .WithMessage($"The region's values in the file need, for each of at most {AgencyConfigurationDocument.MaxSettings}, a key of at most 100 characters named once "
                + $"and a value of at most {AgencyConfigurationDocument.MaxRawValueLength}.");

        RuleFor(d => d.Picklists)
            .NotNull()
            .When(d => d.Sections?.Contains(ConfigurationSections.Picklists) == true)
            .WithMessage("The file lists a picklists section but holds no picklists.");
        RuleFor(d => d.Picklists)
            .Must(p => p!.Count <= AgencyConfigurationDocument.MaxPicklists)
            .WithMessage($"A file can hold at most {AgencyConfigurationDocument.MaxPicklists} picklists.")
            .Must(p => p!.All(ValidPicklist))
            .WithMessage($"Each picklist needs a type of at most 100 characters and at most {AgencyConfigurationDocument.MaxPicklistItems} items, "
                + "each with a value of at most 100 characters, a label of at most 200 and an order of 0 or more, and no value twice.")
            .Must(p => p!.Select(x => x.Type?.Trim()).Distinct(StringComparer.Ordinal).Count() == p!.Count)
            .WithMessage("A picklist appears more than once in the file.")
            .When(d => d.Picklists is not null && d.Picklists.All(p => p is not null));
        RuleFor(d => d.Picklists)
            .Must(p => p!.All(x => x is not null))
            .When(d => d.Picklists is not null)
            .WithMessage("The file holds an empty picklist entry.");

        RuleFor(d => d.Roles)
            .NotNull()
            .When(d => d.Sections?.Contains(ConfigurationSections.Roles) == true)
            .WithMessage("The file lists a roles section but holds no roles.");
        RuleFor(d => d.Roles)
            .Must(r => r!.Count <= AgencyConfigurationDocument.MaxRoles)
            .WithMessage($"A file can hold at most {AgencyConfigurationDocument.MaxRoles} roles.")
            .Must(r => r!.All(x => x is not null && !string.IsNullOrWhiteSpace(x.Role) && x.Role.Length <= 100
                && x.Permissions is not null && x.Permissions.Count <= 500
                && x.Permissions.All(p => !string.IsNullOrWhiteSpace(p) && p.Length <= 100)))
            .WithMessage("Each role needs a name of at most 100 characters and a list of at most 500 permissions.")
            .Must(r => r!.Where(x => x?.Role is not null).Select(x => x.Role.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                == r!.Count(x => x?.Role is not null))
            .WithMessage("A role appears more than once in the file.")
            // What a role may be called is the import's to say, row by row; this only bounds the file.
            .Must(r => r!.All(x => x is null || (x.Name is not { Length: > 100 } && x.Description is not { Length: > 1000 } && x.BasedOn is not { Length: > 100 })))
            .WithMessage("A role's name or the role it is based on is longer than 100 characters, or its description longer than 1000.")
            .Must(r => r!.Where(x => x?.Role is not null && AgencyRoleNames.IsCustomKey(x.Role.Trim()) && !string.IsNullOrWhiteSpace(x.Name))
                .GroupBy(x => x.Name!.Trim(), StringComparer.OrdinalIgnoreCase).All(g => g.Count() == 1))
            .WithMessage("Two roles in the file have the same name.")
            .When(d => d.Roles is not null);

        RuleFor(d => d.Letters)
            .NotNull()
            .When(d => d.Sections?.Contains(ConfigurationSections.Letters) == true)
            .WithMessage("The file lists a letters section but holds no letters.");
        RuleFor(d => d.Letters)
            .Must(l => l!.Count <= AgencyConfigurationDocument.MaxLetters)
            .WithMessage($"A file can hold at most {AgencyConfigurationDocument.MaxLetters} letters.")
            .Must(l => l!.All(x => x is not null && !string.IsNullOrWhiteSpace(x.Kind) && x.Kind.Length <= 100
                && ValidLetterText(x.Opening) && ValidLetterText(x.Closing)))
            .WithMessage($"Each letter needs a kind of at most 100 characters, and an opening and a closing of at most {AgencyConfigurationDocument.MaxRawLetterTextLength} each.")
            .Must(l => l!.Where(x => x?.Kind is not null).Select(x => x.Kind.Trim()).Distinct(StringComparer.Ordinal).Count() == l!.Count(x => x?.Kind is not null))
            .WithMessage("A letter appears more than once in the file.")
            .When(d => d.Letters is not null);
    }

    private static bool ValidLetterText(string? text) => text is null || text.Length <= AgencyConfigurationDocument.MaxRawLetterTextLength;

    private static bool ValidPicklist(ExportedPicklist p) =>
        !string.IsNullOrWhiteSpace(p.Type) && p.Type.Length <= 100
        && p.Items is not null && p.Items.Count <= AgencyConfigurationDocument.MaxPicklistItems
        && p.Items.All(i => i is not null
            && !string.IsNullOrWhiteSpace(i.Value) && i.Value.Trim().Length <= 100
            && !string.IsNullOrWhiteSpace(i.Label) && i.Label.Trim().Length <= 200
            && i.SortOrder >= 0)
        && p.Items.Select(i => i.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == p.Items.Count;
}
