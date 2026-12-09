using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Admin;

/// <summary>The stored values of the audit log's yes-or-no settings (<see cref="ConfigurationKeys.AuditPurgeSuspended"/>, <see cref="ConfigurationKeys.AuditRecordReferenceReads"/>).</summary>
public static class AuditSettingValues
{
    public const string True = "true";
    public const string False = "false";

    public static readonly IReadOnlyList<string> TrueOrFalse = [True, False];

    public static string Of(bool value) => value ? True : False;

    /// <summary>" True " as "true"; anything that is not true or false stays as it is, trimmed, for the setting's check to refuse.</summary>
    public static string Canonical(string value)
    {
        var trimmed = value.Trim();
        return bool.TryParse(trimmed, out var parsed) ? Of(parsed) : trimmed;
    }
}

/// <summary>
/// An agency's audit settings as the application uses them (roadmap 1.4, D6 and D20; <c>Documents/specs/1.4-complete-audit.md</c>),
/// resolved through <see cref="SettingsCatalog"/>: a stored value the catalog refuses (a retention under the CJIS floor
/// written straight into the table) reads as the default. They are <see cref="SettingScope.Audit"/> settings, written only by
/// <c>SetAuditSettingsCommand</c>.
/// </summary>
/// <param name="AccessRetentionDays">How long the agency's access rows are kept, in days; never under a year.</param>
/// <param name="PurgeSuspended">While true, none of the agency's access rows is purged.</param>
/// <param name="RecordReferenceReads">Whether successful reference reads are recorded as well (CJIS AU-12 b).</param>
/// <param name="IdentifierLookupsPerHour">How many different identifiers each user may look up in the audit log in an hour
/// (roadmap 1.4 PR 6b2); 0 turns the lookup off.</param>
public sealed record AuditSettings(
    int AccessRetentionDays,
    bool PurgeSuspended,
    bool RecordReferenceReads,
    int IdentifierLookupsPerHour = ConfigurationKeys.DefaultAuditIdentifierLookupsPerHour)
{
    /// <summary>The keys of the audit settings, in the order they are shown.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        ConfigurationKeys.AuditAccessRetentionDays,
        ConfigurationKeys.AuditPurgeSuspended,
        ConfigurationKeys.AuditRecordReferenceReads,
        ConfigurationKeys.AuditIdentifierLookupsPerHour,
    ];

    public static async Task<AuditSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        From(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));

    public static AuditSettings From(AgencySettings settings) => new(
        settings.EffectiveInt(ConfigurationKeys.AuditAccessRetentionDays),
        settings.Effective(ConfigurationKeys.AuditPurgeSuspended) == AuditSettingValues.True,
        settings.Effective(ConfigurationKeys.AuditRecordReferenceReads) == AuditSettingValues.True,
        settings.EffectiveInt(ConfigurationKeys.AuditIdentifierLookupsPerHour));
}
