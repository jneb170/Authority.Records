using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.FieldContacts.Commands;

/// <summary>
/// Proposes the disposal of up to a page of expired contacts (roadmap 1.17, D20), under an item of the agency's retention schedule. Nothing is
/// removed until it is confirmed, by somebody else unless the agency lets one person do both.
/// </summary>
/// <param name="Reason">Why. It is kept with the record of the disposal when the contacts are gone, so it should name nobody.</param>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.Change)]
public sealed record ProposeFieldContactDisposalCommand(
    IReadOnlyList<Guid> FieldContactIds,
    [property: AuditRedact(AuditMask.Omit)] string ScheduleItem,
    [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest<FieldContactDisposalSavedDto>, IRateLimitedCommand, ITargetsRecords, IAuditSubjectSource
{
    public IEnumerable<RecordTarget> Targets => (FieldContactIds ?? []).Distinct().Select(RecordTarget.FieldContact);
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.FieldContact, FieldContactIds);
    public override string ToString() => $"{nameof(ProposeFieldContactDisposalCommand)} {{ FieldContacts = {FieldContactIds?.Count ?? 0} }}";
}

/// <summary>
/// Confirms a disposal, which carries it out: what its contacts say of anybody is removed everywhere it is kept, for good (D20). Refused whole
/// when one of them may not be disposed of any more.
/// </summary>
/// <param name="ExpectedVersion">The version of the disposal the caller read.</param>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContactDisposal, SubjectKey = nameof(DisposalId))]
public sealed record ConfirmFieldContactDisposalCommand(Guid DisposalId, Guid ExpectedVersion) : IRequest<FieldContactDisposalSavedDto>;

/// <summary>Takes a proposed disposal back (D20). Nothing was removed.</summary>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.Change, Subject = AuditSubjects.FieldContactDisposal, SubjectKey = nameof(DisposalId))]
public sealed record WithdrawFieldContactDisposalCommand(Guid DisposalId) : IRequest<FieldContactDisposalSavedDto>;

public sealed class ProposeFieldContactDisposalCommandValidator : AbstractValidator<ProposeFieldContactDisposalCommand>
{
    public ProposeFieldContactDisposalCommandValidator()
    {
        RuleFor(x => x.FieldContactIds).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Choose the field contacts to dispose of.")
            .Must(ids => ids.Distinct().Count() <= ListPaging.MaxPageSize)
            .WithMessage($"Propose at most {ListPaging.MaxPageSize} field contacts at a time.")
            .Must(ids => !ids.Contains(Guid.Empty)).WithMessage("One of the field contacts has no id.");
        RuleFor(x => x.ScheduleItem)
            .NotEmpty().WithMessage("Give the retention schedule item these field contacts are disposed of under.")
            .MaximumLength(FieldContactDisposal.ScheduleItemMaxLength)
            // Everybody who answers for retention is shown it, where the reason is kept from some, so it is a code and no place for words about a contact.
            .Must(item => string.IsNullOrWhiteSpace(item)
                          || (item.Any(char.IsDigit) && item.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' or '/' or '(' or ')' or ':' or '#')))
            .WithMessage("Give the item's code in the retention schedule: letters, figures and - . / ( ) : # only, with a figure among them.");
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Give the reason to dispose of these field contacts.")
            .MaximumLength(FieldContactDisposal.ReasonMaxLength);
    }
}

public sealed class ConfirmFieldContactDisposalCommandValidator : AbstractValidator<ConfirmFieldContactDisposalCommand>
{
    public ConfirmFieldContactDisposalCommandValidator()
    {
        RuleFor(x => x.DisposalId).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotEmpty().WithMessage("Send the version of the disposal you read.");
    }
}

public sealed class WithdrawFieldContactDisposalCommandValidator : AbstractValidator<WithdrawFieldContactDisposalCommand>
{
    public WithdrawFieldContactDisposalCommandValidator() => RuleFor(x => x.DisposalId).NotEmpty();
}

public sealed class FieldContactDisposalHandlers(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IFieldContactRemoval removal, TimeProvider? clock = null) :
    IRequestHandler<ProposeFieldContactDisposalCommand, FieldContactDisposalSavedDto>,
    IRequestHandler<ConfirmFieldContactDisposalCommand, FieldContactDisposalSavedDto>,
    IRequestHandler<WithdrawFieldContactDisposalCommand, FieldContactDisposalSavedDto>
{
    private const string ProposeAgain = "Reload the queue and choose again.";
    private const string NothingRemoved = "Nothing was removed. Withdraw this proposal, and propose again what the queue still lists.";

    private DateTime NowUtc => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    public async Task<FieldContactDisposalSavedDto> Handle(ProposeFieldContactDisposalCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var now = NowUtc;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var ids = request.FieldContactIds.Distinct().ToList();
        var contacts = await FieldContactDisposalRules.ReadToDisposeOfAsync(
            db, FieldContactDisposalRules.AccessNow(db, settings, now), ids, ProposeAgain, cancellationToken, tracked: true);
        await FieldContactDisposalRules.EnsureNotProposedAsync(db, contacts, cancellationToken);
        // Their own rows are written too, so that of two proposals of a contact made at once only one is saved.
        foreach (var contact in contacts)
            db.TouchConcurrencyToken(contact);

        var words = (await FieldContactDisposalRules.WordsAsync(db, ids, cancellationToken))(ids);
        var disposal = FieldContactDisposal.Propose(
            tenant.GetJurisdictionId(), agencyId, contacts, request.ScheduleItem, request.Reason,
            FieldContactDisposalRules.AsksForAnotherUser(settings), now, tenant.GetUserId());
        disposal.Reword(words.Text(disposal.ScheduleItem)!, words.Text(disposal.Reason));
        db.FieldContactDisposals.Add(disposal);
        await db.SaveChangesAsync(cancellationToken);
        return Saved(disposal);
    }

    public async Task<FieldContactDisposalSavedDto> Handle(ConfirmFieldContactDisposalCommand request, CancellationToken cancellationToken)
    {
        // The demo is one database that every visitor shares, as for a court order: nobody may remove anything from it for good.
        if (currentUser.IsDemoUser)
            throw new DomainException(FieldContactDisposal.Code, "A disposal cannot be carried out in the demo: every visitor shares its records.");

        var userId = tenant.GetUserId();
        var now = NowUtc;
        // Before anybody's record is held: most refusals are found here.
        var asRead = await FieldContactDisposalRules.FindAsync(db, request.DisposalId, cancellationToken, tracked: false);
        asRead.EnsureMayConfirm(request.ExpectedVersion, await AnotherUserAsync(cancellationToken), userId);

        // A rebuild of the read models would write back the rows it read before the contacts went, so neither starts while the other runs. Nor do two
        // disposals, or a disposal and a court order that is being carried out.
        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(asRead.JurisdictionId)
            ?? throw new DomainException(FieldContactDisposal.BusyCode, "Records are being removed or rebuilt at this moment. Nothing was removed by this. Try again in a minute.");
        var ids = asRead.Lines.Select(l => l.FieldContactId).ToList();
        await using var run = await removal.BeginAsync(db, ids, cancellationToken);

        // From here everything is asked again, of the tables themselves and of the settings as they are now.
        var disposal = await FieldContactDisposalRules.FindAsync(db, request.DisposalId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, disposal.AgencyId, cancellationToken);
        var askAnother = FieldContactDisposalRules.AsksForAnotherUser(settings);
        disposal.EnsureMayConfirm(request.ExpectedVersion, askAnother, userId);
        if (ids.Count != disposal.ContactCount) // a court order took one away, its line with it
            throw new DomainException(FieldContactDisposal.SelectionChangedCode, $"This proposal names a field contact that is gone. {NothingRemoved}");
        var contacts = await FieldContactDisposalRules.ReadToDisposeOfAsync(
            db, FieldContactDisposalRules.AccessNow(db, settings, now), ids, NothingRemoved, cancellationToken, tracked: true);

        // The pseudonyms are found through the links, which go: what was typed is written now as anybody may read it later.
        var words = (await FieldContactDisposalRules.WordsAsync(db, ids, cancellationToken))(ids);
        var zone = FieldContactRules.RetentionOf(settings).Zone;
        await run.RemoveAsync(contacts, zone, now, cancellationToken);
        disposal.Reword(words.Text(disposal.ScheduleItem)!, words.Text(disposal.Reason));
        disposal.Confirm(request.ExpectedVersion, askAnother, now, userId);
        await db.SaveChangesAsync(cancellationToken);
        await run.CommitAsync(cancellationToken);
        return Saved(disposal);
    }

    public async Task<FieldContactDisposalSavedDto> Handle(WithdrawFieldContactDisposalCommand request, CancellationToken cancellationToken)
    {
        var disposal = await FieldContactDisposalRules.FindAsync(db, request.DisposalId, cancellationToken);
        disposal.Withdraw(NowUtc, tenant.GetUserId());
        await db.SaveChangesAsync(cancellationToken);
        return Saved(disposal);
    }

    private async Task<bool> AnotherUserAsync(CancellationToken cancellationToken) =>
        FieldContactDisposalRules.AsksForAnotherUser(await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken));

    private static FieldContactDisposalSavedDto Saved(FieldContactDisposal disposal) =>
        new(disposal.Id, disposal.Status, disposal.ContactCount, disposal.ContentVersion);
}
