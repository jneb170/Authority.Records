using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Officers;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts.Commands;

// Stop data (roadmap 1.17 PR 5): the answers a state asks about a motor vehicle stop, on the stop itself (A2), and the stop
// recorded from the citation or arrest it led to (A5). Only the agency's state decides whether there is any (A3). As with the
// contact's other writes, nothing the request says of the driver is on its audit row.

/// <summary>
/// Records or changes a stop's data, the whole of it, under the lock, by whoever may change the contact now (D10). A submitted
/// stop stays complete, and a result that contradicts a linked citation or arrest is refused (A8).
/// </summary>
/// <param name="ExpectedVersion">As <see cref="UpdateFieldContactCommand"/>'s.</param>
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record RecordStopDataCommand(
    Guid FieldContactId,
    [property: AuditRedact(AuditMask.Omit)] FieldContactStopData StopData,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null,
    Guid? ExpectedVersion = null) : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(RecordStopDataCommand)} {{ FieldContactId = {FieldContactId} }}";
}

/// <summary>
/// "Record stop data" on a citation or an arrest (D14, A5): makes the motor vehicle stop it came from, linked to it and with its
/// stop data, and submits it when nothing is missing. The new stop takes the record's restrictions (A9). Refused when a stop is
/// already recorded for the record (<see cref="StopRecords.ExistsCode"/>), so that no stop is counted twice.
/// </summary>
/// <param name="RecordType"><c>Citation</c> or <c>Arrest</c>.</param>
[CreatesRecord]
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change)]
public sealed record RecordStopContactCommand(
    string RecordType,
    Guid RecordId,
    [property: AuditRedact(AuditMask.Omit)] StopContactEntry Details) : IRequest<StopContactSavedDto>, IRateLimitedCommand, IAuditSubjectSource
{
    /// <summary>The record the stop is made from; the new stop is named by its own rows.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => StopRecords.Subject(RecordType, RecordId);
    public override string ToString() => $"{nameof(RecordStopContactCommand)} {{ RecordType = {RecordType}, RecordId = {RecordId} }}";
}

/// <summary>
/// Ties a citation or an arrest to a stop already recorded, by the stop's number (A5): a passenger's citation, or the arrest and
/// the citation of one stop. Who may is <see cref="LinkFieldContactCommand"/>'s rule. Takes the stop's lock for the change when
/// nobody holds it, since the user works on the other record's screen.
/// </summary>
/// <param name="RecordType"><c>Citation</c> or <c>Arrest</c>.</param>
/// <param name="StopNumber">The record number of the motor vehicle stop.</param>
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change)]
public sealed record LinkStopContactCommand(
    string RecordType,
    Guid RecordId,
    long StopNumber,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null) : IRequest<StopContactSavedDto>, ITargetsRecords, IAuditSubjectSource
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.ByNumber(RestrictableRecordTypes.FieldContact, StopNumber)];

    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [.. StopRecords.Subject(RecordType, RecordId), AuditSubject.ByNumber(AuditSubjects.FieldContact, StopNumber)];
    public override string ToString() => $"{nameof(LinkStopContactCommand)} {{ RecordType = {RecordType}, RecordId = {RecordId}, StopNumber = {StopNumber} }}";
}

/// <summary>What the request can check of the answers; the contact checks each code against the state's set and the answers against each other.</summary>
public sealed class FieldContactStopDataValidator : AbstractValidator<FieldContactStopData>
{
    public FieldContactStopDataValidator()
    {
        RuleFor(x => x.PlaceKind).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.RaceOrEthnicity).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.RaceOrEthnicitySource).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.Gender).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.Reason).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.SearchReason).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.ContrabandKind).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.ContrabandDescription).MaximumLength(FieldContactStopData.DescriptionMaxLength);
        RuleFor(x => x.Result).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.ArrestBasis).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.OffenseChargeId).NotEqual(Guid.Empty).WithMessage("The offense charged is not in the agency's charge catalog.");
        RuleFor(x => x.OffenseText).MaximumLength(FieldContactStopData.DescriptionMaxLength);
        RuleFor(x => x.InjuryTo).MaximumLength(FieldContactStopData.CodeMaxLength);
    }
}

public sealed class RecordStopDataCommandValidator : AbstractValidator<RecordStopDataCommand>
{
    public RecordStopDataCommandValidator()
    {
        RuleFor(x => x.FieldContactId).NotEmpty();
        RuleFor(x => x.StopData).NotNull().SetValidator(new FieldContactStopDataValidator());
        RuleFor(x => x.Reason).MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class RecordStopContactCommandValidator : AbstractValidator<RecordStopContactCommand>
{
    public RecordStopContactCommandValidator()
    {
        RuleFor(x => x.RecordType).Must(StopRecords.MayComeFromStop).WithMessage(StopRecords.RecordTypeMessage);
        RuleFor(x => x.RecordId).NotEmpty();
        RuleFor(x => x.Details).NotNull();
        // Named as the caller sends them, which is beside each other and not within "Details".
        When(x => x.Details is not null, () =>
        {
            RuleFor(x => x.Details.StopData).NotNull().WithMessage("Give the stop data.")
                .SetValidator(new FieldContactStopDataValidator()).OverridePropertyName(nameof(StopContactEntry.StopData));
            RuleFor(x => x.Details.ContactedAt).NotEqual(default(DateTimeOffset)).WithMessage("The date and time of the stop are not valid.")
                .OverridePropertyName(nameof(StopContactEntry.ContactedAt));
            RuleFor(x => x.Details.EndedAt).GreaterThanOrEqualTo(x => x.Details.ContactedAt)
                .When(x => x.Details.EndedAt is not null && x.Details.ContactedAt is not null)
                .WithMessage("The stop cannot end before it began.").OverridePropertyName(nameof(StopContactEntry.EndedAt));
            RuleFor(x => x.Details.LocationId).NotEqual(Guid.Empty).WithMessage("The place of the stop is not known.")
                .OverridePropertyName(nameof(StopContactEntry.LocationId));
            RuleFor(x => x.Details.LocationDetail).MaximumLength(FieldContact.LocationDetailMaxLength).OverridePropertyName(nameof(StopContactEntry.LocationDetail));
            RuleFor(x => x.Details.LegalBasis).MaximumLength(FieldContact.LegalBasisMaxLength).OverridePropertyName(nameof(StopContactEntry.LegalBasis));
            RuleFor(x => x.Details.Narrative).MaximumLength(FieldContact.NarrativeMaxLength).OverridePropertyName(nameof(StopContactEntry.Narrative));
            RuleFor(x => x.Details.Vehicle!).SetValidator(new FieldContactVehicleEntryValidator()).When(x => x.Details.Vehicle is not null)
                .OverridePropertyName(nameof(StopContactEntry.Vehicle));
        });
    }
}

public sealed class LinkStopContactCommandValidator : AbstractValidator<LinkStopContactCommand>
{
    public LinkStopContactCommandValidator()
    {
        RuleFor(x => x.RecordType).Must(StopRecords.MayComeFromStop).WithMessage(StopRecords.RecordTypeMessage);
        RuleFor(x => x.RecordId).NotEmpty();
        RuleFor(x => x.StopNumber).GreaterThan(0).WithMessage("Give the number of the stop.");
        RuleFor(x => x.Reason).MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class RecordStopDataHandler(FieldContactServices services) : IRequestHandler<RecordStopDataCommand, FieldContactSavedDto>
{
    public async Task<FieldContactSavedDto> Handle(RecordStopDataCommand request, CancellationToken cancellationToken)
    {
        var (contact, authority) = await services.FindAsync(request.FieldContactId, request.ExpectedVersion, cancellationToken);
        authority.EnsureMayChange(request.Reason);
        var settings = await services.SettingsAsync(contact, cancellationToken);
        var answers = await FieldContactPseudonyms.KeepHiddenAsync(services.Db, services.CurrentUser, contact, request.StopData, cancellationToken);
        await StopRecords.EnsureChargeAsync(services.Db, contact.AgencyId, answers, contact.StopData, cancellationToken);
        if (contact.RecordStopData(answers, await services.RulesAsync(contact, settings, cancellationToken), request.Reason, services.Modification))
            await services.Db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, settings);
    }
}

/// <summary>The two ways a citation or an arrest gets its stop (A5). The record itself is not changed by either.</summary>
public sealed class StopContactHandlers(FieldContactServices services, OfficersOfRecordWriter officers, IUserOrganization organization) :
    IRequestHandler<RecordStopContactCommand, StopContactSavedDto>,
    IRequestHandler<LinkStopContactCommand, StopContactSavedDto>
{
    public async Task<StopContactSavedDto> Handle(RecordStopContactCommand request, CancellationToken cancellationToken)
    {
        var (db, me) = (services.Db, services.Tenant.GetUserId());
        var source = await StopSource.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, source.AgencyId, cancellationToken);
        if (settings.State.StopDataCodes is null)
            throw FieldContact.Invalid(StopRecords.NotAskedMessage);
        await StopRecords.HoldForStopAsync(db, source.RecordType, source.Id, stopId: null, cancellationToken);
        await StopRecords.EnsureChargeAsync(db, source.AgencyId, request.Details.StopData, stored: null, cancellationToken);

        var contact = new FieldContactFactory().Create(
            services.Tenant.GetJurisdictionId(), source.AgencyId, await DetailsAsync(source, request.Details, settings, cancellationToken), me);
        contact.AcquireLock(services.Modification, await LockTimeoutResolver.ResolveAsync(db, source.AgencyId, cancellationToken));
        contact.AddLink(source.RecordType, source.Id, reason: null, services.Modification);
        var rules = await services.RulesAsync(contact, settings, cancellationToken);
        contact.RecordStopData(request.Details.StopData, rules, reason: null, services.Modification);
        var missing = contact.MissingForSubmit(rules);

        // The stop belongs to its reporting officer's unit (D1); the save stamps the recorder's where that officer has none.
        if (source.OfficerUserId is { } arresting && organization.For(source.AgencyId, arresting).PrimaryUnitId is { } unit)
            ((IUnitOwned)contact).StampOwningUnit(unit);
        db.FieldContacts.Add(contact);
        await officers.NameFirstAsync(db, contact, officers: null, cancellationToken);
        await RestrictionCopy.AddToAsync(db, source.RecordType, source.Id, contact, me, cancellationToken);
        if (source.OfficerUserId is { } officer && officer != me)
        {
            // Another officer is named in a save of its own, once the stop's restrictions are stored and it can be told whether
            // they may see it; and before it is submitted, after which its reporting officer stays (D11). From the first save on,
            // a caller who goes away does not leave the stop half done.
            await db.SaveChangesAsync(cancellationToken);
            cancellationToken = CancellationToken.None;
            await NameReportingOfficerAsync(contact, officer, me, cancellationToken);
        }
        if (missing.Count == 0)
            contact.Submit(rules, services.Modification);
        contact.ReleaseLock(services.Modification);
        await db.SaveChangesAsync(cancellationToken);
        return new StopContactSavedDto(FieldContactRules.Saved(contact, settings), missing);
    }

    /// <summary>
    /// The arrest's arresting officer made the stop (A5). One who cannot be named (they left the agency, or may not work on field
    /// contacts or see this one) leaves the user recording it as its reporting officer, for a reviewer to change.
    /// </summary>
    private async Task NameReportingOfficerAsync(FieldContact contact, Guid officer, Guid me, CancellationToken cancellationToken)
    {
        try
        {
            await officers.SetAsync(services.Db, contact, [new OfficerChoice(OfficerOfRecordRoles.Reporting, officer)],
                () => contact.NoteOfficersChanged(officer, me, reason: null, services.Modification), mayBecomeJuvenile: false, cancellationToken);
        }
        catch (DomainException refused) when (refused.Code.StartsWith("officers.", StringComparison.Ordinal))
        {
            // Refused before anything was written.
        }
    }

    /// <summary>What the stop is made of: what the user gave, and otherwise what the record says of its driver, vehicle, place and time.</summary>
    private async Task<FieldContactDetails> DetailsAsync(
        StopSource source, StopContactEntry entry, AgencySettings settings, CancellationToken cancellationToken)
    {
        var db = services.Db;
        var vehicle = entry.Vehicle ?? await source.VehicleAsync(db, cancellationToken);
        var vehicles = vehicle is null ? [] : await FieldContactRules.VehiclesAsync(
            db, services.Tenant, [vehicle with { LineId = null }], existing: null, FieldContactPseudonyms.Kept.AsSent, cancellationToken);
        return new FieldContactDetails
        {
            Kind = FieldContactKind.MotorVehicleStop,
            ContactedAt = entry.ContactedAt is { } given
                ? AgencyLocalTime.FromUtc(given.UtcDateTime, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)))
                : source.At ?? throw FieldContact.Invalid($"The time of day of the {source.Noun} is not known. Give the time of the stop."),
            EndedAtUtc = entry.EndedAt?.UtcDateTime,
            LocationId = entry.LocationId is { } place && place != source.LocationId
                ? await FieldContactRules.PlaceAsync(db, place, current: null, cancellationToken)
                : source.LocationId ?? throw FieldContact.Invalid($"The {source.Noun} has no place. Give the place of the stop."),
            LocationDetail = entry.LocationDetail,
            LegalBasis = entry.LegalBasis,
            Narrative = entry.Narrative,
            Persons = [await DriverAsync(source, vehicles.Count > 0 ? 1 : null, cancellationToken)],
            Vehicles = vehicles,
        };
    }

    /// <summary>
    /// The defendant or arrestee as the driver: the record's name record and the record's own copy of the person, taken for the
    /// same event. Both, so that what makes the record a juvenile one by the person's age makes the stop one (D15), also when the
    /// user may not read the name index: the stop then names someone they are not shown, as the record does. The driver's race or
    /// ethnicity for the stop data never comes from either.
    /// </summary>
    private async Task<FieldContactPersonInput> DriverAsync(StopSource source, int? vehicleNumber, CancellationToken cancellationToken)
    {
        var (db, me) = (services.Db, services.Tenant.GetUserId());
        // A person typed on the record without a name record is its copy alone.
        var name = source.NameId is { } held
            ? await ActiveNames.FindAsync(db, held, services.Tenant.GetJurisdictionId(), cancellationToken, keptOnRecord: true)
            : null;
        var copy = await source.PersonAsync(db, me, cancellationToken);
        if (copy is null)
        {
            if (source.NameId is not { } named)
                throw FieldContact.Invalid($"The {source.Noun} names nobody yet. Add the person to it first.");
            // A record with no copy of its own: the name record is copied, for a user who reads it.
            var read = db.Access.CanReadNames
                ? await ActiveNames.FindAsync(db, named, services.Tenant.GetJurisdictionId(), cancellationToken)
                : null;
            copy = read is null
                ? throw FieldContact.Invalid($"The person on the {source.Noun} is not shown to you, so you cannot record its stop.")
                : await ReportPersonRules.CaptureAsync(db, read, me, cancellationToken);
        }
        if (copy.IsBusiness || name?.NameType == NameTypes.Business)
            throw FieldContact.Invalid($"The {source.Noun} names a business, which cannot be the driver of a stop.");
        return new FieldContactPersonInput { Role = FieldContactPersonRole.Driver, NameId = name?.Id, Snapshot = copy, VehicleNumber = vehicleNumber };
    }

    public async Task<StopContactSavedDto> Handle(LinkStopContactCommand request, CancellationToken cancellationToken)
    {
        var db = services.Db;
        var source = await StopSource.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);
        var id = await db.FieldContacts.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(c => c.RecordNumber == request.StopNumber).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(FieldContactRules.NotFoundMessage);
        var (contact, authority) = await services.FindAsync(id, expectedVersion: null, cancellationToken);
        if (contact.Kind != FieldContactKind.MotorVehicleStop)
            throw FieldContact.Invalid($"Field contact {contact.RecordNumber} is not a motor vehicle stop.");
        authority.EnsureMayLink(source.RecordType, request.Reason);

        var settings = await services.SettingsAsync(contact, cancellationToken);
        if (!contact.Links.Any(l => l.RecordType == source.RecordType && l.RecordId == source.Id))
        {
            await StopRecords.HoldForStopAsync(db, source.RecordType, source.Id, contact.Id, cancellationToken);
            var held = contact.IsLocked && contact.LockedByUserId == services.Tenant.GetUserId();
            if (!held)
                contact.AcquireLock(services.Modification, await LockTimeoutResolver.ResolveAsync(db, contact.AgencyId, cancellationToken));
            contact.AddLink(source.RecordType, source.Id, request.Reason, services.Modification, settings.State.StopDataCodes is not null);
            if (!held)
                contact.ReleaseLock(services.Modification);
            await db.SaveChangesAsync(cancellationToken);
        }
        return new StopContactSavedDto(FieldContactRules.Saved(contact, settings), contact.ContactStatus == FieldContactStatus.Draft
            ? await FieldContactRules.MissingAsync(db, contact, settings, cancellationToken)
            : []);
    }
}

/// <summary>The citation or arrest a stop is recorded from, as the user sees it, with what it says of the stop.</summary>
/// <param name="At">Its time; null when its time of day is not known, which the stop's then is not either.</param>
/// <param name="OfficerUserId">The arrest's arresting officer, when they are a user; a citation's officer is typed (D14).</param>
internal sealed record StopSource(
    string RecordType, Guid Id, Guid AgencyId, Guid? NameId, Guid? LocationId, AgencyLocalTime? At, Guid? OfficerUserId = null)
{
    public string Noun => RestrictableRecordTypes.Noun(RecordType);

    /// <summary>
    /// The record, when the user can see it; otherwise "not found", as for an id that does not exist (D17). A deleted one is not
    /// found either, also by a user who may see it (the soft-delete filter stays on): it gets no stop.
    /// </summary>
    public static async Task<StopSource> FindAsync(IApplicationDbContext db, string recordType, Guid id, CancellationToken cancellationToken)
    {
        if (recordType == RestrictableRecordTypes.Citation)
        {
            var citation = await db.Citations.AsNoTracking().WhereVisibleTo(db.Access).FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
                ?? throw new InvalidOperationException("Citation not found.");
            return new StopSource(recordType, id, citation.AgencyId, citation.DefendantNameId, citation.LocationId,
                TimeOf(citation.IssuedAtTimeUnknown, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes, citation.TimeZoneId));
        }
        var arrest = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access).FirstOrDefaultAsync(a => a.Id == id, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");
        var arresting = OfficerOfRecordRoles.Answering(RestrictableRecordTypes.Arrest);
        var officer = await db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Arrest && o.OwnerId == id && o.Role == arresting)
            .Select(o => o.UserId)
            .FirstOrDefaultAsync(cancellationToken);
        return new StopSource(recordType, id, arrest.AgencyId, arrest.NameId, arrest.LocationId,
            TimeOf(arrest.ArrestedAtTimeUnknown, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId), officer);
    }

    private static AgencyLocalTime? TimeOf(bool timeUnknown, DateTime? utc, short? offsetMinutes, string? zone) =>
        timeUnknown ? null : AgencyLocalTime.FromStored(utc, offsetMinutes, zone);

    /// <summary>The record's own copy of the person, as they were then.</summary>
    public async Task<ReportPersonSnapshot?> PersonAsync(IApplicationDbContext db, Guid userId, CancellationToken cancellationToken) =>
        RecordType == RestrictableRecordTypes.Citation
            ? await db.CitationNameSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.CitationId == Id, cancellationToken) is { } defendant
                ? ReportPersonSnapshot.Of(defendant, userId) : null
            : await db.ArrestNameSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.ArrestId == Id, cancellationToken) is { } arrestee
                ? ReportPersonSnapshot.Of(arrestee, userId) : null;

    /// <summary>
    /// The citation's vehicle: its vehicle record when it is linked to one the user can see, else as typed. An arrest has none.
    /// </summary>
    public async Task<FieldContactVehicleEntry?> VehicleAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        if (RecordType != RestrictableRecordTypes.Citation
            || await db.CitationVehicles.AsNoTracking().FirstOrDefaultAsync(v => v.CitationId == Id, cancellationToken) is not { } typed)
            return null;
        var state = typed.PlateStateId is { } stateId
            ? await db.PicklistItems.AsNoTracking().Where(p => p.Id == stateId).Select(p => p.Value).FirstOrDefaultAsync(cancellationToken)
            : null;
        var plate = VehicleNumbers.NormalizePlate(typed.PlateNumber) is { Length: <= VehicleNumbers.PlateMaxLength } ? typed.PlateNumber : null;
        var linked = !db.Access.CanReadVehicles ? null : await db.CitationVehicleLinks.AsNoTracking()
            .Where(l => l.CitationId == Id && l.State == CitationVehicleLinkStates.Linked && l.VehicleId != null
                        && db.Vehicles.Any(v => v.Id == l.VehicleId))
            .Select(l => l.VehicleId)
            .FirstOrDefaultAsync(cancellationToken);
        var described = string.Join(' ', new[] { typed.ModelYear?.ToString(), typed.Make, typed.Style, typed.Color }
            .Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
        return linked is null && plate is null && described.Length == 0 ? null : new FieldContactVehicleEntry
        {
            VehicleId = linked,
            PlateNumber = plate,
            PlateStateCode = plate is null || state is not { Length: <= VehiclePlate.CodeMaxLength } ? null : state,
            Description = linked is not null || described.Length == 0 ? null : described,
        };
    }
}
