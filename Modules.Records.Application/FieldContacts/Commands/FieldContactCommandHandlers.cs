using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Officers;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts.Commands;

/// <summary>What every handler of a field contact's writes works with.</summary>
public sealed class FieldContactServices(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IModificationContext modification)
{
    internal IApplicationDbContext Db { get; } = db;
    internal ITenantProvider Tenant { get; } = tenant;
    internal IModificationContext Modification { get; } = modification;
    internal ICurrentUserContext CurrentUser { get; } = currentUser;

    /// <summary>The contact the caller sees, at the version they saw it at, with what they may do to it.</summary>
    internal async Task<(FieldContact Contact, FieldContactAuthority Authority)> FindAsync(
        Guid id, Guid? expectedVersion, CancellationToken cancellationToken)
    {
        var contact = await FieldContactRules.FindAsync(Db, id, cancellationToken);
        var authority = await FieldContactAuthority.OfAsync(Db, currentUser, Tenant.GetUserId(), contact, cancellationToken);
        contact.EnsureVersion(expectedVersion, "field contact");
        return (contact, authority);
    }

    internal Task<AgencySettings> SettingsAsync(FieldContact contact, CancellationToken cancellationToken) =>
        AgencySettings.ReadAsync(Db, contact.AgencyId, cancellationToken);

    internal Task<FieldContactSubmitRules> RulesAsync(FieldContact contact, AgencySettings settings, CancellationToken cancellationToken) =>
        FieldContactRules.SubmitRulesAsync(Db, contact.AgencyId, settings, cancellationToken, contact);

    internal Task EnsureMayLockAsync(FieldContact contact, CancellationToken cancellationToken) =>
        FieldContactAuthority.EnsureMayLockAsync(Db, currentUser, Tenant.GetUserId(), contact, cancellationToken);
}

public sealed class CreateFieldContactHandler(
    IApplicationDbContext db, ITenantProvider tenant, OfficersOfRecordWriter officers)
    : IRequestHandler<CreateFieldContactCommand, FieldContactSavedDto>
{
    public async Task<FieldContactSavedDto> Handle(CreateFieldContactCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var details = await FieldContactRules.ResolveAsync(db, tenant, settings, request.Details, existing: null, cancellationToken);

        var contact = new FieldContactFactory().Create(tenant.GetJurisdictionId(), agencyId, details, tenant.GetUserId());
        await FieldContactRules.EnsureNotPastRetentionAsync(db, contact, cancellationToken);
        db.FieldContacts.Add(contact);
        await officers.NameFirstAsync(db, contact, request.Details.Officers, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, settings);
    }
}

public sealed class UpdateFieldContactHandler(FieldContactServices services, OfficersOfRecordWriter officers)
    : IRequestHandler<UpdateFieldContactCommand, FieldContactSavedDto>
{
    public async Task<FieldContactSavedDto> Handle(UpdateFieldContactCommand request, CancellationToken cancellationToken)
    {
        var (contact, authority) = await services.FindAsync(request.FieldContactId, request.ExpectedVersion, cancellationToken);
        authority.EnsureMayChange(request.Reason);
        var settings = await services.SettingsAsync(contact, cancellationToken);
        // What a victim's pseudonym on a linked incident, or on a linked arrest's or citation's, hid from this caller comes back as they were shown it, and is kept (1.27).
        var kept = await FieldContactPseudonyms.KeepHiddenAsync(services.Db, services.CurrentUser, contact, request.Details, cancellationToken);
        var details = await FieldContactRules.ResolveAsync(services.Db, services.Tenant, settings, request.Details, contact, cancellationToken, kept);

        var wasStop = contact.Kind == FieldContactKind.MotorVehicleStop;
        var changed = contact.Update(details, await services.RulesAsync(contact, settings, cancellationToken), request.Reason, services.Modification);
        if (changed.Contains(FieldContact.TimePart))
            await FieldContactRules.EnsureNotPastRetentionAsync(services.Db, contact, cancellationToken);
        if (!wasStop)
            await StopRecords.HoldForStopAsync(services.Db, contact, cancellationToken);
        if (request.Details.Officers is { } desired)
            await SetOfficersAsync(contact, authority, desired, request.Reason,
                changed.Contains(FieldContact.TimePart) || changed.Contains(FieldContact.PeoplePart), cancellationToken);
        await services.Db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, settings);
    }

    private async Task SetOfficersAsync(
        FieldContact contact, FieldContactAuthority authority, IReadOnlyList<OfficerChoice> desired, string? reason, bool mayBecomeJuvenile,
        CancellationToken cancellationToken)
    {
        var before = await services.Db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.FieldContact && o.OwnerId == contact.Id && o.Role == OfficerOfRecordRoles.Reporting)
            .Select(o => o.UserId)
            .FirstOrDefaultAsync(cancellationToken);
        var after = desired.FirstOrDefault(o =>
            OfficerOfRecordRoles.Normalize(RestrictableRecordTypes.FieldContact, o.Role) == OfficerOfRecordRoles.Reporting)?.UserId;
        // One left out is refused by the writer in its own words: a contact keeps its reporting officer.
        if (after is not null && after != before)
            authority.EnsureMayNameReportingOfficer();
        await officers.SetAsync(services.Db, contact, desired,
            () => contact.NoteOfficersChanged(after, before, reason, services.Modification), mayBecomeJuvenile, cancellationToken);
    }
}

public sealed class SubmitFieldContactHandler(FieldContactServices services)
    : IRequestHandler<SubmitFieldContactCommand, FieldContactSavedDto>
{
    public async Task<FieldContactSavedDto> Handle(SubmitFieldContactCommand request, CancellationToken cancellationToken)
    {
        var (contact, authority) = await services.FindAsync(request.FieldContactId, request.ExpectedVersion, cancellationToken);
        authority.EnsureMaySubmit();
        var settings = await services.SettingsAsync(contact, cancellationToken);
        contact.Submit(await services.RulesAsync(contact, settings, cancellationToken), services.Modification);
        await services.Db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, settings);
    }
}

/// <summary>
/// A reviewer's two answers to a submitted contact (D11). The setting <see cref="ConfigurationKeys.FieldContactReview"/> says
/// which contacts wait in the queue; a reviewer may look at any other too, so any submitted contact can be answered.
/// </summary>
public sealed class FieldContactReviewHandlers(FieldContactServices services) :
    IRequestHandler<ReviewFieldContactCommand, FieldContactSavedDto>,
    IRequestHandler<ReturnFieldContactCommand, FieldContactSavedDto>
{
    /// <summary>The refusal of a review by the officer whose contact it is or who submitted it, where the agency keeps the two apart.</summary>
    public const string OwnContactCode = "field-contact.review.own";

    public async Task<FieldContactSavedDto> Handle(ReviewFieldContactCommand request, CancellationToken cancellationToken)
    {
        var (contact, authority) = await services.FindAsync(request.FieldContactId, request.ExpectedVersion, cancellationToken);
        var settings = await services.SettingsAsync(contact, cancellationToken);
        authority.EnsureMayMarkReviewed(settings);
        contact.MarkReviewed(services.Modification);
        await services.Db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, settings);
    }

    public async Task<FieldContactSavedDto> Handle(ReturnFieldContactCommand request, CancellationToken cancellationToken)
    {
        var (contact, _) = await services.FindAsync(request.FieldContactId, request.ExpectedVersion, cancellationToken);
        contact.Return(request.Reason, services.Modification);
        await services.Db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, await services.SettingsAsync(contact, cancellationToken));
    }
}

/// <summary>
/// The contact's ties to incidents, arrests and citations (D8). A stop is tied to a citation or an arrest that agrees with its
/// result (A8) and has no other stop (A5).
/// </summary>
public sealed class FieldContactLinkHandlers(FieldContactServices services) :
    IRequestHandler<LinkFieldContactCommand, FieldContactSavedDto>,
    IRequestHandler<UnlinkFieldContactCommand, FieldContactSavedDto>
{
    /// <summary>No such tie, or one to a record hidden from the caller: the two read the same.</summary>
    public const string LinkNotFoundCode = "field-contact.link.not-found";

    public async Task<FieldContactSavedDto> Handle(LinkFieldContactCommand request, CancellationToken cancellationToken)
    {
        var (contact, authority) = await services.FindAsync(request.FieldContactId, expectedVersion: null, cancellationToken);
        authority.EnsureMayLink(request.RecordType, request.Reason);
        if (!await IsVisibleAsync(request.RecordType, request.RecordId, cancellationToken))
            throw new InvalidOperationException($"{request.RecordType} not found.");
        if (request.RecordType == InvolvementOwnerTypes.Incident
            && await services.Db.Incidents.AnyAsync(i => i.Id == request.RecordId && i.Status == RecordStatus.Voided, cancellationToken))
            throw FieldContact.Invalid("A voided incident cannot be linked.");

        var settings = await services.SettingsAsync(contact, cancellationToken);
        if (contact.AddLink(request.RecordType, request.RecordId, request.Reason, services.Modification, settings.State.StopDataCodes is not null))
        {
            if (contact.Kind == FieldContactKind.MotorVehicleStop)
                await StopRecords.HoldForStopAsync(services.Db, request.RecordType, request.RecordId, contact.Id, cancellationToken);
            // Held as it was read: a save that takes the arrest or citation off an incident at this moment asked its contacts what they hide (1.27), and not this one.
            else if (request.RecordType == InvolvementOwnerTypes.Arrest)
                services.Db.TouchConcurrencyToken(await services.Db.Arrests.WhereVisibleTo(services.Db.Access)
                    .SingleAsync(a => a.Id == request.RecordId, cancellationToken));
            else if (request.RecordType == InvolvementOwnerTypes.Citation)
                services.Db.TouchConcurrencyToken(await services.Db.Citations.WhereVisibleTo(services.Db.Access)
                    .SingleAsync(c => c.Id == request.RecordId, cancellationToken));
            await services.Db.SaveChangesAsync(cancellationToken);
        }
        return FieldContactRules.Saved(contact, settings);
    }

    public async Task<FieldContactSavedDto> Handle(UnlinkFieldContactCommand request, CancellationToken cancellationToken)
    {
        var (contact, authority) = await services.FindAsync(request.FieldContactId, expectedVersion: null, cancellationToken);
        // The tie first: a refusal of the caller's standing or a missing reason would say that a tie they do not see is there.
        // One to a record since deleted is taken away by whoever could read it before, or it could never be.
        if (!contact.Links.Any(l => l.RecordType == request.RecordType && l.RecordId == request.RecordId)
            || !await IsVisibleAsync(request.RecordType, request.RecordId, cancellationToken, deletedOrNot: true))
            throw new DomainException(LinkNotFoundCode, "The contact is not linked to that record.");
        authority.EnsureMayLink(request.RecordType, request.Reason);
        await FieldContactPseudonyms.EnsureMayUnlinkAsync(
            services.Db, services.CurrentUser, contact, request.RecordType, request.RecordId, cancellationToken);

        var settings = await services.SettingsAsync(contact, cancellationToken);
        if (contact.RemoveLink(request.RecordType, request.RecordId,
                await services.RulesAsync(contact, settings, cancellationToken), request.Reason, services.Modification))
            await services.Db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, settings);
    }

    private Task<bool> IsVisibleAsync(string recordType, Guid id, CancellationToken cancellationToken, bool deletedOrNot = false)
    {
        var (db, access) = (services.Db, services.Db.Access);
        return recordType switch
        {
            InvolvementOwnerTypes.Incident => (deletedOrNot ? db.Incidents.WhereReadableDeletedOrNot(access) : db.Incidents.WhereVisibleTo(access))
                .AnyAsync(r => r.Id == id, cancellationToken),
            InvolvementOwnerTypes.Arrest => (deletedOrNot ? db.Arrests.WhereReadableDeletedOrNot(access) : db.Arrests.WhereVisibleTo(access))
                .AnyAsync(r => r.Id == id, cancellationToken),
            InvolvementOwnerTypes.Citation => (deletedOrNot ? db.Citations.WhereReadableDeletedOrNot(access) : db.Citations.WhereVisibleTo(access))
                .AnyAsync(r => r.Id == id, cancellationToken),
            _ => Task.FromResult(false),
        };
    }
}

public sealed class FieldContactDeletionHandlers(FieldContactServices services) :
    IRequestHandler<SoftDeleteFieldContactCommand>,
    IRequestHandler<RestoreFieldContactCommand, FieldContactSavedDto>
{
    public async Task Handle(SoftDeleteFieldContactCommand request, CancellationToken cancellationToken)
    {
        var contact = await FieldContactRules.FindAsync(services.Db, request.FieldContactId, cancellationToken);
        // Not while someone else has it open: their save would follow a record that is gone.
        var timeout = await LockTimeoutResolver.ResolveAsync(services.Db, contact.AgencyId, cancellationToken);
        if (contact.IsLockedByAnother(services.Tenant.GetUserId(), timeout))
            throw new DomainException("record.locked", "This field contact is being edited by another user. Try again when it is released.");
        contact.SoftDelete(services.Tenant.GetUserId(), request.Reason);
        await services.Db.SaveChangesAsync(cancellationToken);
    }

    public async Task<FieldContactSavedDto> Handle(RestoreFieldContactCommand request, CancellationToken cancellationToken)
    {
        var contact = await FieldContactRules.FindAsync(services.Db, request.FieldContactId, cancellationToken, includeDeleted: true);
        contact.Restore(services.Tenant.GetUserId());
        // Another stop may have been recorded since for the citation or arrest it is tied to, or that record may say there was none.
        await StopRecords.HoldForStopAsync(services.Db, contact, cancellationToken);
        await services.Db.SaveChangesAsync(cancellationToken);
        return FieldContactRules.Saved(contact, await services.SettingsAsync(contact, cancellationToken));
    }
}

/// <summary>The edit lock on a contact (D10): one agency's record, under that agency's lock timeout.</summary>
public sealed class FieldContactLockHandlers(FieldContactServices services, ICurrentUserContext currentUser, IUserLookupService users) :
    IRequestHandler<AcquireFieldContactLockCommand>,
    IRequestHandler<RenewFieldContactLockCommand>,
    IRequestHandler<ReleaseFieldContactLockCommand>,
    IRequestHandler<TakeOverFieldContactLockCommand>
{
    public async Task Handle(AcquireFieldContactLockCommand request, CancellationToken cancellationToken)
    {
        var contact = await FieldContactRules.FindAsync(services.Db, request.FieldContactId, cancellationToken);
        await services.EnsureMayLockAsync(contact, cancellationToken);
        var timeout = await LockTimeoutResolver.ResolveAsync(services.Db, contact.AgencyId, cancellationToken);
        contact.AcquireLock(services.Modification, timeout);
        await services.Db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RenewFieldContactLockCommand request, CancellationToken cancellationToken)
    {
        var contact = await FieldContactRules.FindAsync(services.Db, request.FieldContactId, cancellationToken);
        contact.RenewLock(services.Modification);
        await services.Db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(ReleaseFieldContactLockCommand request, CancellationToken cancellationToken)
    {
        var contact = await FieldContactRules.FindAsync(services.Db, request.FieldContactId, cancellationToken);
        contact.ReleaseLock(services.Modification);
        await services.Db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(TakeOverFieldContactLockCommand request, CancellationToken cancellationToken)
    {
        // Before the lookup, so a role without records.read learns nothing of the contact (#342).
        LockTakeover.EnsureMayTakeOver(currentUser);
        var contact = await FieldContactRules.FindAsync(services.Db, request.FieldContactId, cancellationToken);
        // Every check CanTakeOverRecordLockQuery asks too, whether the caller could take the lock were it free among them.
        var grant = await LockTakeover.EnsureAllowedAsync(
            contact, new LockTakeoverServices(services.Db, services.Tenant, services.Modification, currentUser, users),
            request.ExpectedHolderUserId, cancellationToken);
        contact.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout);
        await LockTakeover.SaveAsync(services.Db, cancellationToken);
    }
}
