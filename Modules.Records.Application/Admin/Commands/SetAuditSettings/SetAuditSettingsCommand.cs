using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Admin.Commands.SetAuditSettings;

/// <summary>
/// Changes the agency's audit settings (roadmap 1.4, D6 and D20; <c>Documents/specs/1.4-complete-audit.md</c>): how long its
/// access entries are kept, whether removing them is suspended, whether successful reference reads are recorded, and how many
/// different identifiers each user may look up in an hour (PR 6b2). A value left null is kept as it is.
/// </summary>
/// <remarks>
/// The only writer of the <see cref="SettingScope.Audit"/> settings: the agency settings commands, an import and setup refuse
/// them, whatever the caller holds. It needs <see cref="Permissions.AuditManage"/>, which Command does not hold by default (CJIS
/// AU-9(4)). Each attempt is an audit-read row, and each change a change row on the setting, both shown only to audit managers
/// (D20), so someone whose use of the system is looked into does not learn from the log that removing entries was suspended.
/// </remarks>
[RequiresPermission(Permissions.AuditManage)]
[PrivilegedFunction]
[Audited(AuditKind.AuditRead)]
public sealed record SetAuditSettingsCommand(
    int? AccessRetentionDays = null,
    bool? PurgeSuspended = null,
    bool? RecordReferenceReads = null,
    int? IdentifierLookupsPerHour = null) : IRequest<AuditSettings>
{
    /// <summary>The settings this command changes, with their values as stored.</summary>
    internal IEnumerable<(string Key, string Value)> Changes()
    {
        if (AccessRetentionDays is { } days)
            yield return (ConfigurationKeys.AuditAccessRetentionDays, days.ToString(CultureInfo.InvariantCulture));
        if (PurgeSuspended is { } suspended)
            yield return (ConfigurationKeys.AuditPurgeSuspended, AuditSettingValues.Of(suspended));
        if (RecordReferenceReads is { } references)
            yield return (ConfigurationKeys.AuditRecordReferenceReads, AuditSettingValues.Of(references));
        if (IdentifierLookupsPerHour is { } lookups)
            yield return (ConfigurationKeys.AuditIdentifierLookupsPerHour, lookups.ToString(CultureInfo.InvariantCulture));
    }
}

public sealed class SetAuditSettingsCommandValidator : AbstractValidator<SetAuditSettingsCommand>
{
    public SetAuditSettingsCommandValidator()
    {
        RuleFor(x => x)
            .Must(x => x.Changes().Any())
            .OverridePropertyName("Settings")
            .WithMessage("Give at least one audit setting to change.");

        // The catalog's range: never under the CJIS minimum of a year (AU-11).
        RuleFor(x => x.AccessRetentionDays)
            .Custom((days, context) =>
            {
                if (days is { } value
                    && SettingsCatalog.Get(ConfigurationKeys.AuditAccessRetentionDays).Validate(value.ToString(CultureInfo.InvariantCulture)) is { } error)
                    context.AddFailure(nameof(SetAuditSettingsCommand.AccessRetentionDays), error);
            });

        RuleFor(x => x.IdentifierLookupsPerHour)
            .Custom((lookups, context) =>
            {
                if (lookups is { } value
                    && SettingsCatalog.Get(ConfigurationKeys.AuditIdentifierLookupsPerHour).Validate(value.ToString(CultureInfo.InvariantCulture)) is { } error)
                    context.AddFailure(nameof(SetAuditSettingsCommand.IdentifierLookupsPerHour), error);
            });
    }
}

public sealed class SetAuditSettingsHandler(IApplicationDbContext db, ITenantProvider tenant, Common.Audit.AuditReferenceReadCache referenceReads)
    : IRequestHandler<SetAuditSettingsCommand, AuditSettings>
{
    public async Task<AuditSettings> Handle(SetAuditSettingsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        var changes = request.Changes().ToList();
        var keys = changes.Select(c => c.Key).ToList();

        // A reset row too: the unique index on (JurisdictionId, AgencyId, Key) still holds it, so it is restored rather than
        // a second one added, as the agency settings command does.
        var rows = await db.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .ToListAsync(cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);

        foreach (var (key, value) in changes)
        {
            var canonical = SettingsCatalog.Get(key).Canonical(value);
            var row = rows.Where(c => c.Key == key).OrderBy(c => c.IsDeleted).FirstOrDefault();
            if (row is { IsDeleted: false })
            {
                if (!string.Equals(row.Value, canonical, StringComparison.Ordinal))
                    row.Update(canonical);
                continue;
            }

            // Unset: the value it already follows (its default) changes nothing, so nothing is stored or recorded.
            if (string.Equals(settings.Effective(key), canonical, StringComparison.Ordinal))
                continue;
            if (row is not null)
                row.RestoreWith(canonical, tenant.GetUserId());
            else
                db.AgencyConfigurations.Add(new AgencyConfiguration(jurisdictionId, agencyId, key, canonical));
        }

        await db.SaveChangesAsync(cancellationToken);
        // The pipeline reads AuditRecordReferenceReads from a cache: the next reference read follows the change.
        referenceReads.Invalidate(agencyId);
        return await AuditSettings.ReadAsync(db, agencyId, cancellationToken);
    }
}
