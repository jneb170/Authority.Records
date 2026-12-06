using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants.Commands;

// A warrant's history (roadmap 1.16, PR 3). None of these waits on the edit lock (D26). Each entry's text can name a
// person or a place, so its input is omitted from the audit criteria; the change row names the entry kind only.

/// <summary>
/// Records a confirmation before service (D31), with the court, clerk, dispatch or the state file: with
/// <see cref="Permissions.WarrantServe"/> or <see cref="Permissions.WarrantRecall"/> (D23; a dispatcher confirms hits and
/// holds recall, not serve), checked in the handler because an attribute names one permission.
/// </summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantConfirmationCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantConfirmationInput Input) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantConfirmationCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>Records a service attempt (D16).</summary>
[RequiresPermission(Permissions.WarrantServe)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantServiceAttemptCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantAttemptInput Input) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantServiceAttemptCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>Records that another agency holds the person on this warrant (D33).</summary>
[RequiresPermission(Permissions.WarrantServe)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantLocateCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantLocateInput Input) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantLocateCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>
/// Serves the warrant (D15). Service by arrest names a finalized arrest of the agency, of the warrant's subject, that the
/// caller may read (<see cref="Permissions.ArrestRead"/>, checked in the handler).
/// </summary>
[RequiresPermission(Permissions.WarrantServe)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantServiceCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantServiceInput Input) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantServiceCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>
/// Records a closing entry (D5, D23): a recall or quash with <see cref="Permissions.WarrantRecall"/> or
/// <see cref="Permissions.WarrantWrite"/>, any other kind with <see cref="Permissions.WarrantWrite"/>. Checked in the
/// handler, before the warrant is looked up, because an attribute names one permission.
/// </summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantStatusCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantStatusInput Input) : IRequest<WarrantStatusResult>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantStatusCommand)} {{ WarrantId = {WarrantId}, Kind = {Input?.Kind} }}";
}

/// <summary>What a closing entry leaves to do: the clear or cancel in the state file (D19), the unseal question (D21).</summary>
public sealed record WarrantStatusResult(Guid EntryId, bool StateFileClearPending, string? Reminder);

/// <summary>Records the second-party check (D17).</summary>
[RequiresPermission(Permissions.WarrantValidate)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantSecondPartyCheckCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantSecondPartyCheckCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>Records a validation (D18).</summary>
[RequiresPermission(Permissions.WarrantValidate)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantValidationCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantValidationInput Input) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantValidationCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>Records what a terminal operator did in the state file (D19). Sends nothing.</summary>
[RequiresPermission(Permissions.WarrantWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RecordWarrantStateFileEntryCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantStateFileEntryInput Input) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordWarrantStateFileEntryCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>
/// Withdraws a history entry recorded in error, with a reason. A withdrawn service or closing reactivates the warrant.
/// Withdrawing a validation also needs <see cref="Permissions.WarrantValidate"/> (checked in the handler), since it can
/// clear "do not act" and move the next validation's due date.
/// </summary>
[RequiresPermission(Permissions.WarrantWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record WithdrawWarrantEntryCommand(
    Guid WarrantId,
    WarrantHistoryKind Kind,
    Guid EntryId,
    [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest
{
    public override string ToString() => $"{nameof(WithdrawWarrantEntryCommand)} {{ WarrantId = {WarrantId}, Kind = {Kind} }}";
}

/// <summary>The domain's rule for who did it: a user of the agency or a name written out, exactly one.</summary>
internal static class WarrantActorRule
{
    public static bool OneActor(Guid? userId, string? text) =>
        (userId is null) != string.IsNullOrWhiteSpace(text) && userId != Guid.Empty;
}

public sealed class RecordWarrantConfirmationCommandValidator : AbstractValidator<RecordWarrantConfirmationCommand>
{
    public RecordWarrantConfirmationCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        When(x => x.Input is not null, () =>
        {
            RuleFor(x => x.Input.ConfirmedAtUtc).NotEmpty();
            RuleFor(x => x.Input.With).IsInEnum();
            RuleFor(x => x.Input.Outcome).IsInEnum();
            RuleFor(x => x.Input.WithWhom).MaximumLength(Warrant.WithWhomMaxLength);
            RuleFor(x => x.Input.Note).MaximumLength(Warrant.ShortNoteMaxLength);
        });
    }
}

public sealed class RecordWarrantServiceAttemptCommandValidator : AbstractValidator<RecordWarrantServiceAttemptCommand>
{
    public RecordWarrantServiceAttemptCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        When(x => x.Input is not null, () =>
        {
            RuleFor(x => x.Input.AttemptedAtUtc).NotEmpty();
            RuleFor(x => x.Input.ResultId).NotEmpty().WithMessage("The attempt's result is required.");
            RuleFor(x => x.Input.ByText).Must((x, text) => WarrantActorRule.OneActor(x.Input.ByUserId, text))
                .WithMessage("Who attempted service: a user of the agency or a name written out, one of them.");
            RuleFor(x => x.Input.ByText).MaximumLength(Warrant.ByTextMaxLength);
            RuleFor(x => x.Input.AddressTried).MaximumLength(Warrant.PlaceMaxLength);
            RuleFor(x => x.Input.Note).MaximumLength(Warrant.HistoryNoteMaxLength);
        });
    }
}

public sealed class RecordWarrantLocateCommandValidator : AbstractValidator<RecordWarrantLocateCommand>
{
    public RecordWarrantLocateCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        When(x => x.Input is not null, () =>
        {
            RuleFor(x => x.Input.HoldingAgency).NotEmpty().MaximumLength(Warrant.OwnerAgencyNameMaxLength)
                .WithMessage("Name the agency holding the person.");
            RuleFor(x => x.Input.HeldSince).NotEmpty();
            RuleFor(x => x.Input.HoldingReference).MaximumLength(Warrant.HoldingReferenceMaxLength);
            RuleFor(x => x.Input.Pickup).MaximumLength(Warrant.PickupMaxLength);
        });
    }
}

public sealed class RecordWarrantServiceCommandValidator : AbstractValidator<RecordWarrantServiceCommand>
{
    public RecordWarrantServiceCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        RuleFor(x => x.Input.Method).IsInEnum().When(x => x.Input is not null);
        RuleFor(x => x.Input.ArrestId).NotEmpty().When(x => x.Input is { Method: WarrantServiceMethod.Arrested })
            .WithMessage("Service by arrest names the arrest.");
        RuleFor(x => x.Input.ServedAtUtc).NotEmpty().When(x => x.Input is not null);
        When(x => x.Input is not null, () =>
        {
            RuleFor(x => x.Input.ArrestId).Null().When(x => x.Input.Method != WarrantServiceMethod.Arrested)
                .WithMessage("Only service by arrest names an arrest.");
            RuleFor(x => x.Input.ByText).Must((x, text) => WarrantActorRule.OneActor(x.Input.ByUserId, text))
                .WithMessage("Who served the warrant: a user of the agency or a name written out, one of them.");
            RuleFor(x => x.Input.ByText).MaximumLength(Warrant.ByTextMaxLength);
            RuleFor(x => x.Input.Place).MaximumLength(Warrant.PlaceMaxLength);
            RuleFor(x => x.Input.Note).MaximumLength(Warrant.HistoryNoteMaxLength);
            RuleFor(x => x.Input.Note).NotEmpty().When(x => x.Input.Method == WarrantServiceMethod.Other)
                .WithMessage("Say how the warrant was served.");
        });
    }
}

public sealed class RecordWarrantStatusCommandValidator : AbstractValidator<RecordWarrantStatusCommand>
{
    public RecordWarrantStatusCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        RuleFor(x => x.Input.Kind).IsInEnum().When(x => x.Input is not null);
        RuleFor(x => x.Input.LearnedFrom).IsInEnum().When(x => x.Input is not null);
        RuleFor(x => x.Input.EffectiveOn).NotEmpty().When(x => x.Input is not null);
        RuleFor(x => x.Input.LearnedOn).NotEmpty().When(x => x.Input is not null);
        RuleFor(x => x.Input.Note).MaximumLength(Warrant.HistoryNoteMaxLength).When(x => x.Input is not null);
        RuleFor(x => x.Input.Note).NotEmpty()
            .When(x => x.Input is { Kind: WarrantStatusKind.Cancelled } or { LearnedFrom: WarrantSource.Other })
            .WithMessage("Add a note saying why, or from whom.");
        When(x => x.Input is not null, () =>
        {
            RuleFor(x => x.Input.CancelReason).NotNull().IsInEnum().When(x => x.Input.Kind == WarrantStatusKind.Cancelled)
                .WithMessage("A cancellation gives its reason (entered in error or a duplicate).");
            RuleFor(x => x.Input.CancelReason).Null().When(x => x.Input.Kind != WarrantStatusKind.Cancelled)
                .WithMessage("Only a cancellation gives a cancel reason.");
            RuleFor(x => x.Input.SupersededByWarrantId).NotEmpty().When(x => x.Input.Kind == WarrantStatusKind.Superseded)
                .WithMessage("A superseded warrant names the later warrant.");
            RuleFor(x => x.Input.SupersededByWarrantId).Null().When(x => x.Input.Kind != WarrantStatusKind.Superseded)
                .WithMessage("Only a superseded warrant names a later warrant.");
        });
    }
}

public sealed class RecordWarrantValidationCommandValidator : AbstractValidator<RecordWarrantValidationCommand>
{
    public RecordWarrantValidationCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        RuleFor(x => x.Input.ValidatedOn).NotEmpty().When(x => x.Input is not null);
        RuleFor(x => x.Input.ContactKind).IsInEnum().When(x => x.Input is not null);
        RuleFor(x => x.Input.Outcome).IsInEnum().When(x => x.Input is not null);
        RuleFor(x => x.Input.Contact).MaximumLength(Warrant.WithWhomMaxLength).When(x => x.Input is not null);
        RuleFor(x => x.Input.Note).MaximumLength(Warrant.HistoryNoteMaxLength).When(x => x.Input is not null);
    }
}

public sealed class RecordWarrantSecondPartyCheckCommandValidator : AbstractValidator<RecordWarrantSecondPartyCheckCommand>
{
    public RecordWarrantSecondPartyCheckCommandValidator() =>
        RuleFor(x => x.Note).MaximumLength(Warrant.ShortNoteMaxLength);
}

public sealed class RecordWarrantStateFileEntryCommandValidator : AbstractValidator<RecordWarrantStateFileEntryCommand>
{
    public RecordWarrantStateFileEntryCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        RuleFor(x => x.Input.Kind).IsInEnum().When(x => x.Input is not null);
        RuleFor(x => x.Input.On).NotEmpty().When(x => x.Input is not null);
        When(x => x.Input is not null, () =>
        {
            RuleFor(x => x.Input.ByText).MaximumLength(Warrant.ByTextMaxLength);
            RuleFor(x => x.Input.Number).MaximumLength(Warrant.StateFileNumberMaxLength)
                .Must(n => n is null || n.Trim().All(char.IsAsciiLetterOrDigit)).WithMessage("The state file number is letters and digits.");
            RuleFor(x => x.Input.ByText).Must((x, text) => WarrantActorRule.OneActor(x.Input.ByUserId, text))
                .WithMessage("Who made the entry: a user of the agency or a name written out, one of them.");
            RuleFor(x => x.Input.Note).MaximumLength(Warrant.ShortNoteMaxLength);
        });
    }
}

public sealed class WithdrawWarrantEntryCommandValidator : AbstractValidator<WithdrawWarrantEntryCommand>
{
    public WithdrawWarrantEntryCommandValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(Warrant.ReasonMaxLength);
    }
}

public sealed class WarrantHistoryHandlers :
    IRequestHandler<RecordWarrantConfirmationCommand, Guid>,
    IRequestHandler<RecordWarrantServiceAttemptCommand, Guid>,
    IRequestHandler<RecordWarrantLocateCommand, Guid>,
    IRequestHandler<RecordWarrantServiceCommand, Guid>,
    IRequestHandler<RecordWarrantStatusCommand, WarrantStatusResult>,
    IRequestHandler<RecordWarrantSecondPartyCheckCommand, Guid>,
    IRequestHandler<RecordWarrantValidationCommand, Guid>,
    IRequestHandler<RecordWarrantStateFileEntryCommand, Guid>,
    IRequestHandler<WithdrawWarrantEntryCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly ICurrentUserContext _user;
    private readonly IUserLookupService _users;

    public WarrantHistoryHandlers(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserLookupService users)
    {
        _db = db;
        _tenant = tenant;
        _user = user;
        _users = users;
    }

    public async Task<Guid> Handle(RecordWarrantConfirmationCommand request, CancellationToken cancellationToken)
    {
        WarrantRules.EnsureAnyPermission(_user, Permissions.WarrantServe, Permissions.WarrantRecall);
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        var id = warrant.RecordConfirmation(request.Input, _tenant.GetUserId(), DateTime.UtcNow);
        await _db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> Handle(RecordWarrantServiceAttemptCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        await EnsureAgencyUserAsync(warrant, request.Input.ByUserId, cancellationToken);
        await EnsurePicklistAsync(warrant.AgencyId, request.Input.ResultId, PicklistTypes.WarrantAttemptResult, "The attempt's result", cancellationToken);
        if (request.Input.LocationId is { } locationId && (!_db.Access.CanReadLocations
                || !await _db.Locations.AnyAsync(l => l.Id == locationId && l.JurisdictionId == warrant.JurisdictionId, cancellationToken)))
            throw new InvalidOperationException("Location not found.");

        var id = warrant.RecordServiceAttempt(request.Input, _tenant.GetUserId(), DateTime.UtcNow);
        await _db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> Handle(RecordWarrantLocateCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        var agency = await WarrantAgency.ReadAsync(_db, warrant.AgencyId, cancellationToken);
        var id = warrant.RecordLocate(request.Input, _tenant.GetUserId(), agency.Today(DateTime.UtcNow));
        await _db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> Handle(RecordWarrantServiceCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        await EnsureAgencyUserAsync(warrant, request.Input.ByUserId, cancellationToken);

        if (request.Input.ArrestId is { } arrestId)
        {
            // D15: an arrest of the agency the caller may read (rule book: a write that links a record needs its read),
            // finalized so its arrestee can no longer change, of this warrant's subject (a merged name counts as its survivor).
            var arrest = await _db.Arrests.AsNoTracking().WhereVisibleTo(_db.Access)
                .Where(a => a.Id == arrestId)
                .Select(a => new { a.NameId, a.IsFinalized, a.ArrestedAtUtc, a.ArrestedAt })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("Arrest not found.");
            if (!arrest.IsFinalized)
                throw Warrant.Invalid("Serve the warrant with the arrest once the arrest is finalized.");
            // An arrest made before the warrant was issued cannot have served it (the issue date is the court's calendar
            // date; a day either way covers any time zone, as the domain's own date checks do). An arrest from before
            // #134 has only its wall-clock time.
            if (DateOnly.FromDateTime(arrest.ArrestedAtUtc ?? arrest.ArrestedAt) < warrant.IssuedOn.AddDays(-1))
                throw Warrant.Invalid("That arrest was made before the warrant was issued, so it cannot have served it.");
            var arrestee = arrest.NameId is { } nameId
                ? (await ActiveNames.FindAsync(_db, nameId, warrant.JurisdictionId, cancellationToken))?.Id
                : null;
            var subject = (await ActiveNames.FindAsync(_db, warrant.SubjectNameId, warrant.JurisdictionId, cancellationToken))?.Id;
            if (arrestee is null || arrestee != subject)
                throw new DomainException("warrant.service.other-person",
                    "That arrest is of someone other than the warrant's subject, so it cannot serve this warrant.");
        }

        var id = warrant.RecordService(request.Input, _tenant.GetUserId(), DateTime.UtcNow);
        await _db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<WarrantStatusResult> Handle(RecordWarrantStatusCommand request, CancellationToken cancellationToken)
    {
        // Before the lookup, so a caller who may not close a warrant learns nothing of it.
        if (request.Input.Kind is WarrantStatusKind.Recalled or WarrantStatusKind.Quashed)
            WarrantRules.EnsureAnyPermission(_user, Permissions.WarrantRecall, Permissions.WarrantWrite);
        else
            WarrantRules.EnsurePermission(_user, Permissions.WarrantWrite);
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        if (request.Input.SupersededByWarrantId is { } laterId)
        {
            var laterIsSealed = await _db.Warrants.AsNoTracking().WhereVisibleTo(_db.Access)
                .Where(w => w.Id == laterId)
                .Select(w => (bool?)w.IsSealed)
                .FirstOrDefaultAsync(cancellationToken)
                // Not "Warrant not found.": that is the route's warrant (a 404 over HTTP), and this is one the body names.
                // A sealed one the caller may not read reads the same as none (D21).
                ?? throw new InvalidOperationException(WarrantRules.LaterWarrantNotFoundMessage);
            // D21: an unsealed warrant superseded by a sealed one would tell every reader a later warrant exists that
            // they cannot see. The caller can see the later warrant, so saying why tells them nothing new.
            if (laterIsSealed && !warrant.IsSealed)
                throw new DomainException("warrant.supersede.sealed",
                    "The later warrant is sealed and this one is not. Seal this warrant first, or unseal the later one.");
        }

        var agency = await WarrantAgency.ReadAsync(_db, warrant.AgencyId, cancellationToken);
        var id = warrant.RecordStatus(request.Input, _tenant.GetUserId(), agency.Today(DateTime.UtcNow), agency.Today);
        await _db.SaveChangesAsync(cancellationToken);

        return new WarrantStatusResult(id, warrant.StateClearPending(), WarrantPresenter.StateClearReminder(warrant, agency.State));
    }

    public async Task<Guid> Handle(RecordWarrantSecondPartyCheckCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        var id = warrant.RecordSecondPartyCheck(_tenant.GetUserId(), request.Note);
        await _db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> Handle(RecordWarrantValidationCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        var agency = await WarrantAgency.ReadAsync(_db, warrant.AgencyId, cancellationToken);
        var id = warrant.RecordValidation(request.Input, _tenant.GetUserId(), agency.Today(DateTime.UtcNow));
        await _db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> Handle(RecordWarrantStateFileEntryCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        await EnsureAgencyUserAsync(warrant, request.Input.ByUserId, cancellationToken);
        var agency = await WarrantAgency.ReadAsync(_db, warrant.AgencyId, cancellationToken);
        var id = warrant.RecordStateFileEntry(request.Input, _tenant.GetUserId(), agency.Today(DateTime.UtcNow));
        await _db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task Handle(WithdrawWarrantEntryCommand request, CancellationToken cancellationToken)
    {
        if (request.Kind == WarrantHistoryKind.Validation)
            WarrantRules.EnsurePermission(_user, Permissions.WarrantValidate);
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        var wasActive = warrant.IsActive();
        warrant.WithdrawEntry(request.Kind, request.EntryId, _tenant.GetUserId(), request.Reason);
        // D27, as for a restore: a warrant never becomes active again on a name that has since been deleted, where no
        // name surface would show it. Nothing is saved.
        if (!wasActive && warrant.IsActive()
            // The warrant's own subject: found even when its name record is hidden from the caller (roadmap 1.3, D15).
            && await ActiveNames.FindAsync(_db, warrant.SubjectNameId, warrant.JurisdictionId, cancellationToken, keptOnRecord: true) is null)
            throw new DomainException("warrant.withdraw.subject-deleted",
                "The warrant's subject has been deleted from the name index, so the warrant cannot be made active again. Restore the name first.");
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>A user named as having served, attempted or entered must be one of the warrant's agency (as 1.18 PR 3).</summary>
    private async Task EnsureAgencyUserAsync(Warrant warrant, Guid? userId, CancellationToken cancellationToken)
    {
        if (userId is not { } id || id == _tenant.GetUserId())
            return;
        if (await _users.GetAgencyIdAsync(id, cancellationToken) != warrant.AgencyId)
            throw Warrant.Invalid("The user named is not a user of this agency.");
    }

    private async Task EnsurePicklistAsync(Guid agencyId, Guid id, string type, string what, CancellationToken cancellationToken)
    {
        var active = await _db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.Id == id && p.PicklistType == type)
            .Select(p => (bool?)p.IsActive)
            .FirstOrDefaultAsync(cancellationToken);
        if (active is null)
            throw Warrant.Invalid($"{what} is not one of the agency's choices.");
        if (active == false)
            throw Warrant.Invalid($"{what} is no longer offered by the agency.");
    }
}
