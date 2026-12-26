using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.FieldContacts.Commands;

/// <summary>
/// Keeps a contact past its retention period until a review date, with the reason (roadmap 1.17, D19), expired already or not: an expired
/// one is back where it was. Needs no edit lock, as a hold changes nothing the contact says.
/// </summary>
/// <param name="ReviewOn">The last day it holds, on the agency's calendar: today to twelve months ahead.</param>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record PlaceFieldContactHoldCommand(
    Guid FieldContactId,
    [property: AuditRedact(AuditMask.Omit)] string Reason,
    DateOnly ReviewOn) : IRequest<FieldContactHoldSavedDto>, IRateLimitedCommand, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(PlaceFieldContactHoldCommand)} {{ FieldContactId = {FieldContactId}, ReviewOn = {ReviewOn:O} }}";
}

/// <summary>
/// Releases a hold, with the reason (D19). A contact past its period that nothing else keeps expires with it; nothing is removed.
/// </summary>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record ReleaseFieldContactHoldCommand(
    Guid FieldContactId,
    Guid HoldId,
    [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest<FieldContactHoldSavedDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
    public override string ToString() => $"{nameof(ReleaseFieldContactHoldCommand)} {{ FieldContactId = {FieldContactId}, HoldId = {HoldId} }}";
}

public sealed class PlaceFieldContactHoldCommandValidator : AbstractValidator<PlaceFieldContactHoldCommand>
{
    public PlaceFieldContactHoldCommandValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Give the reason to hold this field contact.").MaximumLength(FieldContact.ReasonMaxLength);
        RuleFor(x => x.ReviewOn).NotEmpty().WithMessage("Choose the day by which the hold is reviewed.");
    }
}

public sealed class ReleaseFieldContactHoldCommandValidator : AbstractValidator<ReleaseFieldContactHoldCommand>
{
    public ReleaseFieldContactHoldCommandValidator()
    {
        RuleFor(x => x.HoldId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Give the reason to release this hold.").MaximumLength(FieldContact.ReasonMaxLength);
    }
}

public sealed class FieldContactHoldHandlers(FieldContactServices services) :
    IRequestHandler<PlaceFieldContactHoldCommand, FieldContactHoldSavedDto>,
    IRequestHandler<ReleaseFieldContactHoldCommand, FieldContactHoldSavedDto>
{
    public async Task<FieldContactHoldSavedDto> Handle(PlaceFieldContactHoldCommand request, CancellationToken cancellationToken)
    {
        var contact = await FindAsync(request.FieldContactId, cancellationToken);
        var hold = contact.PlaceHold(request.Reason, request.ReviewOn, services.Db.Access.FieldContactCutoffs.Today, services.Modification);
        services.Db.FieldContactHolds.Add(hold);
        return await SaveAsync(contact, hold, cancellationToken);
    }

    public async Task<FieldContactHoldSavedDto> Handle(ReleaseFieldContactHoldCommand request, CancellationToken cancellationToken)
    {
        var contact = await FindAsync(request.FieldContactId, cancellationToken);
        var hold = await services.Db.FieldContactHolds
                       .FirstOrDefaultAsync(h => h.Id == request.HoldId && h.FieldContactId == contact.Id, cancellationToken)
                   ?? throw new InvalidOperationException("Hold not found.");
        contact.ReleaseHold(hold, request.Reason, services.Modification);
        return await SaveAsync(contact, hold, cancellationToken);
    }

    /// <summary>The contact as the retention queue shows it, expired or with a hold to release, or as the caller sees it anywhere.</summary>
    private async Task<FieldContact> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await services.Db.FieldContacts.ReadExpired(services.Db.Access).FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
        ?? await services.Db.FieldContacts.ReadHeld(services.Db.Access).FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
        ?? await FieldContactRules.FindAsync(services.Db, id, cancellationToken, includeDeleted: true);

    private async Task<FieldContactHoldSavedDto> SaveAsync(FieldContact contact, FieldContactHold hold, CancellationToken cancellationToken)
    {
        // The contact's own row is written too, so that of a hold and a disposal made at once only one is saved.
        services.Db.TouchConcurrencyToken(contact);
        await services.Db.SaveChangesAsync(cancellationToken);
        var expired = await services.Db.FieldContacts.AsNoTracking().ReadExpired(services.Db.Access)
            .AnyAsync(c => c.Id == contact.Id, cancellationToken);
        return new FieldContactHoldSavedDto(contact.Id, hold.Id, expired);
    }
}
