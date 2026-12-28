using System.Text.Json.Serialization;
using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Charges.SearchEntries;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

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
/// <param name="ChargeSearch">
/// What the agency set for finding a charge (post-MVP item 11): its shorthand lines and the charges it moved up, each charge named
/// by the state's code or by its statute and name, never by a row. The file holds the whole list: a line of the agency's the file
/// leaves out is removed, which puts a supplied shorthand it changed back as supplied.
/// </param>
/// <param name="EntryTypes">
/// The agency's "What happened?" list (roadmap 4.13, entry by type, E6): every type, on or off, matched by its key. A type of
/// the agency's that the file leaves out is left as it is.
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExportedChargeSearch? ChargeSearch = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportedEntryType>? EntryTypes = null,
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

    /// <summary>Room for every type an agency may keep, on or off.</summary>
    public const int MaxEntryTypes = ReportEntryTypes.MaxPerAgency;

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

/// <summary>The agency's shorthand lines and the charges it moved up, first place first.</summary>
public sealed record ExportedChargeSearch(IReadOnlyList<ExportedChargeShorthand>? Shorthands, IReadOnlyList<ExportedMovedUpCharge>? MovedUp);

/// <summary>One of the agency's shorthand lines: its own, or one that replaces or switches off the supplied shorthand of the same words.</summary>
/// <param name="Finds">What the words find, in order, each a statute code and section ("PC 30.04") or a state code; empty for a line that only switches a supplied shorthand off.</param>
public sealed record ExportedChargeShorthand(string Words, IReadOnlyList<string>? Finds, bool Enabled);

/// <summary>A charge the agency moved up, as its pickers tell it: by the state's code where it has one, else by its statute and name.</summary>
public sealed record ExportedMovedUpCharge(
    string OffenseName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StateCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatuteCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatuteCitation = null)
{
    /// <summary>What tells the charge (<see cref="ChargeKey"/>).</summary>
    [JsonIgnore]
    public string Key => ChargeKey.Of(StateCode, StatuteCode, StatuteCitation, OffenseName ?? string.Empty);
}

/// <summary>
/// One type of the agency's "What happened?" list in the file (roadmap 4.13, entry by type, E6), matched by <paramref name="Key"/>.
/// The name and the hint are an administrator's words on a list of choices; the file holds no record.
/// </summary>
/// <param name="Pattern">The product's pattern the type is on. It never changes: a file that names another for a key the agency has is refused for that type.</param>
/// <param name="Charges">
/// The charges the agency chose for the type, in order; left out while the type follows its state's usual charges (one of the
/// twelve defaults the agency has not set charges on).
/// </param>
public sealed record ExportedEntryType(
    string Key, string Name, string? Hint, string? Group, string Pattern, string? Kind, IReadOnlyList<string>? OpenParts,
    bool SentencesStartNarrative, bool IsActive, int SortOrder,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportedEntryTypeCharge>? Charges = null);

/// <summary>
/// A charge of a type in the file. No id means anything to another agency, so a charge is written by its state offense code
/// where it has one, else by its statute (code and section) and name, and found again in the importing agency's own catalog.
/// </summary>
public sealed record ExportedEntryTypeCharge(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DpsOffenseCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatuteCode,
    string? Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatuteCitation = null);

/// <summary>An agency's own wording of one kind of letter to a records requester; null where it uses the supplied text.</summary>
public sealed record ExportedLetterWording(string Kind, string? Opening, string? Closing);

/// <summary>The sections a document may hold.</summary>
public static class ConfigurationSections
{
    public const string Settings = "settings";
    public const string Picklists = "picklists";
    public const string Roles = "roles";

    /// <summary>The agency's shorthand for charges and the charges it moved up (post-MVP item 11).</summary>
    public const string ChargeSearch = "chargeSearch";

    /// <summary>The agency's "What happened?" list (roadmap 4.13, entry by type).</summary>
    public const string EntryTypes = "entryTypes";

    /// <summary>The wording of the letters to records requesters (roadmap 3.4): edited under <c>admin.config</c> alone, as the settings are.</summary>
    public const string Letters = "letters";

    /// <summary>
    /// Every section this version knows. A file need not hold each: <see cref="Letters"/> is written only for an agency that
    /// worded a letter itself, so an import names the sections of its file (<see cref="AgencyConfigurationDocument.Sections"/>),
    /// and one that names a section the file lacks is refused.
    /// </summary>
    public static readonly IReadOnlyList<string> All = [Settings, Picklists, Roles, ChargeSearch, EntryTypes, Letters];

    /// <summary>The section in a sentence.</summary>
    public static string Words(string section) => section switch
    {
        ChargeSearch => "charge shorthand and charges moved up",
        EntryTypes => "entry types",
        Letters => "letter wording",
        _ => section,
    };

    /// <summary>
    /// The permission a section needs beyond <see cref="Permissions.AdminConfig"/>, to export it or import it: the one
    /// that edits it on its own page.
    /// </summary>
    public static string? PermissionFor(string section) => section switch
    {
        Picklists => Abstractions.Permissions.AdminPicklists,
        Roles => Abstractions.Permissions.AdminRoles,
        ChargeSearch => Abstractions.Permissions.AdminCharges,
        // The permission that manages the list on its own page (E6).
        EntryTypes => Abstractions.Permissions.AdminPicklists,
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

        // What a line may find is the import's to say, row by row, for the state the agency will be in; this bounds the file.
        RuleFor(d => d.ChargeSearch)
            .NotNull()
            .When(d => d.Sections?.Contains(ConfigurationSections.ChargeSearch) == true)
            .WithMessage("The file lists a charge search section but holds none.");
        RuleFor(d => d.ChargeSearch)
            .Must(c => (c!.Shorthands?.Count ?? 0) <= ChargeSearchEntry.MaxShorthands && (c.MovedUp?.Count ?? 0) <= ChargeSearchEntry.MaxMovedUp)
            .WithMessage($"A file can hold at most {ChargeSearchEntry.MaxShorthands} shorthand lines and {ChargeSearchEntry.MaxMovedUp} charges moved up.")
            .Must(c => (c!.Shorthands ?? []).All(s => s is not null && ChargeShorthandRules.ValidWords(s.Words)
                && (s.Finds?.Count ?? 0) <= ChargeShorthand.MaxFinds
                && (s.Finds ?? []).All(f => f is { Length: > 0 and <= ChargeTarget.MaxLength })))
            .WithMessage($"Each shorthand needs words of at most {ChargeShorthand.MaxWordsLength} characters and at most {ChargeShorthand.MaxFinds} codes or sections, "
                + $"each of at most {ChargeTarget.MaxLength} characters.")
            .Must(c => (c!.Shorthands ?? []).Where(s => s?.Words is not null).Select(s => ChargeShorthand.Normalize(s.Words))
                .Distinct(StringComparer.Ordinal).Count() == (c.Shorthands ?? []).Count(s => s?.Words is not null))
            .WithMessage("A shorthand appears more than once in the file.")
            .Must(c => (c!.MovedUp ?? []).All(m => m is not null
                && !string.IsNullOrWhiteSpace(m.OffenseName) && m.OffenseName.Trim().Length <= ChargeSearchEntry.OffenseNameMaxLength
                && m.StateCode is not { Length: > Charge.DpsOffenseCodeLength }
                && m.StatuteCode is not { Length: > 10 } && m.StatuteCitation is not { Length: > 50 }))
            .WithMessage($"Each charge moved up needs a name of at most {ChargeSearchEntry.OffenseNameMaxLength} characters, a state code of at most "
                + $"{Charge.DpsOffenseCodeLength}, a statute code of at most 10 and a section of at most 50.")
            .Must(c => (c!.MovedUp ?? []).Where(m => m?.OffenseName is not null).Select(m => m.Key)
                .Distinct(StringComparer.Ordinal).Count() == (c.MovedUp ?? []).Count(m => m?.OffenseName is not null))
            .WithMessage("A charge moved up appears more than once in the file.")
            .When(d => d.ChargeSearch is not null);
        // What a type may say is the import's to judge, row by row; this only bounds the file.
        RuleFor(d => d.EntryTypes)
            .NotNull()
            .When(d => d.Sections?.Contains(ConfigurationSections.EntryTypes) == true)
            .WithMessage("The file lists an entryTypes section but holds no entry types.");
        RuleFor(d => d.EntryTypes)
            .Must(t => t!.Count <= AgencyConfigurationDocument.MaxEntryTypes)
            .WithMessage($"A file can hold at most {AgencyConfigurationDocument.MaxEntryTypes} entry types.")
            .Must(t => t!.All(ValidEntryType))
            .WithMessage($"Each entry type needs a key of 1 to {ReportEntryTypes.KeyMaxLength} lower-case letters, digits and hyphens, a name and a pattern of at most 100 "
                + $"characters, a hint of at most 500, an order of 0 to {ReportEntryTypes.MaxSortOrder}, at most 20 open parts and at most {ReportEntryTypes.MaxCharges} charges, each named by its state offense code or its name, of at most 200 characters.")
            .Must(t => t!.Where(x => x?.Key is not null).Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() == t!.Count(x => x?.Key is not null))
            .WithMessage("An entry type's key appears more than once in the file.")
            .When(d => d.EntryTypes is not null);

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

    private static bool ValidEntryType(ExportedEntryType t) =>
        t is not null && ReportEntryType.IsAKey(t.Key)
        && !string.IsNullOrWhiteSpace(t.Name) && t.Name.Length <= 100
        && t.Hint is not { Length: > 500 } && t.Group is not { Length: > 100 }
        && !string.IsNullOrWhiteSpace(t.Pattern) && t.Pattern.Length <= 100
        && t.Kind is not { Length: > 100 }
        && (t.OpenParts is null || (t.OpenParts.Count <= 20 && t.OpenParts.All(p => p is { Length: > 0 and <= 100 })))
        && t.SortOrder is >= 0 and <= ReportEntryTypes.MaxSortOrder
        && (t.Charges is null || (t.Charges.Count <= ReportEntryTypes.MaxCharges && t.Charges.All(c => c is not null
            && c.DpsOffenseCode is not { Length: > 200 } && c.StatuteCode is not { Length: > 200 } && c.StatuteCitation is not { Length: > 200 }
            && c.Name is not { Length: > 200 }
            // A statute code alone ("PC") is a whole code of law, not a charge.
            && !(string.IsNullOrWhiteSpace(c.DpsOffenseCode) && string.IsNullOrWhiteSpace(c.Name)))));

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
