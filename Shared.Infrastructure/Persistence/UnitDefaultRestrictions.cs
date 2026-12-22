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
/// Applies an owning unit's default restriction to each incident, arrest, citation and field contact a save creates (roadmap 1.3, PR 4c):
/// a unit whose <see cref="OrgUnit.DefaultRestriction"/> is Sensitive or Internal restricts every record created with it as
/// the owning unit, through the ledger, with the unit on the record's access list for that category only
/// (<see cref="RecordAccessListEntry.LimitedTo"/>), so the unit's members keep sight of it unless it also carries a
/// restriction they do not qualify for (a juvenile subject).
/// It adds the ledger entry, the list entry and their change rows to the creating save, before it is written: the
/// restriction stamper then sets the record's flags in the same transaction, so the record is never committed unrestricted.
/// </summary>
/// <remarks>
/// Only at creation: a record moved to the unit later (<c>SetRecordOwningUnitCommand</c>) is not restricted by the move, and
/// one moved away keeps its restriction; a person marks or lifts it as for any record. The units are read past the query
/// filters, since the owning unit was stamped from the saving user's own agency.
/// <para>
/// A record the same save already restricts for the unit's category (a contact made from a restricted record, roadmap 1.17,
/// A9) keeps the list that came with it: the unit's default adds neither a second entry, which the ledger refuses, nor the
/// unit, whom nobody chose to let past that decision.
/// </para>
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
                FieldContact x => (Record: (AggregateRoot)x, Type: RestrictableRecordTypes.FieldContact, Owned: (IUnitOwned)x),
                _ => default,
            })
            .Where(r => r.Record is not null && r.Owned.OwningUnitId is not null)
            .ToList();
        if (created.Count == 0)
            return;

        var unitIds = created.Select(r => r.Owned.OwningUnitId!.Value).Distinct().ToList();
        var units = await db.Set<OrgUnit>().IgnoreQueryFilters().AsNoTracking()
            .Where(u => unitIds.Contains(u.Id) && u.DefaultRestriction != RecordRestrictions.None)
            .Select(u => new { u.Id, u.JurisdictionId, u.AgencyId, u.Name, u.DefaultRestriction, u.DefaultRestrictionReason, u.DefaultRestrictionSetBy })
            .ToDictionaryAsync(u => u.Id, cancellationToken);
        if (units.Count == 0)
            return;

        var pendingLedger = db.ChangeTracker.Entries<RecordRestriction>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).Where(r => r.IsActive).Select(r => (r.RecordId, r.Flag)).ToHashSet();
        var pendingUnits = db.ChangeTracker.Entries<RecordAccessListEntry>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).Where(l => l.UnitId is not null).ToDictionary(l => (l.RecordId, l.UnitId!.Value));

        var now = DateTime.UtcNow;
        foreach (var (record, type, owned) in created)
        {
            if (!units.TryGetValue(owned.OwningUnitId!.Value, out var unit))
                continue;
            // Never reached (the owning unit is stamped from the saving user's own agency); refused rather than left open.
            if (unit.AgencyId != owned.AgencyId)
                throw new InvalidOperationException($"A {RestrictableRecordTypes.Noun(type)} was given another agency's unit as its owning unit.");
            if (pendingLedger.Contains((record.Id, unit.DefaultRestriction)))
                continue;

            // Whoever set the unit's default applied it, since the decision was theirs (the command always records them); the
            // rows are by the user whose save creates the record, none for a save without one. Neither known: refused rather
            // than leave the record open (never reached: a default is always set by a user).
            var appliedBy = unit.DefaultRestrictionSetBy is { } setBy && setBy != Guid.Empty ? setBy
                : userId is { } user && user != Guid.Empty ? user
                : throw new InvalidOperationException(
                    $"A {RestrictableRecordTypes.Noun(type)} of a unit whose records are {unit.DefaultRestriction} from their creation was created with no user.");
            var savedBy = userId is { } saver && saver != Guid.Empty ? saver : (Guid?)null;

            // The unit's name (100) and reason (300) always fit the ledger's 500 characters.
            var reason = $"Default of unit {unit.Name}: {unit.DefaultRestrictionReason}";

            var entry = RecordRestriction.Apply(unit.JurisdictionId, unit.AgencyId, type, record.Id, unit.DefaultRestriction, reason, appliedBy, now);
            db.Set<RecordRestriction>().Add(entry);
            // Past the default's own category only: a juvenile arrestee, or a category a person adds later, still keeps the
            // record from members who do not qualify for it (security review: an entry for every category would have shown
            // the unit's members its juvenile arrests).
            var listed = pendingUnits.GetValueOrDefault((record.Id, unit.Id));
            if (listed is not null)
                listed.AlsoPast(unit.DefaultRestriction);
            else
                db.Set<RecordAccessListEntry>().Add(RecordAccessListEntry.ForUnitDefault(
                    unit.JurisdictionId, unit.AgencyId, type, record.Id, unit.Id, unit.DefaultRestriction, appliedBy, now));

            // The reason stays in the ledger, as for a restriction a person applies; the rows name the category and the unit.
            var noun = RestrictableRecordTypes.Noun(type);
            db.Set<AuditLogReadModel>().Add(ChangeRow(unit.JurisdictionId, unit.AgencyId, type, record.Id, savedBy, now,
                "RecordRestrictionApplied",
                $"The {noun} was marked {unit.DefaultRestriction} at its creation: its owning unit's records are {unit.DefaultRestriction} from their creation.",
                new { restriction = unit.DefaultRestriction.ToString(), computed = false, ledgerEntryId = entry.Id, unitDefault = true, unitId = unit.Id, defaultSetBy = appliedBy }));
            if (listed is not null)
                continue;
            db.Set<AuditLogReadModel>().Add(ChangeRow(unit.JurisdictionId, unit.AgencyId, type, record.Id, savedBy, now,
                "RecordAccessListChanged",
                $"The {noun}'s access list changed: its owning unit was added with the unit's default restriction.",
                new { usersAdded = Array.Empty<Guid>(), usersRemoved = Array.Empty<Guid>(), unitsAdded = new[] { unit.Id }, unitsRemoved = Array.Empty<Guid>() }));
        }
    }

    private static AuditLogReadModel ChangeRow(
        Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, Guid? userId, DateTime now, string action, string message, object payload) =>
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
