using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Checks and look-ups shared by the field contact requests (roadmap 1.17): finding a contact as the caller may see it, and
/// turning what a form sends into what the contact keeps, against the agency's lists and the records the caller can read.
/// </summary>
internal static class FieldContactRules
{
    public const string NotFoundMessage = "Field contact not found.";

    /// <summary>
    /// The contact, tracked, when the caller can see it (their agency, the module on, the read permission and scope, its
    /// restrictions); otherwise "not found", so a contact hidden from them looks the same as none at all.
    /// </summary>
    public static async Task<FieldContact> FindAsync(
        IApplicationDbContext db, Guid id, CancellationToken cancellationToken, bool includeDeleted = false)
    {
        var query = db.FieldContacts.AsQueryable();
        if (includeDeleted)
            query = query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);
        return await query.WhereVisibleTo(db.Access).FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new InvalidOperationException(NotFoundMessage);
    }

    /// <summary>
    /// What a submitted contact of the agency needs (D7): its settings and state, its list's frisk and search actions, and, for
    /// <paramref name="contact"/>, what its linked citations and arrests settle.
    /// </summary>
    public static async Task<FieldContactSubmitRules> SubmitRulesAsync(
        IApplicationDbContext db, Guid agencyId, AgencySettings settings, CancellationToken cancellationToken, FieldContact? contact = null)
    {
        string[] values = [FieldContactActions.Frisk, FieldContactActions.SearchPerson, FieldContactActions.SearchVehicle];
        var actions = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.FieldContactAction && values.Contains(p.Value))
            .Select(p => new { p.Id, p.Value })
            .ToListAsync(cancellationToken);
        var deleted = await DeletedLinksAsync(db, contact, cancellationToken);
        var arrests = contact is { Kind: FieldContactKind.MotorVehicleStop }
            ? Linked(contact, InvolvementOwnerTypes.Arrest).Where(id => !deleted.Contains(id)).ToList()
            : [];
        return new FieldContactSubmitRules(
            FieldContactSettings.BasisRequiredKinds.FromSetting(settings.Effective(ConfigurationKeys.FieldContactBasisRequiredKinds)),
            actions.Select(a => a.Id).ToHashSet(),
            deleted)
        {
            StopCodes = settings.State.StopDataCodes,
            SearchActions = actions.Where(a => a.Value != FieldContactActions.Frisk).Select(a => a.Id).ToHashSet(),
            ChargedArrests = arrests.Count == 0 ? new HashSet<Guid>()
                : (await db.ArrestChargeLinks.AsNoTracking().Where(l => arrests.Contains(l.ArrestId)).Select(l => l.ArrestId)
                    .Distinct().ToListAsync(cancellationToken)).ToHashSet(),
        };
    }

    /// <summary>
    /// What <paramref name="contact"/> still needs before it is submitted, as far as the reader sees its ties: one hidden from them
    /// answers nothing here, or what is not asked for would say that it is there (D18). Its submission counts every tie.
    /// </summary>
    public static async Task<IReadOnlyList<string>> MissingAsync(
        IApplicationDbContext db, FieldContact contact, AgencySettings settings, CancellationToken cancellationToken)
    {
        var rules = await SubmitRulesAsync(db, contact.AgencyId, settings, cancellationToken, contact);
        var (citations, arrests) = (Linked(contact, InvolvementOwnerTypes.Citation), Linked(contact, InvolvementOwnerTypes.Arrest));
        var unanswering = new HashSet<Guid>(rules.DeletedLinks ?? new HashSet<Guid>());
        if (citations.Count > 0)
            unanswering.UnionWith(citations.Except(
                await db.Citations.AsNoTracking().WhereVisibleTo(db.Access).Where(c => citations.Contains(c.Id)).Select(c => c.Id).ToListAsync(cancellationToken)));
        if (arrests.Count > 0)
            unanswering.UnionWith(arrests.Except(
                await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access).Where(a => arrests.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken)));
        return contact.MissingForSubmit(rules with { DeletedLinks = unanswering });
    }

    private static List<Guid> Linked(FieldContact contact, string recordType) =>
        contact.Links.Where(l => l.RecordType == recordType).Select(l => l.RecordId).ToList();

    private static async Task<IReadOnlySet<Guid>> DeletedLinksAsync(IApplicationDbContext db, FieldContact? contact, CancellationToken cancellationToken)
    {
        var deleted = new HashSet<Guid>();
        if (contact is null)
            return deleted;
        // Read to decide: the contact's officer may not be one who sees deleted records, and is told only what their contact needs.
        if (Linked(contact, InvolvementOwnerTypes.Citation) is { Count: > 0 } citations)
            deleted.UnionWith((await db.Citations.AsNoTracking().ReadToDecide(db.Access)
                .Where(c => citations.Contains(c.Id) && c.IsDeleted).Select(c => new { c.Id }).ToListAsync(cancellationToken)).Select(c => c.Id));
        if (Linked(contact, InvolvementOwnerTypes.Arrest) is { Count: > 0 } arrests)
            deleted.UnionWith((await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
                .Where(a => arrests.Contains(a.Id) && a.IsDeleted).Select(a => new { a.Id }).ToListAsync(cancellationToken)).Select(a => a.Id));
        return deleted;
    }

    /// <summary>Where the contact stands after a change, for the caller's next one.</summary>
    public static FieldContactSavedDto Saved(FieldContact contact, AgencySettings settings) => new(
        contact.Id,
        contact.RecordNumber,
        contact.ContactStatus,
        contact.ReviewedAtUtc is not null,
        AwaitsReview(contact, settings),
        contact.ContentVersion);

    /// <summary>Submitted, not reviewed or deleted, and one the agency sends to its reviewers (D11, A7 c).</summary>
    public static bool AwaitsReview(FieldContact contact, AgencySettings settings) =>
        contact is { ContactStatus: FieldContactStatus.Submitted, ReviewedAtUtc: null, IsDeleted: false }
        && FieldContactReviewModes.GoesToReview(ReviewMode(settings), contact.Kind, contact.IsNotableStop);

    /// <summary><see cref="AwaitsReview(FieldContact, AgencySettings)"/> of a list row.</summary>
    public static bool AwaitsReview(FieldContactReadModel row, string reviewMode) =>
        !row.IsDeleted && row.ContactStatus == nameof(FieldContactStatus.Submitted) && row.ReviewedAtUtc is null
        && FieldContactReviewModes.GoesToReview(reviewMode, Enum.Parse<FieldContactKind>(row.Kind), row.IsNotableStop);

    /// <summary>
    /// Where a contact that is not deleted stands, the same words wherever the server writes them (the list's own are
    /// <c>standing</c> in <c>web/src/features/field-contacts/labels.ts</c>).
    /// </summary>
    public static string Standing(FieldContactStatus status, bool isReviewed, bool awaitsReview) =>
        status == FieldContactStatus.Draft ? "Draft"
        : isReviewed ? "Reviewed"
        : awaitsReview ? "Awaiting review" : "Submitted";

    /// <summary><see cref="AwaitsReview(FieldContact, AgencySettings)"/> for the database.</summary>
    public static IQueryable<FieldContactReadModel> WhereAwaitsReview(this IQueryable<FieldContactReadModel> contacts, AgencySettings settings)
    {
        var mode = ReviewMode(settings);
        var kinds = Enum.GetValues<FieldContactKind>().Where(kind => FieldContactReviewModes.GoesToReview(mode, kind, notableStop: false))
            .Select(kind => kind.ToString()).ToList();
        var notableStops = FieldContactReviewModes.GoesToReview(mode, FieldContactKind.MotorVehicleStop, notableStop: true);
        return contacts.Where(c => !c.IsDeleted && c.ContactStatus == nameof(FieldContactStatus.Submitted) && c.ReviewedAtUtc == null
            && (kinds.Contains(c.Kind) || (notableStops && c.IsNotableStop)));
    }

    /// <summary>How long the agency keeps its contacts (D19), by its settings.</summary>
    public static FieldContactRetention RetentionOf(AgencySettings settings) => new(
        FieldContactSettings.RetentionMonths(settings.Effective(ConfigurationKeys.FieldContactRetentionMonths)),
        FieldContactSettings.JuvenileRetentionMonths(settings.Effective(ConfigurationKeys.FieldContactJuvenileRetentionMonths)),
        AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)));

    /// <summary>
    /// Refuses to save a contact whose date is already past the agency's retention period (D19) and that nothing keeps: it would be on no
    /// list the moment it is saved, and a mistyped year is what most often makes one.
    /// </summary>
    public static async Task EnsureNotPastRetentionAsync(IApplicationDbContext db, FieldContact contact, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (!access.FieldContactCutoffs.IsPast(contact.ContactedAtUtc, juvenile: false))
            return;
        // A court order's mark keeps one too, as WhereNotExpired has it; only who may open such a contact gets here.
        const int courts = (int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder);
        if (await db.RestrictedRecords.AnyAsync(r => r.RecordId == contact.Id && (r.Restrictions & courts) != 0, cancellationToken))
            return;
        var today = access.FieldContactCutoffs.Today;
        if (access.FieldContactKeeping is { } keeping
            && (await keeping.LiveLinks.AnyAsync(l => l.FieldContactId == contact.Id, cancellationToken)
                || await keeping.Holds.AnyAsync(h => h.FieldContactId == contact.Id && h.ReleasedAtUtc == null && h.ReviewOn >= today, cancellationToken)))
            return;
        throw FieldContact.Invalid("The contact's date is before the time the agency keeps field contacts for. Check the year.");
    }

    public static string ReviewMode(AgencySettings settings) => FieldContactSettings.Review(settings.Effective(ConfigurationKeys.FieldContactReview));

    /// <summary>
    /// The name records on the contact that the caller is shown. Any other is on it as "someone identified, not shown to you": the
    /// view says so and gives no id, and a save that sends none back keeps it. The view and the save ask this one question.
    /// </summary>
    public static async Task<HashSet<Guid>> ShownNamesAsync(IApplicationDbContext db, FieldContact contact, CancellationToken cancellationToken)
    {
        var held = contact.Persons.Where(l => l.NameId is not null).Select(l => l.NameId!.Value).ToList();
        return held.Count == 0 || !db.Access.CanReadNames
            ? []
            : (await db.Names.AsNoTracking().Where(n => held.Contains(n.Id)).Select(n => n.Id).ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>As <see cref="ShownNamesAsync"/>, for the vehicle records.</summary>
    public static async Task<HashSet<Guid>> ShownVehiclesAsync(IApplicationDbContext db, FieldContact contact, CancellationToken cancellationToken)
    {
        var held = contact.Vehicles.Where(l => l.VehicleId is not null).Select(l => l.VehicleId!.Value).ToList();
        return held.Count == 0 || !db.Access.CanReadVehicles
            ? []
            : (await db.Vehicles.AsNoTracking().Where(v => held.Contains(v.Id)).Select(v => v.Id).ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>As <see cref="ShownNamesAsync"/>, for the place: its record when the caller is shown it, otherwise null.</summary>
    public static async Task<Location?> ShownPlaceAsync(IApplicationDbContext db, Guid? locationId, CancellationToken cancellationToken) =>
        locationId is { } held && db.Access.CanReadLocations
            ? await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == held, cancellationToken)
            : null;

    /// <summary>
    /// What the contact keeps of <paramref name="entry"/>. Each person, vehicle and place named anew is one the caller can
    /// find, taken as its record is now; one the contact already holds is kept as it is, with the copy taken then, even when
    /// its record is hidden from the caller. A picklist value already on the contact is accepted though since switched off.
    /// </summary>
    /// <param name="kept">What a victim's pseudonym on a linked incident, or on a linked arrest's or citation's, hid from the caller, which the save keeps; null for a new contact.</param>
    public static async Task<FieldContactDetails> ResolveAsync(
        IApplicationDbContext db, ITenantProvider tenant, AgencySettings settings, FieldContactEntry entry, FieldContact? existing,
        CancellationToken cancellationToken, FieldContactPseudonyms.Kept? kept = null)
    {
        kept ??= FieldContactPseudonyms.Kept.AsSent;
        await EnsureListedAsync(db, tenant.GetAgencyId(), entry, existing, cancellationToken);
        var details = new FieldContactDetails
        {
            Kind = entry.Kind,
            ReasonId = entry.ReasonId,
            ContactedAt = ContactedAt(entry, existing, settings),
            EndedAtUtc = entry.EndedAt?.UtcDateTime,
            LocationId = await PlaceAsync(db, entry.LocationId, existing?.LocationId, cancellationToken),
            LocationDetail = kept.Text(existing?.LocationDetail, entry.LocationDetail, nameof(entry.LocationDetail)),
            LegalBasis = kept.Text(existing?.LegalBasis, entry.LegalBasis, nameof(entry.LegalBasis)),
            Narrative = kept.Text(existing?.Narrative, entry.Narrative, nameof(entry.Narrative)),
            Persons = await PersonsAsync(db, tenant, entry.Persons, existing, kept, cancellationToken),
            Vehicles = await VehiclesAsync(db, tenant, entry.Vehicles, existing, kept, cancellationToken),
            Actions = entry.Actions.Select((a, i) => a with
            {
                Basis = kept.Text(existing?.Actions.FirstOrDefault(l => l.ActionId == a.ActionId)?.Basis, a.Basis,
                    $"{nameof(entry.Actions)}[{i}].{nameof(a.Basis)}"),
            }).ToList(),
        };
        if (existing is not null)
            kept.EnsureLinesKept(existing, details);
        return details;
    }

    /// <summary>The time in the agency's zone; one the change leaves as it was keeps the zone it was entered in (#196).</summary>
    private static AgencyLocalTime ContactedAt(FieldContactEntry entry, FieldContact? existing, AgencySettings settings)
    {
        var utc = entry.ContactedAt.UtcDateTime;
        if (existing is not null && existing.ContactedAtUtc == utc
            && AgencyLocalTime.FromStored(existing.ContactedAtUtc, existing.ContactedAtOffsetMinutes, existing.TimeZoneId) is { } stored)
            return stored;
        return AgencyLocalTime.FromUtc(utc, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)));
    }

    private static async Task EnsureListedAsync(
        IApplicationDbContext db, Guid agencyId, FieldContactEntry entry, FieldContact? existing, CancellationToken cancellationToken)
    {
        var ids = entry.Actions.Select(a => a.ActionId).ToHashSet();
        if (entry.ReasonId is { } reason)
            ids.Add(reason);
        if (ids.Count == 0)
            return;
        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && ids.Contains(p.Id))
            .Select(p => new { p.Id, p.PicklistType, p.IsActive })
            .ToListAsync(cancellationToken);

        void Check(Guid id, string type, string what, bool kept)
        {
            var item = items.FirstOrDefault(i => i.Id == id && i.PicklistType == type)
                ?? throw FieldContact.Invalid($"{what} is not one of the agency's choices.");
            if (!item.IsActive && !kept)
                throw FieldContact.Invalid($"{what} is no longer offered by the agency.");
        }

        if (entry.ReasonId is { } reasonId)
            Check(reasonId, PicklistTypes.FieldContactReason, "The reason", existing?.ReasonId == reasonId);
        foreach (var action in entry.Actions)
            Check(action.ActionId, PicklistTypes.FieldContactAction, "An action", existing?.Actions.Any(a => a.ActionId == action.ActionId) == true);
    }

    public static async Task<Guid> PlaceAsync(IApplicationDbContext db, Guid? entered, Guid? current, CancellationToken cancellationToken)
    {
        if (entered is { } same && same == current)
            return same;
        if (entered is null)
        {
            // The place of the contact is shown to whoever reads the location index; a user who does not is never asked for it.
            return current is { } held && await ShownPlaceAsync(db, held, cancellationToken) is null
                ? held
                : throw FieldContact.Invalid("The place of the contact is required.");
        }
        if (!db.Access.CanReadLocations)
            throw new UnauthorizedAccessException("Choosing the place of a contact needs permission to read the location index.");
        return await db.Locations.AnyAsync(l => l.Id == entered, cancellationToken)
            ? entered.Value
            : throw new InvalidOperationException("Location not found.");
    }

    /// <summary>
    /// The persons as the contact keeps them. A line is the one <see cref="FieldContactPersonEntry.LineId"/> names, or, when
    /// none is named, the one that already names the same record. It keeps its copy while its name record is unchanged.
    /// </summary>
    private static async Task<IReadOnlyList<FieldContactPersonInput>> PersonsAsync(
        IApplicationDbContext db, ITenantProvider tenant, IReadOnlyList<FieldContactPersonEntry> entries, FieldContact? existing,
        FieldContactPseudonyms.Kept kept, CancellationToken cancellationToken)
    {
        var lines = existing?.Persons ?? [];
        var shown = existing is null ? [] : await ShownNamesAsync(db, existing, cancellationToken);
        shown.ExceptWith(kept.HiddenNameIds);
        var claimed = entries.Where(e => e.LineId is not null).Select(e => e.LineId!.Value).ToHashSet();

        FieldContactPerson? Unclaimed(Guid nameId) => lines.FirstOrDefault(l => l.NameId == nameId && !claimed.Contains(l.Id));

        var people = new List<FieldContactPersonInput>();
        foreach (var entry in entries)
        {
            var line = entry.LineId is { } lineId
                ? lines.FirstOrDefault(l => l.Id == lineId) ?? throw FieldContact.Invalid(StaleLineMessage)
                : entry.NameId is { } named ? Unclaimed(named) : null;

            var (nameId, copy) = (line?.NameId, line?.Snapshot);
            if (entry.NameId is null)
            {
                // Not identified, or no longer: unless the line holds a name the caller was not shown, or a copy whose name
                // record is gone (A5), which are kept.
                if (nameId is { } identified && shown.Contains(identified))
                    (nameId, copy) = (null, null);
            }
            else if (entry.NameId != nameId)
            {
                if (!db.Access.CanReadNames)
                    throw new UnauthorizedAccessException("Identifying a person on a contact needs permission to read the name index.");
                // A name merged since the caller found it is the record it was merged into, which may be on the contact already.
                var name = await ActiveNames.FindAsync(db, entry.NameId.Value, tenant.GetJurisdictionId(), cancellationToken)
                    ?? throw new InvalidOperationException("Name record not found.");
                line ??= Unclaimed(name.Id);
                if (line is null || line.NameId != name.Id)
                {
                    if (name.NameType == NameTypes.Business)
                        throw FieldContact.Invalid("A business cannot be a person on a contact.");
                    copy = await ReportPersonRules.CaptureAsync(db, name, tenant.GetUserId(), cancellationToken);
                }
                else
                {
                    copy = line.Snapshot;
                }
                nameId = name.Id;
            }

            if (line is not null)
                claimed.Add(line.Id);
            people.Add(new FieldContactPersonInput
            {
                LineId = line?.Id,
                Role = entry.Role,
                NameId = nameId,
                Snapshot = copy,
                EstimatedAgeLow = entry.EstimatedAgeLow,
                EstimatedAgeHigh = entry.EstimatedAgeHigh,
                DescriptionAtTime = kept.Text(line?.DescriptionAtTime, entry.DescriptionAtTime,
                    $"{nameof(FieldContactEntry.Persons)}[{people.Count}].{nameof(entry.DescriptionAtTime)}"),
                VehicleNumber = entry.VehicleNumber,
            });
        }
        return people;
    }

    /// <summary>The vehicles as the contact keeps them, by the rules <see cref="PersonsAsync"/> keeps the persons by.</summary>
    public static async Task<IReadOnlyList<FieldContactVehicleInput>> VehiclesAsync(
        IApplicationDbContext db, ITenantProvider tenant, IReadOnlyList<FieldContactVehicleEntry> entries, FieldContact? existing,
        FieldContactPseudonyms.Kept kept, CancellationToken cancellationToken)
    {
        var lines = existing?.Vehicles ?? [];
        var shown = existing is null ? [] : await ShownVehiclesAsync(db, existing, cancellationToken);
        var claimed = entries.Where(e => e.LineId is not null).Select(e => e.LineId!.Value).ToHashSet();

        var vehicles = new List<FieldContactVehicleInput>();
        foreach (var entry in entries)
        {
            var line = entry.LineId is { } lineId
                ? lines.FirstOrDefault(l => l.Id == lineId) ?? throw FieldContact.Invalid(StaleLineMessage)
                : entry.VehicleId is { } named ? lines.FirstOrDefault(l => l.VehicleId == named && !claimed.Contains(l.Id)) : null;

            var (vehicleId, copy) = (line?.VehicleId, line?.Snapshot);
            var held = line is not null && (kept.Holds(line)
                || (entry is { VehicleWithheld: true, VehicleId: null } && string.IsNullOrWhiteSpace(entry.PlateNumber)));
            if (entry.VehicleId is null)
            {
                if (!held && vehicleId is { } known && shown.Contains(known))
                    (vehicleId, copy) = (null, null);
            }
            else if (entry.VehicleId != vehicleId)
            {
                if (!db.Access.CanReadVehicles)
                    throw new UnauthorizedAccessException("Choosing a vehicle's record for a contact needs permission to read the vehicle index.");
                var jurisdictionId = tenant.GetJurisdictionId();
                // Tracked and touched, so a delete (1.9 D19) or the loss of its last identifier (1.9 D1) saved meanwhile makes this
                // a conflict, as a report's link does.
                var vehicle = await db.Vehicles.Include(v => v.Plates)
                    .FirstOrDefaultAsync(v => v.Id == entry.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken)
                    ?? throw new InvalidOperationException("Vehicle not found.");
                if (!vehicle.IsIdentified && await VehicleRules.IsOnAReportAsync(db, vehicle.Id, existing?.Id, cancellationToken))
                    throw FieldContact.Invalid("Nothing identifies this vehicle (no VIN, plate or owner-applied number), so it belongs to one "
                        + "report. Describe it on this contact instead.");
                db.TouchConcurrencyToken(vehicle);
                vehicleId = vehicle.Id;
                var zoneOf = await VehicleRules.RecordingZonesAsync(db, [vehicle], cancellationToken);
                copy = ReportVehicleSnapshot.Of(vehicle, PlateSeen(vehicle, entry, zoneOf), tenant.GetUserId());
            }

            if (line is not null)
                claimed.Add(line.Id);
            vehicles.Add(new FieldContactVehicleInput
            {
                LineId = line?.Id,
                VehicleId = vehicleId,
                Snapshot = copy,
                PlateNumber = held ? line!.PlateNumber : entry.PlateNumber,
                PlateStateCode = held ? line!.PlateStateCode : entry.PlateStateCode,
                Description = kept.Text(line?.Description, entry.Description,
                    $"{nameof(FieldContactEntry.Vehicles)}[{vehicles.Count}].{nameof(entry.Description)}"),
            });
        }
        return vehicles;
    }

    /// <summary>The record's plate the officer saw, or its current one when they gave none; null when the plate seen is not the record's.</summary>
    private static VehiclePlate? PlateSeen(
        Vehicle vehicle, FieldContactVehicleEntry entry, Func<Guid, TimeZoneInfo> zoneOf)
    {
        if (VehicleNumbers.NormalizePlate(entry.PlateNumber) is not { } seen)
            return vehicle.GetCurrentPlates(zoneOf).FirstOrDefault();
        var state = entry.PlateStateCode?.Trim();
        return vehicle.Plates.Where(p => p.Number == seen
                && (string.IsNullOrEmpty(state) || string.Equals(p.StateCode, state, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.IsCurrent)
            .FirstOrDefault();
    }

    private const string StaleLineMessage = "A line to keep is not on the contact. Reload it and try again.";
}
