using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Restrictions;

/// <summary>
/// Carries a record's restrictions onto a field contact made from it (roadmap 1.17, amendment A9): "Record stop data" on a
/// restricted citation or arrest would otherwise put the same people and place on an open contact.
/// </summary>
internal static class RestrictionCopy
{
    /// <summary>
    /// Adds the source record's active Sensitive and Internal ledger entries and its access list to the caller's pending save,
    /// on <paramref name="contact"/>, which the same save creates: the restriction stamper writes the contact's flags and its
    /// access-list grants in that transaction, so the contact is never committed open. Adds nothing for an unmarked source.
    /// </summary>
    /// <remarks>
    /// <para>The caller must be able to see the source, which is "not found" otherwise (D17). Each entry stays the decision of
    /// whoever took it on the source (who applied it, who listed whom), as a unit's default does; the audit rows are the
    /// caller's. Later changes to either record's restrictions are not mirrored.</para>
    /// <para>A copied list lets its people past what the source carries and nothing more (<see cref="RecordAccessListEntry.CopyTo"/>):
    /// a contact with a juvenile on it, made from a citation that is only Sensitive, stays closed to them unless they qualify.</para>
    /// <para>Juvenile is not copied: the stamper works it out from the contact's own people. A seal is a court's and cannot be
    /// copied, so nothing is made from a sealed record, nor from one held for a court order or under an order of
    /// nondisclosure.</para>
    /// </remarks>
    public static async Task AddToAsync(
        IApplicationDbContext db, string sourceType, Guid sourceId, FieldContact contact, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var source = await RestrictableRecords.FindAsync(db, sourceType, sourceId, cancellationToken);
        if (source.AgencyId != contact.AgencyId)
            throw new InvalidOperationException("A field contact takes the restrictions of a record of its own agency only.");
        var carried = await RestrictableRecords.FlagsAsync(db, source.Id, cancellationToken);
        if (carried.HasFlag(RecordRestrictions.Sealed))
            throw new DomainException("record.sealed", "This record is sealed, so no field contact can be made from it.");
        if (carried.HasFlag(RecordRestrictions.HeldForCourtOrder))
            throw new DomainException("record.held", "This record is held for a court order, so no field contact can be made from it.");
        // The mark is the order's, on the records it lists: a contact made afterwards would carry the person without it, and
        // nothing would lift a copied one (roadmap 1.20; 3.3 D15).
        if (carried.HasFlag(RecordRestrictions.Nondisclosed))
            throw new DomainException("record.nondisclosed", "This record is under a court order restricting its disclosure, so no field contact can be made from it.");

        var applied = await db.RecordRestrictionLedger.AsNoTracking()
            .Where(r => r.RecordId == source.Id && r.AgencyId == source.AgencyId && r.LiftedAtUtc == null)
            .OrderBy(r => r.AppliedAtUtc)
            .ToListAsync(cancellationToken);
        if (applied.Count == 0)
            return;
        // A list exists only while a person's restriction is on its record, so it is read only here.
        var now = DateTime.UtcNow;
        var listed = (await db.RecordAccessListEntries.AsNoTracking()
                .Where(e => e.RecordId == source.Id && e.AgencyId == source.AgencyId)
                .ToListAsync(cancellationToken))
            .Select(e => e.CopyTo(RestrictableRecordTypes.FieldContact, contact.Id, carried, now))
            .OfType<RecordAccessListEntry>()
            .ToList();

        var noun = RestrictableRecordTypes.Noun(source.RecordType);
        // The contact's number is given as it is written; its rows name it by id.
        var target = new RestrictableRecord(RestrictableRecordTypes.FieldContact, contact.Id, contact.JurisdictionId, contact.AgencyId, null);
        foreach (var from in applied)
        {
            var entry = RecordRestriction.Apply(contact.JurisdictionId, contact.AgencyId, RestrictableRecordTypes.FieldContact, contact.Id,
                from.Flag, Reason(noun, from.Reason), from.AppliedBy, now);
            db.RecordRestrictionLedger.Add(entry);
            db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(target, "RecordRestrictionApplied",
                $"The field contact was marked {from.Flag} at its creation, as the {noun} it was made from is.",
                new { restriction = from.Flag.ToString(), computed = false, ledgerEntryId = entry.Id, copied = true, appliedBy = from.AppliedBy }, userId, now));
        }
        if (listed.Count == 0)
            return;
        db.RecordAccessListEntries.AddRange(listed);
        db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(target, "RecordAccessListChanged",
            $"The field contact was given the access list of the {noun} it was made from.",
            new
            {
                usersAdded = listed.Where(e => e.UserId is not null).Select(e => e.UserId),
                usersRemoved = Array.Empty<Guid>(),
                unitsAdded = listed.Where(e => e.UnitId is not null).Select(e => e.UnitId),
                unitsRemoved = Array.Empty<Guid>(),
            }, userId, now));
    }

    /// <summary>The source's reason, saying where it came from (not by number: a reader of the contact may not read the source), cut to the ledger's length.</summary>
    private static string Reason(string noun, string reason)
    {
        var text = $"Copied from the {noun} this contact was made from: {reason}";
        return text.Length <= RecordRestriction.ReasonMaxLength ? text : text[..(RecordRestriction.ReasonMaxLength - 1)] + "…";
    }
}
