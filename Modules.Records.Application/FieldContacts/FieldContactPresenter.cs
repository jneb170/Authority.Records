using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Turns contacts the caller may see into what they are shown (roadmap 1.17): everyone on a contact only in its own view, one
/// person in every row (D9), records of the other indices and the linked reports only as the caller may see those, and a
/// pseudonym victim of a linked incident, or of a linked arrest's or citation's, by the pseudonym (<see cref="FieldContactPseudonyms"/>).
/// </summary>
public sealed partial class FieldContactPresenter(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users)
{
    /// <summary>The contact's own view.</summary>
    /// <param name="contact">One the caller may see, read with everything on it.</param>
    /// <param name="queue">The list of the retention queue the contact is opened from (<c>ReadExpired</c>, <c>ReadHeld</c>), where no step of its own is offered.</param>
    internal async Task<FieldContactDto> ViewAsync(FieldContact contact, CancellationToken cancellationToken, FieldContactRetentionView? queue = null)
    {
        var settings = await AgencySettings.ReadAsync(db, contact.AgencyId, cancellationToken);
        var incidents = await FieldContactPseudonyms.IncidentsOfAsync(db, contact, cancellationToken);
        var pseudonyms = await ScreenPseudonyms.LoadAsync(db, currentUser, incidents, cancellationToken);
        var screen = pseudonyms.For(incidents);
        var names = await FieldContactRules.ShownNamesAsync(db, contact, cancellationToken);
        var vehicles = await FieldContactRules.ShownVehiclesAsync(db, contact, cancellationToken);
        var place = await FieldContactRules.ShownPlaceAsync(db, contact.LocationId, cancellationToken);
        var placeWords = await ScreenPseudonyms.ForPlacesAsync(db, currentUser, place is null ? [] : new[] { place }, cancellationToken);
        var address = await ScreenPseudonyms.ForCopiedAddressesAsync(db, currentUser,
            contact.Persons.Select(p => (p.NameId, p.Snapshot?.Address)), cancellationToken);
        var officers = await OfficersOfRecordReader.ForFieldContactsAsync(db, [contact.Id], cancellationToken);
        var labels = await LabelsAsync(contact.Persons.Where(p => p.Snapshot is not null)
            .SelectMany(p => GetReportPersonsHandler.SnapshotPicklistIds(p.Snapshot!))
            .Concat(contact.Actions.Select(a => a.ActionId))
            .Concat(contact.ReasonId is { } reason ? [reason] : []), cancellationToken);
        var userNames = await users.GetNamesInJurisdictionAsync(
            new[] { contact.CreatedBy, contact.SubmittedByUserId, contact.ReviewedByUserId, contact.DeletedBy }.OfType<Guid>().Distinct().ToList(),
            contact.JurisdictionId, cancellationToken);
        string? UserName(Guid? id) => id is { } user ? userNames.GetValueOrDefault(user) : null;

        var detail = screen.Text(contact.LocationDetail);
        var basis = screen.Text(contact.LegalBasis);
        var narrative = screen.Text(contact.Narrative);
        var steps = queue is not null ? new FieldContactStepsDto() : await StepsAsync(contact, settings, cancellationToken);
        var contactedAt = ContactedAt(contact.ContactedAtUtc, contact.ContactedAtOffsetMinutes);
        return new FieldContactDto
        {
            Id = contact.Id,
            RecordNumber = contact.RecordNumber,
            Kind = contact.Kind,
            Status = contact.ContactStatus,
            IsReviewed = contact.ReviewedAtUtc is not null,
            AwaitsReview = FieldContactRules.AwaitsReview(contact, settings),
            ReasonId = contact.ReasonId,
            Reason = Label(labels, contact.ReasonId),
            ContactedAt = contactedAt,
            EndedAt = contact.EndedAtUtc is { } ended ? EndedAt(ended, contact) : null,
            TimeZoneId = contact.TimeZoneId,
            LocationId = place?.Id,
            LocationHidden = contact.LocationId is not null && place is null,
            // Shown even where it is a hidden victim's home, as an incident's own location is (ScreenPseudonyms), but for their name in
            // it (PlaceWords): it is where the contact happened. Their address in a text or on someone else's copy is withheld.
            Place = LocationAddressText.Format(place, placeWords),
            LocationDetail = detail,
            LegalBasis = basis,
            Narrative = narrative,
            TextWithheld = detail != contact.LocationDetail || basis != contact.LegalBasis || narrative != contact.Narrative,
            StopData = settings.State.StopDataCodes is null ? null : await StopDataOfAsync(contact, screen, cancellationToken),
            Missing = contact is { IsDeleted: false, ContactStatus: FieldContactStatus.Draft }
                ? await FieldContactRules.MissingAsync(db, contact, settings, cancellationToken)
                : [],
            Persons = contact.Persons.OrderBy(p => p.Sequence)
                .Select(p => PersonOf(p, contact, names, labels, screen, address, DateOnly.FromDateTime(contactedAt.DateTime))).ToList(),
            Vehicles = await VehiclesOfAsync(contact, vehicles, screen, cancellationToken),
            Actions = contact.Actions.OrderBy(a => a.Sequence).Select(a =>
            {
                var item = labels.GetValueOrDefault(a.ActionId);
                var shown = screen.Text(a.Basis);
                return new FieldContactActionDto(a.ActionId, item.Value ?? string.Empty, item.Label ?? string.Empty, shown, shown != a.Basis);
            }).ToList(),
            Officers = officers.GetValueOrDefault(contact.Id) ?? [],
            Links = await LinksOfAsync(contact, pseudonyms, steps, cancellationToken),
            SubmittedAtUtc = contact.SubmittedAtUtc,
            SubmittedBy = UserName(contact.SubmittedByUserId),
            ReviewedAtUtc = contact.ReviewedAtUtc,
            ReviewedBy = UserName(contact.ReviewedByUserId),
            ReturnReason = screen.Text(contact.ReturnReason),
            OwningUnitId = contact.OwningUnitId,
            CreatedAtUtc = contact.CreatedAt,
            CreatedBy = UserName(contact.CreatedBy),
            IsDeleted = contact.IsDeleted,
            DeletedAtUtc = contact.DeletedAtUtc,
            DeletedBy = UserName(contact.DeletedBy),
            DeleteReason = screen.Text(contact.DeleteReason),
            IsLocked = contact.IsLocked,
            LockedByUserId = contact.IsLocked ? contact.LockedByUserId : null,
            Version = contact.ContentVersion,
            Steps = steps,
            Retention = await RetentionOfAsync(contact, queue == FieldContactRetentionView.Expired, settings, screen, cancellationToken),
            Areas = await ReportAreaReader.OfReportAsync(db, FieldContact.RecordType, contact.Id, cancellationToken),
        };
    }

    private async Task<FieldContactStopDataDto?> StopDataOfAsync(FieldContact contact, ScreenSubstitution screen, CancellationToken cancellationToken)
    {
        if (contact.StopData is not { } recorded)
            return null;
        var shown = recorded with { ContrabandDescription = screen.Text(recorded.ContrabandDescription), OffenseText = screen.Text(recorded.OffenseText) };
        var charge = recorded.OffenseChargeId is { } id
            ? await db.Charges.AsNoTracking().Where(c => c.Id == id).Select(c => new { c.StatuteCitation, c.OffenseName }).FirstOrDefaultAsync(cancellationToken)
            : null;
        return new FieldContactStopDataDto(shown,
            charge is null ? null : string.IsNullOrWhiteSpace(charge.StatuteCitation) ? charge.OffenseName : $"{charge.StatuteCitation} {charge.OffenseName}",
            shown != recorded);
    }

    private async Task<FieldContactStepsDto> StepsAsync(FieldContact contact, AgencySettings settings, CancellationToken cancellationToken)
    {
        var authority = await FieldContactAuthority.OfAsync(db, currentUser, tenant.GetUserId(), contact, cancellationToken);
        Task<bool> Holds(string permission) =>
            RecordScopeCheck.HoldsForAsync(db, currentUser, permission, RecordTarget.FieldContact(contact.Id), cancellationToken);
        return authority.Steps(settings, await Holds(Permissions.FieldContactWrite), await Holds(Permissions.FieldContactDelete));
    }

    private FieldContactPersonDto PersonOf(
        FieldContactPerson person, FieldContact contact, HashSet<Guid> shownNames,
        Dictionary<Guid, (string? Value, string? Label)> labels, ScreenSubstitution screen, Func<Guid?, string?, string?, string?> address, DateOnly on)
    {
        var shown = FieldContactPseudonyms.ShownAs(screen, person);
        var hide = shown is { Hide: true };
        var nameId = !hide && person.NameId is { } id && shownNames.Contains(id) ? id : (Guid?)null;
        var description = screen.Text(person.DescriptionAtTime);
        var copy = person.Snapshot is { } s
            // The copy is the contact's own, for whoever reads the contact; the index's record number only where the record is shown.
            ? GetReportPersonsHandler.Screen(GetReportPersonsHandler.ToDto(s, i => Label(labels, i), nameId is not null, hiddenRecordNumber: null), screen, shown)
            : null;
        var vehicle = person.InVehicleLineId is { } line ? contact.Vehicles.FirstOrDefault(v => v.Id == line)?.Sequence : null;
        return new FieldContactPersonDto
        {
            LineId = person.Id,
            Role = person.Role,
            NameId = nameId,
            NameHidden = person.NameId is not null && nameId is null,
            Snapshot = copy is null ? null : copy with { Address = address(person.NameId, person.Snapshot!.Address, copy.Address) },
            Age = PersonAge.On(person.Snapshot?.DateOfBirth, on.ToDateTime(TimeOnly.MinValue)),
            EstimatedAgeLow = person.EstimatedAgeLow,
            EstimatedAgeHigh = person.EstimatedAgeHigh,
            DescriptionAtTime = description,
            DescriptionWithheld = description != person.DescriptionAtTime,
            VehicleNumber = vehicle,
            Pseudonym = shown?.PseudonymShown,
            NameWithheld = hide,
        };
    }

    private async Task<IReadOnlyList<FieldContactVehicleDto>> VehiclesOfAsync(
        FieldContact contact, HashSet<Guid> shownVehicles, ScreenSubstitution screen, CancellationToken cancellationToken)
    {
        // The copy is of the vehicle index, so it goes with that index's permission, as a report's vehicles do; the plate and the
        // description are what the officer saw.
        var copies = db.Access.CanReadVehicles ? contact.Vehicles.Where(v => v.Snapshot is not null).Select(v => v.Snapshot!).ToList() : [];
        var label = await VehicleRules.LabelsAsync(db, contact.AgencyId, copies.SelectMany(c => new (string, string?)[]
        {
            (PicklistTypes.VehicleMake, c.MakeCode), (PicklistTypes.VehicleStyle, c.StyleCode), (PicklistTypes.VehicleColor, c.PrimaryColorCode),
            (PicklistTypes.VehicleColor, c.SecondaryColorCode), (PicklistTypes.VehicleType, c.VehicleTypeCode),
        }), cancellationToken);
        return contact.Vehicles.OrderBy(v => v.Sequence).Select(v =>
        {
            var hide = FieldContactPseudonyms.HidesVehicle(screen, contact.Persons, v);
            var vehicleId = !hide && v.VehicleId is { } id && shownVehicles.Contains(id) ? id : (Guid?)null;
            var description = screen.Text(v.Description);
            return new FieldContactVehicleDto
            {
                LineId = v.Id,
                VehicleId = vehicleId,
                VehicleHidden = v.VehicleId is not null && vehicleId is null,
                VehicleWithheld = hide,
                PlateNumber = hide ? null : v.PlateNumber,
                PlateStateCode = hide ? null : v.PlateStateCode,
                Description = description,
                DescriptionWithheld = description != v.Description,
                Snapshot = v.Snapshot is { } c && db.Access.CanReadVehicles
                    ? new FieldContactVehicleCopyDto(
                        hide ? null : c.Vin, c.ModelYear, label(PicklistTypes.VehicleMake, c.MakeCode) ?? c.MakeCode, c.Model ?? c.ModelCode,
                        label(PicklistTypes.VehicleStyle, c.StyleCode) ?? c.StyleCode,
                        label(PicklistTypes.VehicleColor, c.PrimaryColorCode) ?? c.PrimaryColorCode,
                        label(PicklistTypes.VehicleColor, c.SecondaryColorCode) ?? c.SecondaryColorCode,
                        label(PicklistTypes.VehicleType, c.VehicleTypeCode) ?? c.VehicleTypeCode,
                        hide ? null : c.OwnerAppliedNumberAsMarked, screen.Text(c.Features), vehicleId is null ? null : c.SourceRecordNumber, c.CopiedAtUtc)
                    : null,
            };
        }).ToList();
    }

    /// <summary>
    /// The ties to records the caller can see (D8). One to a deleted record is there for those who may see that type's deleted
    /// records (1.3 D30), and, without its number, for whoever could read it before and may take the tie away.
    /// </summary>
    private async Task<IReadOnlyList<FieldContactLinkDto>> LinksOfAsync(
        FieldContact contact, ScreenPseudonyms pseudonyms, FieldContactStepsDto steps, CancellationToken cancellationToken)
    {
        if (contact.Links.Count == 0)
            return [];
        List<Guid> Of(string type) => contact.Links.Where(l => l.RecordType == type).Select(l => l.RecordId).ToList();
        var (incidents, arrests, citations) =
            (Of(InvolvementOwnerTypes.Incident), Of(InvolvementOwnerTypes.Arrest), Of(InvolvementOwnerTypes.Citation));
        var found = new Dictionary<(string, Guid), (long RecordNumber, string Number, bool IsDeleted)>();
        if (incidents.Count > 0)
            foreach (var r in await db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(db.Access).Where(i => incidents.Contains(i.Id))
                         .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum, i.IsDeleted }).ToListAsync(cancellationToken))
                found[(InvolvementOwnerTypes.Incident, r.Id)] = (r.RecordNumber, r.IncidentNum, r.IsDeleted);
        if (arrests.Count > 0)
            foreach (var r in await db.Arrests.AsNoTracking().WhereReadableDeletedOrNot(db.Access).Where(a => arrests.Contains(a.Id))
                         .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum, a.IsDeleted }).ToListAsync(cancellationToken))
                found[(InvolvementOwnerTypes.Arrest, r.Id)] = (r.RecordNumber, r.ArrestNum, r.IsDeleted);
        if (citations.Count > 0)
            foreach (var r in await db.Citations.AsNoTracking().WhereReadableDeletedOrNot(db.Access).Where(c => citations.Contains(c.Id))
                         .Select(c => new { c.Id, c.RecordNumber, c.CitationNum, c.IsDeleted }).ToListAsync(cancellationToken))
                found[(InvolvementOwnerTypes.Citation, r.Id)] = (r.RecordNumber, r.CitationNum, r.IsDeleted);

        var held = await FieldContactPseudonyms.HeldTiesAsync(db, pseudonyms, contact, cancellationToken);
        bool Numbered(FieldContactLink l) => !found[(l.RecordType, l.RecordId)].IsDeleted || db.Access.CanSeeDeletedOwner(l.RecordType);
        bool MayTakeAway(FieldContactLink l) =>
            (l.RecordType == InvolvementOwnerTypes.Incident ? steps.LinkIncident : steps.LinkCitationOrArrest).Allowed;
        return contact.Links.Where(l => found.ContainsKey((l.RecordType, l.RecordId)) && (Numbered(l) || MayTakeAway(l))).OrderBy(l => l.LinkedAtUtc).Select(l =>
        {
            var record = found[(l.RecordType, l.RecordId)];
            var numbered = Numbered(l);
            return new FieldContactLinkDto(l.RecordType, l.RecordId, numbered ? record.RecordNumber : null, numbered ? record.Number : null,
                record.IsDeleted, l.LinkedAtUtc,
                held.Contains((l.RecordType, l.RecordId)));
        }).ToList();
    }

    /// <summary>
    /// The rows of a list, in its order, one person on each (D9): the first on the contact, by the copy the contact keeps, or the
    /// one the list is about.
    /// </summary>
    /// <param name="rows">Rows the caller may see (<c>WhereVisibleTo</c>), or the retention queue's (<paramref name="queue"/>).</param>
    /// <param name="about">
    /// For a list about people (a search by a person, a name's own contacts): each contact's line that a row names, by the
    /// contact's id. A contact missing here is shown without anyone, never with someone the list is not about.
    /// </param>
    /// <param name="asRecorded">For a file that replaces a victim's name itself: the names as recorded, and none noted as shown.</param>
    /// <param name="queue">The list of the retention queue the rows are of (<c>ReadExpired</c>, <c>ReadHeld</c>), which is read past what the caller sees elsewhere.</param>
    internal async Task<IReadOnlyList<FieldContactListItemDto>> RowsAsync(
        IReadOnlyList<FieldContactReadModel> rows, CancellationToken cancellationToken, IReadOnlyDictionary<Guid, Guid>? about = null,
        bool asRecorded = false, FieldContactRetentionView? queue = null)
    {
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToList();
        var access = db.Access;
        var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        var reviewMode = FieldContactRules.ReviewMode(settings);
        var stopReasons = settings.State.StopDataCodes?.Reasons ?? [];
        var labels = await LabelsAsync(rows.Select(r => r.ReasonId).OfType<Guid>(), cancellationToken);
        var officers = await OfficersOfRecordReader.ForFieldContactsAsync(db, ids, cancellationToken);

        // Through the contact's own filters again, deleted ones included for those who list them. A two-argument SelectMany
        // keeps the queries free of APPLY, which SQLite can't run.
        var contacts = (queue switch
            {
                FieldContactRetentionView.Expired => db.FieldContacts.AsNoTracking().ReadExpired(access),
                FieldContactRetentionView.Held => db.FieldContacts.AsNoTracking().ReadHeld(access),
                _ => db.FieldContacts.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(access),
            })
            .Where(c => ids.Contains(c.Id));
        var people = contacts.SelectMany(c => c.Persons, (c, p) => p);
        var lines = about?.Values.ToList();
        var named = await (lines is null ? people.Where(p => p.Sequence == 1) : people.Where(p => lines.Contains(p.Id)))
            .ToDictionaryAsync(p => p.FieldContactId, cancellationToken);
        // Under the incidents its own view is shown under (FieldContactPseudonyms.IncidentsOfAsync).
        var incidents = await PrintPseudonyms.IncidentsOfContactsAsync(db, asRecorded ? [] : ids, cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, incidents.Values.SelectMany(i => i).Cast<Guid?>(), cancellationToken);

        var placeIds = rows.Select(r => r.LocationId).OfType<Guid>().Distinct().ToList();
        var places = placeIds.Count == 0 || !access.CanReadLocations
            ? []
            : await db.Locations.AsNoTracking().Where(l => placeIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        var placeWords = asRecorded ? PlaceWords.AsRecorded : await ScreenPseudonyms.ForPlacesAsync(db, currentUser, places.Values, cancellationToken);

        return rows.Select(r => new FieldContactListItemDto
        {
            Id = r.Id,
            RecordNumber = r.RecordNumber,
            Kind = Enum.Parse<FieldContactKind>(r.Kind),
            ReasonId = stopReasons.Any(c => c.Code == r.StopReason) ? null : r.ReasonId,
            Reason = StopDataCodes.Label(stopReasons, r.StopReason) ?? Label(labels, r.ReasonId),
            StopReason = stopReasons.Any(c => c.Code == r.StopReason) ? r.StopReason : null,
            Status = Enum.Parse<FieldContactStatus>(r.ContactStatus),
            IsReviewed = r.ReviewedAtUtc is not null,
            AwaitsReview = FieldContactRules.AwaitsReview(r, reviewMode),
            ContactedAt = ContactedAt(r.ContactedAtUtc, r.ContactedAtOffsetMinutes),
            Place = r.LocationId is { } place ? LocationAddressText.Format(places.GetValueOrDefault(place), placeWords) : null,
            Person = named.TryGetValue(r.Id, out var person) ? RowPerson(person, screens.For(incidents.GetValueOrDefault(r.Id, []).Cast<Guid?>())) : null,
            Officer = officers.GetValueOrDefault(r.Id)?.FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Reporting)?.Name,
            SubmittedAtUtc = r.SubmittedAtUtc,
            IsDeleted = r.IsDeleted,
            IsLocked = r.IsLocked,
            LockedByUserId = r.LockedByUserId,
        }).ToList();
    }

    private static FieldContactRowPersonDto RowPerson(FieldContactPerson person, ScreenSubstitution screen)
    {
        var shown = FieldContactPseudonyms.ShownAs(screen, person);
        var name = shown is { Hide: true } ? shown.NameCell
            : person.Snapshot is { } copy ? GetReportPersonsHandler.DisplayName(copy.NameType, copy.LastOrBusinessName, copy.FirstName, copy.MiddleName)
            : null;
        return new FieldContactRowPersonDto(person.Role, name, shown?.PseudonymShown, shown is { Hide: true });
    }

    private async Task<Dictionary<Guid, (string? Value, string? Label)>> LabelsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Distinct().ToList();
        return wanted.Count == 0
            ? []
            : (await db.PicklistItems.AsNoTracking().Where(p => wanted.Contains(p.Id)).Select(p => new { p.Id, p.Value, p.Label })
                .ToListAsync(cancellationToken)).ToDictionary(p => p.Id, p => ((string?)p.Value, (string?)p.Label));
    }

    private static string? Label(Dictionary<Guid, (string? Value, string? Label)> labels, Guid? id) =>
        id is { } item ? labels.GetValueOrDefault(item).Label : null;

    private static DateTimeOffset ContactedAt(DateTime utc, short offsetMinutes) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(TimeSpan.FromMinutes(offsetMinutes));

    /// <summary>The end in the contact's zone; its offset can differ from the beginning's when the clocks changed between.</summary>
    private static DateTimeOffset EndedAt(DateTime utc, FieldContact contact) => ContactedAt(utc,
        AgencyTimeZone.TryFind(contact.TimeZoneId, out var zone) ? AgencyLocalTime.FromUtc(utc, zone).OffsetMinutes : contact.ContactedAtOffsetMinutes);
}
