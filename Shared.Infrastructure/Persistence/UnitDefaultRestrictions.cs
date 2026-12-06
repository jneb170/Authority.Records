using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Applies an owning unit's default restriction to each incident, arrest and citation a save creates (roadmap 1.3, PR 4c):
/// a unit whose <see cref="OrgUnit.DefaultRestriction"/> is Sensitive or Internal restricts every record created with it as
/// the owning unit, through the ledger, with the unit on the record's access list, so the unit's members keep sight of it.
/// It adds the ledger entry, the list entry and their change rows to the creating save, before it is written: the
/// restriction stamper then sets the record's flags in the same transaction, so the record is never committed unrestricted.
/// </summary>
/// <remarks>
/// Only at creation: a record moved to the unit later (<c>SetRecordOwningUnitCommand</c>) is not restricted by the move, and
/// one moved away keeps its restriction; a person marks or lifts it as for any record. The units are read past the query
/// filters, since the owning unit was stamped from the saving user's own agency.
/// </remarks>
internal static class UnitDefaultRestrictions
{
    public static async Task ApplyAsync(DbContext db, Guid? userId, CancellationToken cancellationToken)
    {
        var created = db.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .Select(entity => entity switch
            {
                Incident x => (Record: (AggregateRoot)x, Type: RestrictableRecordTypes.Incident, Owned: (IUnitOwned)x),
                Arrest x => (Record: (AggregateRoot)x, Type: RestrictableRecordTypes.Arrest, Owned: (IUnitOwned)x),
                Citation x => (Record: (AggregateRoot)x, Type: RestrictableRecordTypes.Citation, Owned: (IUnitOwned)x),
                _ => default,
            })
            .Where(r => r.Record is not null && r.Owned.OwningUnitId is not null)
            .ToList();
        if (created.Count == 0)
            return;

        var unitIds = created.Select(r => r.Owned.OwningUnitId!.Value).Distinct().ToList();
        var units = await db.Set<OrgUnit>().IgnoreQueryFilters().AsNoTracking()
            .Where(u => unitIds.Contains(u.Id) && u.DefaultRestriction != RecordRestrictions.None)
            .Select(u => new { u.Id, u.JurisdictionId, u.AgencyId, u.Name, u.DefaultRestriction, u.DefaultRestrictionReason })
            .ToDictionaryAsync(u => u.Id, cancellationToken);
        if (units.Count == 0)
            return;

        var now = DateTime.UtcNow;
        foreach (var (record, type, owned) in created)
        {
            if (!units.TryGetValue(owned.OwningUnitId!.Value, out var unit) || unit.AgencyId != owned.AgencyId)
                continue;

            // The user whose save creates the record applies the unit's default; a save with none (never seen: the owning
            // unit is stamped from the saving user) falls back to the record's author, and fails rather than leave it open.
            var appliedBy = userId is { } user && user != Guid.Empty ? user
                : record.CreatedBy != Guid.Empty ? record.CreatedBy
                : throw new InvalidOperationException(
                    $"A {type.ToLowerInvariant()} of a unit whose records are {unit.DefaultRestriction} from their creation was created with no user.");

            var reason = $"Default of unit {unit.Name}: {unit.DefaultRestrictionReason}";
            if (reason.Length > RecordRestriction.ReasonMaxLength)
                reason = reason[..(RecordRestriction.ReasonMaxLength - 1)] + "…";

            var entry = RecordRestriction.Apply(unit.JurisdictionId, unit.AgencyId, type, record.Id, unit.DefaultRestriction, reason, appliedBy, now);
            db.Set<RecordRestriction>().Add(entry);
            db.Set<RecordAccessListEntry>().Add(
                RecordAccessListEntry.ForUnit(unit.JurisdictionId, unit.AgencyId, type, record.Id, unit.Id, appliedBy, now));

            // The reason stays in the ledger, as for a restriction a person applies; the rows name the category and the unit.
            var noun = type.ToLowerInvariant();
            db.Set<AuditLogReadModel>().Add(ChangeRow(unit.JurisdictionId, unit.AgencyId, type, record.Id, appliedBy, now,
                "RecordRestrictionApplied",
                $"The {noun} was marked {unit.DefaultRestriction} at its creation: its owning unit's records are {unit.DefaultRestriction} from their creation.",
                new { restriction = unit.DefaultRestriction.ToString(), computed = false, ledgerEntryId = entry.Id, unitDefault = true, unitId = unit.Id }));
            db.Set<AuditLogReadModel>().Add(ChangeRow(unit.JurisdictionId, unit.AgencyId, type, record.Id, appliedBy, now,
                "RecordAccessListChanged",
                $"The {noun}'s access list changed: its owning unit was added with the unit's default restriction.",
                new { usersAdded = Array.Empty<Guid>(), usersRemoved = Array.Empty<Guid>(), unitsAdded = new[] { unit.Id }, unitsRemoved = Array.Empty<Guid>() }));
        }
    }

    private static AuditLogReadModel ChangeRow(
        Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, Guid userId, DateTime now, string action, string message, object payload) =>
        AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Change,
            ActionType = action,
            EventType = action,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = now,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            Source = AuditSources.System,
            // A new record's number is given as it is written; the row names it by id.
            Subjects = [new AuditSubject(recordType, recordId, null)],
            Message = message,
            Payload = System.Text.Json.JsonSerializer.Serialize(payload),
        }, userDisplayName: null);
}
