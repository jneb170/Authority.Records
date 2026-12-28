using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts.Commands;

// The writes on a field contact (roadmap 1.17 PR 4a, D7 to D11). Each names a permission here and is narrowed by its handler
// to the user whose contact it is to change now (D10, FieldContactAuthority). What a contact says about people is never on an
// audit row: the details and the typed reasons are left out of the request's row, and a reason is on the change's own row.

/// <summary>
/// Records a field contact as a draft (D10). The user is its reporting officer; the others present may be named with it.
/// </summary>
[CreatesRecord]
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateFieldContactCommand(
    [property: AuditRedact(AuditMask.Omit)] FieldContactEntry Details) : IRequest<FieldContactSavedDto>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(CreateFieldContactCommand)} {{ Kind = {Details?.Kind} }}";
}

/// <summary>
/// Changes what a contact says, under the lock (D10): a draft by its author or a reviewer; a submitted contact by its author
/// until it is reviewed, then by a reviewer with a reason. A submitted contact stays complete.
/// </summary>
/// <param name="ExpectedVersion">The version the screen read when its edit began (#278); a save over a newer one is refused. Null: not checked.</param>
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record UpdateFieldContactCommand(
    Guid FieldContactId,
    [property: AuditRedact(AuditMask.Omit)] FieldContactEntry Details,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null,
    Guid? ExpectedVersion = null) : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(UpdateFieldContactCommand)} {{ FieldContactId = {FieldContactId} }}";
}

/// <summary>Submits a draft, complete under every rule for its kind (D7, D10), under the lock. By its author or a reviewer.</summary>
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record SubmitFieldContactCommand(Guid FieldContactId, Guid? ExpectedVersion = null)
    : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

/// <summary>Marks a submitted contact reviewed (D11), under the lock.</summary>
[RequiresPermission(Permissions.FieldContactReview)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record ReviewFieldContactCommand(Guid FieldContactId, Guid? ExpectedVersion = null)
    : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

/// <summary>Returns a submitted contact to its author as a draft, with a reason (D11), under the lock.</summary>
[RequiresPermission(Permissions.FieldContactReview)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record ReturnFieldContactCommand(
    Guid FieldContactId,
    [property: AuditRedact(AuditMask.Omit)] string Reason,
    Guid? ExpectedVersion = null) : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(ReturnFieldContactCommand)} {{ FieldContactId = {FieldContactId} }}";
}

/// <summary>
/// Ties a contact to an incident, arrest or citation the user can read (D8), under the lock. Its author or reporting officer
/// links their own draft, and their own contact to a citation or arrest until it is reviewed (A5); anyone else, and any other
/// link after it is submitted, needs <see cref="Permissions.FieldContactReview"/> and a reason.
/// </summary>
/// <param name="RecordType">One of <see cref="FieldContactLink.RecordTypes"/>.</param>
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record LinkFieldContactCommand(
    Guid FieldContactId,
    string RecordType,
    Guid RecordId,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null) : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(LinkFieldContactCommand)} {{ FieldContactId = {FieldContactId}, RecordType = {RecordType} }}";
}

/// <summary>
/// Takes a tie away, by whoever may make it (<see cref="LinkFieldContactCommand"/>), under the lock. A tie to a record the user
/// cannot see is not found, so it is kept.
/// </summary>
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record UnlinkFieldContactCommand(
    Guid FieldContactId,
    string RecordType,
    Guid RecordId,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null) : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(UnlinkFieldContactCommand)} {{ FieldContactId = {FieldContactId}, RecordType = {RecordType} }}";
}

/// <summary>Deletes a contact entered in error, with a reason (D10). Refused while another user has it open.</summary>
[RequiresPermission(Permissions.FieldContactDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record SoftDeleteFieldContactCommand(
    Guid FieldContactId,
    [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(SoftDeleteFieldContactCommand)} {{ FieldContactId = {FieldContactId} }}";
}

[RequiresPermission(Permissions.FieldContactDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record RestoreFieldContactCommand(Guid FieldContactId) : IRequest<FieldContactSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

/// <summary>
/// Acquires the edit lock. Only for a user who may change, link or review the contact now, so nobody holds a colleague's
/// contact shut who could do nothing with it (<see cref="FieldContactAuthority.EnsureMayLockAsync"/>).
/// </summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record AcquireFieldContactLockCommand(Guid FieldContactId) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

/// <summary>Renews the edit lock the user holds.</summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Reference)]
public sealed record RenewFieldContactLockCommand(Guid FieldContactId) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

/// <summary>Releases the edit lock the user holds.</summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record ReleaseFieldContactLockCommand(Guid FieldContactId) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

/// <summary>
/// Takes over the live lock another user holds, with a reason (#127), as the agency's take-over setting allows and for a user
/// who could take the lock if it were free.
/// </summary>
/// <param name="ExpectedHolderUserId">The holder the caller was shown, if any (1.25 PR 7); someone else holding it by now is a conflict.</param>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record TakeOverFieldContactLockCommand(
    Guid FieldContactId,
    [property: AuditRedact(AuditMask.Omit)] string Reason,
    Guid? ExpectedHolderUserId = null) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(TakeOverFieldContactLockCommand)} {{ FieldContactId = {FieldContactId} }}";
}

/// <summary>The rules a request can check before the handler; the contact checks them again with the agency's time and lists.</summary>
public sealed class FieldContactEntryValidator : AbstractValidator<FieldContactEntry>
{
    private const string UnknownChoice = "is not one of the agency's choices.";

    public FieldContactEntryValidator()
    {
        RuleFor(x => x.Kind).IsInEnum().WithMessage("Choose the kind of contact.");
        RuleFor(x => x.ReasonId).NotEqual(Guid.Empty).WithMessage($"The reason {UnknownChoice}");
        // The one the factory asks for on every kind but a stop, which is asked for it when it is submitted (A7 a).
        RuleFor(x => x.ReasonId).NotNull().When(x => x.Kind != FieldContactKind.MotorVehicleStop)
            .WithMessage("The reason for the contact is required.");
        RuleFor(x => x.ContactedAt).NotEmpty().WithMessage("The date and time of the contact are required.");
        RuleFor(x => x.EndedAt).GreaterThanOrEqualTo(x => x.ContactedAt).When(x => x.EndedAt is not null)
            .WithMessage("The contact cannot end before it began.");
        RuleFor(x => x.LocationId).NotEqual(Guid.Empty).WithMessage("The place of the contact is required.");
        RuleFor(x => x.LocationDetail).MaximumLength(FieldContact.LocationDetailMaxLength);
        RuleFor(x => x.LegalBasis).MaximumLength(FieldContact.LegalBasisMaxLength);
        RuleFor(x => x.Narrative).MaximumLength(FieldContact.NarrativeMaxLength);

        RuleFor(x => x.Persons).Cascade(CascadeMode.Stop).NotNull()
            .Must(p => p.Count <= FieldContact.MaxPersons).WithMessage($"A contact has at most {FieldContact.MaxPersons} people.")
            .Must(p => p.All(person => person is not null)).WithMessage("Say who each person was.")
            .Must((x, p) => p.Count > 0 || x.Vehicles is { Count: > 0 }).WithMessage("A contact needs at least one person or vehicle.");
        // Each line only of a list within its limit, so a body with a million of them makes one message, not a million.
        RuleForEach(x => x.Persons).Where(p => p is not null).ChildRules(p =>
        {
            p.RuleFor(x => x.Role).IsInEnum().WithMessage("Say what each person was to the contact.");
            p.RuleFor(x => x.NameId).NotEqual(Guid.Empty).WithMessage("The person's name record is not known.");
            p.RuleFor(x => x.LineId).NotEqual(Guid.Empty).WithMessage("The line to keep is not known.");
            p.RuleFor(x => x.DescriptionAtTime).MaximumLength(FieldContact.DescriptionMaxLength);
        }).When(x => x.Persons?.Count <= FieldContact.MaxPersons);
        RuleFor(x => x.Vehicles).Cascade(CascadeMode.Stop).NotNull()
            .Must(v => v.Count <= FieldContact.MaxVehicles).WithMessage($"A contact has at most {FieldContact.MaxVehicles} vehicles.")
            .Must(v => v.All(vehicle => vehicle is not null)).WithMessage("Give a vehicle's plate or describe it.");
        RuleForEach(x => x.Vehicles).Where(v => v is not null).SetValidator(new FieldContactVehicleEntryValidator())
            .When(x => x.Vehicles?.Count <= FieldContact.MaxVehicles);
        RuleFor(x => x.Actions).Cascade(CascadeMode.Stop).NotNull()
            .Must(a => a.Count <= FieldContact.MaxActions).WithMessage($"A contact has at most {FieldContact.MaxActions} actions.")
            .Must(a => a.All(action => action is not null)).WithMessage($"An action {UnknownChoice}")
            .Must(a => a.Select(action => action.ActionId).Distinct().Count() == a.Count).WithMessage("Each action may be given once.");
        RuleForEach(x => x.Actions).Where(a => a is not null).ChildRules(a =>
        {
            a.RuleFor(x => x.ActionId).NotEmpty().WithMessage($"An action {UnknownChoice}");
            a.RuleFor(x => x.Basis).MaximumLength(FieldContact.LegalBasisMaxLength);
        }).When(x => x.Actions?.Count <= FieldContact.MaxActions);
        RuleFor(x => x.Officers).Must(o => o!.All(officer => officer is not null)).When(x => x.Officers is not null)
            .WithMessage("Name each officer.");
    }
}

public sealed class FieldContactVehicleEntryValidator : AbstractValidator<FieldContactVehicleEntry>
{
    public FieldContactVehicleEntryValidator()
    {
        RuleFor(x => x.VehicleId).NotEqual(Guid.Empty).WithMessage("The vehicle record is not known.");
        RuleFor(x => x.LineId).NotEqual(Guid.Empty).WithMessage("The line to keep is not known.");
        // Typed with spaces and dashes, which the plate is kept without.
        RuleFor(x => x.PlateNumber).MaximumLength(2 * Domain.Common.VehicleNumbers.PlateMaxLength);
        RuleFor(x => x.PlateStateCode).MaximumLength(VehiclePlate.CodeMaxLength);
        RuleFor(x => x.Description).MaximumLength(FieldContact.DescriptionMaxLength);
    }
}

public sealed class CreateFieldContactCommandValidator : AbstractValidator<CreateFieldContactCommand>
{
    public CreateFieldContactCommandValidator()
    {
        RuleFor(x => x.Details).NotNull().SetValidator(new FieldContactEntryValidator());
        RuleFor(x => x.Details.LocationId).NotNull().When(x => x.Details is not null).WithMessage("The place of the contact is required.");
    }
}

public sealed class UpdateFieldContactCommandValidator : AbstractValidator<UpdateFieldContactCommand>
{
    public UpdateFieldContactCommandValidator()
    {
        RuleFor(x => x.FieldContactId).NotEmpty();
        RuleFor(x => x.Details).NotNull().SetValidator(new FieldContactEntryValidator());
        RuleFor(x => x.Reason).MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class ReturnFieldContactCommandValidator : AbstractValidator<ReturnFieldContactCommand>
{
    public ReturnFieldContactCommandValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the contact is returned.").MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class LinkFieldContactCommandValidator : AbstractValidator<LinkFieldContactCommand>
{
    public LinkFieldContactCommandValidator()
    {
        RuleFor(x => x.RecordType).Must(t => FieldContactLink.RecordTypes.Contains(t))
            .WithMessage("A contact is linked to an incident, an arrest or a citation.");
        RuleFor(x => x.RecordId).NotEmpty().WithMessage("Choose the record to link.");
        RuleFor(x => x.Reason).MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class UnlinkFieldContactCommandValidator : AbstractValidator<UnlinkFieldContactCommand>
{
    public UnlinkFieldContactCommandValidator()
    {
        RuleFor(x => x.Reason).MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class SoftDeleteFieldContactCommandValidator : AbstractValidator<SoftDeleteFieldContactCommand>
{
    public SoftDeleteFieldContactCommandValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class TakeOverFieldContactLockCommandValidator : AbstractValidator<TakeOverFieldContactLockCommand>
{
    public TakeOverFieldContactLockCommandValidator()
    {
        RuleFor(x => x.FieldContactId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
    }
}
