using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.EntryTypes;

/// <summary>The type a draft began from, or was last changed to (roadmap 4.13, entry by type, E5): shown on a draft only.</summary>
/// <param name="Name">The type's name as it is now, an administrator's words.</param>
/// <param name="Pattern">The pattern kept with the report, in case the type was changed since.</param>
public sealed record IncidentEntryTypeDto(Guid Id, string Name, string Pattern);

/// <summary>An offense a change of type put on the report.</summary>
public sealed record EntryTypeAddedOffenseDto(Guid Id, string OffenseCode);

/// <summary>
/// What the officer had answered on an offense a change of type took off, and no other offense took over (E10). The page says so:
/// the answers are gone from the report.
/// </summary>
/// <param name="Elements">The NIBRS data elements that were answered ("7", "8A", "24" for a victim connected to the offense): never the answers.</param>
public sealed record EntryTypeAnswersLeftBehindDto(Guid OffenseId, string OffenseCode, IReadOnlyList<string> Elements);

/// <summary>
/// What a change of a draft's type did (E10). Of what was asked to go, an offense or a charge went only if the old type put it
/// on and nobody had changed it since; the rest stayed and is named here, so the page can say so.
/// </summary>
/// <param name="Version">The report's version after the change, to send with the next save.</param>
/// <param name="KeptOffenseIds">Asked to go, and stayed: the officer added or changed each.</param>
/// <param name="AlreadyReportedOffenseCodes">Codes the new type would have put on that the report already has; they stay as they are.</param>
/// <param name="KeptChargeIds">Asked to go, and stayed: the officer chose each.</param>
/// <param name="AlreadyLinkedChargeIds">Charges the new type would have put on that the report already has.</param>
/// <param name="AnswersLeftBehind">The officer's own answers that went with an offense and were not carried to another, an entry for each such offense.</param>
public sealed record IncidentEntryTypeChangeDto(
    Guid IncidentId,
    Guid Version,
    IncidentEntryTypeDto EntryType,
    IReadOnlyList<Guid> RemovedOffenseIds,
    IReadOnlyList<Guid> KeptOffenseIds,
    IReadOnlyList<EntryTypeAddedOffenseDto> AddedOffenses,
    IReadOnlyList<string> AlreadyReportedOffenseCodes,
    IReadOnlyList<Guid> RemovedChargeIds,
    IReadOnlyList<Guid> KeptChargeIds,
    IReadOnlyList<Guid> AddedChargeIds,
    IReadOnlyList<Guid> AlreadyLinkedChargeIds,
    IReadOnlyList<EntryTypeAnswersLeftBehindDto> AnswersLeftBehind);

/// <summary>
/// Changes the type of a draft (roadmap 4.13, entry by type, E10): a change to the report, under its lock as any change to a draft
/// is (refused while somebody else holds it), its version and the caller's scope, refused once the report is past Draft. The page sends what the old type put on that should go and what the new
/// type puts on. Nothing the officer chose is removed: an offense or charge goes only while it is on the report's list of
/// filled-in answers and untouched (E13). What the new type puts on is listed as filled in from the type, never as the officer's.
/// </summary>
/// <param name="ExpectedVersion">The version of the report the dialog was opened on.</param>
/// <param name="RemoveOffenseIds">The report's offenses to take off, by id.</param>
/// <param name="RemoveChargeIds">The charges to take off, by the charge's id.</param>
/// <param name="AddOffenseCodes">The NIBRS offense codes the new type puts on: its pattern's, or its kind's where one is chosen ahead.</param>
/// <param name="AddChargeIds">
/// The charge the new type puts on: only where the type names exactly one an officer is offered today (E3). Two or more are a
/// list the officer chooses from, and what they choose is theirs, saved with the report as any charge is.
/// </param>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ChangeIncidentEntryTypeCommand(
    Guid IncidentId,
    Guid EntryTypeId,
    Guid? ExpectedVersion,
    IReadOnlyList<Guid>? RemoveOffenseIds = null,
    IReadOnlyList<Guid>? RemoveChargeIds = null,
    [property: AuditKeep] IReadOnlyList<string>? AddOffenseCodes = null,
    IReadOnlyList<Guid>? AddChargeIds = null) : IRequest<IncidentEntryTypeChangeDto>, ITargetsRecords
{
    /// <summary>The refusal of a charge the new type does not put on a report by itself.</summary>
    public const string ChargeNotOfTypeCode = "incident.entry-type.charge";

    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class ChangeIncidentEntryTypeCommandValidator : AbstractValidator<ChangeIncidentEntryTypeCommand>
{
    /// <summary>More than a report's type could have put on, and few enough to check one by one.</summary>
    private const int MaxListed = 50;

    public ChangeIncidentEntryTypeCommandValidator()
    {
        RuleFor(c => c.IncidentId).NotEmpty();
        RuleFor(c => c.EntryTypeId).NotEmpty();
        RuleFor(c => c.ExpectedVersion).RequiredRecordVersion();
        RuleFor(c => c.RemoveOffenseIds).Must(l => l is null || l.Count <= MaxListed).WithMessage($"List at most {MaxListed} offenses.");
        RuleFor(c => c.RemoveChargeIds).Must(l => l is null || l.Count <= MaxListed).WithMessage($"List at most {MaxListed} charges.");
        RuleFor(c => c.AddOffenseCodes).Must(l => l is null || l.Count <= MaxListed).WithMessage($"List at most {MaxListed} offense codes.");
        RuleFor(c => c.AddChargeIds).Must(l => l is null || l.Count <= 1)
            .WithMessage("A type puts at most one charge on a report. Where it names two or more, the officer chooses.");
        RuleForEach(c => c.RemoveOffenseIds).NotEmpty();
        RuleForEach(c => c.RemoveChargeIds).NotEmpty();
        RuleForEach(c => c.AddOffenseCodes).NotEmpty().MaximumLength(3);
        RuleForEach(c => c.AddChargeIds).NotEmpty();
    }
}

public sealed class ChangeIncidentEntryTypeHandler(
    IApplicationDbContext db, ITenantProvider tenant, IModificationContext context, TimeProvider? clock = null)
    : IRequestHandler<ChangeIncidentEntryTypeCommand, IncidentEntryTypeChangeDto>
{
    public async Task<IncidentEntryTypeChangeDto> Handle(ChangeIncidentEntryTypeCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        // A type of the report's own agency: any other is not found, as if it did not exist.
        var type = await db.ReportEntryTypes.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == request.EntryTypeId && t.AgencyId == incident.AgencyId, cancellationToken)
            ?? throw EntryTypeRules.NotFound();

        // The report's own rules first (Draft, the lock, the version, a type that is on): nothing is read or changed before them.
        var change = incident.ChangeEntryType(
            type, request.RemoveOffenseIds ?? [], request.AddOffenseCodes ?? [], request.ExpectedVersion!.Value, context);

        var userId = tenant.GetUserId();
        var removeChargeIds = (request.RemoveChargeIds ?? []).Distinct().ToList();
        var links = await db.IncidentChargeLinks.Where(l => l.IncidentId == incident.Id).ToListAsync(cancellationToken);
        var removedCharges = new List<Guid>();
        var keptCharges = new List<Guid>();
        foreach (var link in links.Where(l => removeChargeIds.Contains(l.ChargeId)).ToList())
        {
            // The officer's own charge stays: one they chose, or took off and put back (a new link, and theirs).
            if (!incident.IsUntouchedChargeOfType(link.Id, link.ChargeId))
            {
                keptCharges.Add(link.ChargeId);
                continue;
            }
            link.Unlink(userId);
            db.IncidentChargeLinks.Remove(link);
            links.Remove(link);
            incident.ForgetFilledAnswers(link.Id);
            removedCharges.Add(link.ChargeId);
        }

        var addedCharges = new List<Guid>();
        var alreadyLinked = new List<Guid>();
        if ((request.AddChargeIds ?? []).Distinct().ToList() is { Count: > 0 } addChargeIds)
        {
            var offered = (await EntryTypeCharges.ReadAsync(db, incident.AgencyId, [type], clock, cancellationToken)).OfferedOf(type);
            if (offered.Count != 1 || addChargeIds.Any(id => id != offered[0].Id))
                throw new DomainException(ChangeIncidentEntryTypeCommand.ChargeNotOfTypeCode, offered.Count > 1
                    ? $"The type \"{type.Name}\" names {offered.Count} charges, so it puts none on by itself. Choose the charge on the report."
                    : $"That charge is not the one the type \"{type.Name}\" puts on a report.");

            var chargeId = offered[0].Id!.Value;
            if (links.Any(l => l.ChargeId == chargeId))
            {
                alreadyLinked.Add(chargeId);
            }
            else
            {
                var charges = await db.Charges.AsNoTracking()
                    .Where(c => c.Id == chargeId && c.AgencyId == incident.AgencyId).ToListAsync(cancellationToken);
                if (charges.Count != 1)
                    throw new InvalidOperationException(ChargeAvailability.NotFoundMessage);
                await ChargeAvailability.EnsureOfferedAsync(db, incident.AgencyId, charges, cancellationToken);
                // In effect on the day the report says it happened, as for any charge put on a report.
                await ChargeAvailability.EnsureInEffectAsync(db, incident, charges, cancellationToken);
                var link = new IncidentChargeLink(incident.JurisdictionId, incident.Id, chargeId, userId);
                db.IncidentChargeLinks.Add(link);
                incident.NoteFilledAnswer(IncidentFilledAnswer.Charge, link.Id, chargeId.ToString("N"), FilledAnswerKind.FromType, context);
                addedCharges.Add(chargeId);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new IncidentEntryTypeChangeDto(
            incident.Id, incident.ContentVersion, new IncidentEntryTypeDto(type.Id, type.Name, type.Pattern),
            change.RemovedOffenseIds, change.KeptOffenseIds,
            [.. change.AddedOffenses.Select(o => new EntryTypeAddedOffenseDto(o.Id, o.OffenseCode))], change.AlreadyReportedCodes,
            removedCharges, keptCharges, addedCharges, alreadyLinked,
            [.. change.AnswersLeftBehind.Select(l => new EntryTypeAnswersLeftBehindDto(l.OffenseId, l.OffenseCode, l.Elements))]);
    }
}
