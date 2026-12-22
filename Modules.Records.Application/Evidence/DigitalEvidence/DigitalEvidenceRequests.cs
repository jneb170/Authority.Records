using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Involvements;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.DigitalEvidence;

/// <summary>
/// Names on an incident a recording, a set of photographs or an extraction that another system holds (roadmap 1.11, D22):
/// <c>records.write</c> at a scope that covers the incident, on one the caller can read. Refused once it is voided or archived, as
/// the report's people and vehicles are; allowed on a closed or approved one, and while the report waits for review (owner, 22
/// December 2026): footage is often exported after the report is written, and naming it changes nothing the report says. No address
/// is taken: the link is built when the reference is read, from the agency's template for the system.
/// </summary>
/// <param name="ExternalId">The system's id for it, at most 100 characters: never repeated in an audit row.</param>
/// <param name="CapturedAtUtc">When it was captured, a UTC instant.</param>
/// <param name="Sha256">The SHA-256 of an exported copy, if one was made.</param>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record AddDigitalEvidenceReferenceCommand(
    Guid IncidentId,
    string SystemCode,
    [property: AuditRedact(AuditMask.Omit)] string ExternalId,
    string CategoryCode,
    DateTime CapturedAtUtc,
    [property: AuditRedact(AuditMask.Omit)] string? Sha256) : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The incident, whose scope the permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>
/// Withdraws a reference recorded wrongly, with the reason (roadmap 1.11, D22): under the same rules as adding one. The row is kept
/// and is still read with <see cref="GetDigitalEvidenceReferencesQuery.IncludeWithdrawn"/>, without a link.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record WithdrawDigitalEvidenceReferenceCommand(
    Guid IncidentId, Guid ReferenceId, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The incident, whose scope the permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>The digital evidence an incident names (roadmap 1.11, D22), newest capture last: a view of the report.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetDigitalEvidenceReferencesQuery(Guid IncidentId, bool IncludeWithdrawn = false) : IRequest<IReadOnlyList<DigitalEvidenceReferenceDto>>;

/// <summary>One reference to digital evidence on an incident (roadmap 1.11, D22).</summary>
/// <param name="SystemCode">The system that holds it, a value of the <c>DigitalEvidenceSystem</c> picklist.</param>
/// <param name="ExternalId">
/// The system's id for it; null when it names a victim whose pseudonym the caller is shown instead (<paramref name="ExternalIdWithheld"/>).
/// </param>
/// <param name="CategoryCode">What it shows, a value of the <c>DigitalEvidenceCategory</c> picklist.</param>
/// <param name="Link">
/// Built from the agency's template for the system when the reference is read; null when the system has none, when the id is withheld
/// and on a withdrawn reference.
/// </param>
/// <param name="RecordedByName">Null when the account has no name, or is gone.</param>
public sealed record DigitalEvidenceReferenceDto(
    Guid Id,
    string SystemCode,
    string? ExternalId,
    bool ExternalIdWithheld,
    string CategoryCode,
    DateTime CapturedAtUtc,
    string? Sha256,
    string? Link,
    DateTime RecordedAtUtc,
    Guid RecordedByUserId,
    string? RecordedByName,
    DateTime? WithdrawnAtUtc,
    Guid? WithdrawnByUserId,
    string? WithdrawnByName,
    string? WithdrawalReason);

public sealed class AddDigitalEvidenceReferenceValidator : AbstractValidator<AddDigitalEvidenceReferenceCommand>
{
    public AddDigitalEvidenceReferenceValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.SystemCode).NotEmpty().WithMessage("Choose the system that holds it.").MaximumLength(DigitalEvidenceReference.CodeMaxLength);
        RuleFor(x => x.ExternalId).Custom((id, context) =>
        {
            if (DigitalEvidenceReference.ExternalIdProblem(id?.Trim() ?? string.Empty) is { } problem)
                context.AddFailure(problem);
        });
        RuleFor(x => x.CategoryCode).NotEmpty().WithMessage("Choose what it shows.").MaximumLength(DigitalEvidenceReference.CodeMaxLength);
        RuleFor(x => x.CapturedAtUtc).Custom((captured, context) =>
        {
            if (DigitalEvidenceReference.CapturedProblem(captured, DateTime.UtcNow) is { } problem)
                context.AddFailure(problem);
        });
        RuleFor(x => x.Sha256).Must(hash => string.IsNullOrWhiteSpace(hash) || DigitalEvidenceReference.IsSha256(hash.Trim()))
            .WithMessage(DigitalEvidenceReference.Sha256Problem);
    }
}

public sealed class WithdrawDigitalEvidenceReferenceValidator : AbstractValidator<WithdrawDigitalEvidenceReferenceCommand>
{
    public WithdrawDigitalEvidenceReferenceValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.ReferenceId).NotEmpty();
        RuleFor(x => x.Reason).Custom((reason, context) =>
        {
            if (DigitalEvidenceReference.ReasonProblem(reason?.Trim() ?? string.Empty) is { } problem)
                context.AddFailure(problem);
        });
    }
}

public sealed class GetDigitalEvidenceReferencesValidator : AbstractValidator<GetDigitalEvidenceReferencesQuery>
{
    public GetDigitalEvidenceReferencesValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

internal static class DigitalEvidenceRules
{
    public const string DuplicateCode = "digital-evidence.duplicate";
    public const string LimitCode = "digital-evidence.limit";
    public const string NotFound = "Digital evidence reference not found.";

    /// <summary>
    /// The incident's agency, when the caller may write to its report: not found for another agency's incident or one the caller
    /// cannot read, refused once voided (the report's own guard) or archived.
    /// </summary>
    public static async Task<Guid> WritableIncidentAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        var agencyId = await InvolvementRules.ResolveWritableOwnerAgencyAsync(db, InvolvementOwnerTypes.Incident, incidentId, cancellationToken);
        if (await db.Incidents.AsNoTracking().AnyAsync(i => i.Id == incidentId && i.Status == RecordStatus.Archived, cancellationToken))
            throw new InvalidOperationException("The incident is archived and can no longer be changed.");
        return agencyId;
    }

    public static DomainException Duplicate(Exception? inner = null)
    {
        const string message = "This incident already names that id in that system. Withdraw the reference it has to record it again.";
        return inner is null ? new DomainException(DuplicateCode, message) : new DomainException(DuplicateCode, message, inner);
    }
}

public sealed class AddDigitalEvidenceReferenceHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<AddDigitalEvidenceReferenceCommand, Guid>
{
    public async Task<Guid> Handle(AddDigitalEvidenceReferenceCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await DigitalEvidenceRules.WritableIncidentAsync(db, request.IncidentId, cancellationToken);
        var system = await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.DigitalEvidenceSystem, request.SystemCode,
            "digital-evidence.system", "Choose the system from the agency's list.", cancellationToken);
        var category = await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.DigitalEvidenceCategory, request.CategoryCode,
            "digital-evidence.category", "Choose what it shows from the agency's list.", cancellationToken);

        var reference = DigitalEvidenceReference.Add(
            tenant.GetJurisdictionId(), agencyId, request.IncidentId, system, request.ExternalId, category,
            EvidenceItemRules.OccurredUtc(request.CapturedAtUtc)!.Value, request.Sha256, tenant.GetUserId(), DateTime.UtcNow);
        if (await IsNamedAsync(reference, cancellationToken))
            throw DigitalEvidenceRules.Duplicate();
        if (await db.DigitalEvidenceReferences.AsNoTracking().CountAsync(r => r.AgencyId == agencyId && r.IncidentId == request.IncidentId, cancellationToken)
            >= DigitalEvidenceReference.MaxPerIncident)
            throw new DomainException(DigitalEvidenceRules.LimitCode, $"An incident names at most {DigitalEvidenceReference.MaxPerIncident} recordings, "
                + "withdrawn ones included. Name the case or folder that holds the rest in its system instead.");
        db.DigitalEvidenceReferences.Add(reference);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // The same recording named twice at once: the unique index on those in force refused the second, which is answered as a
            // repeat is.
            if (await IsNamedAsync(reference, cancellationToken))
                throw DigitalEvidenceRules.Duplicate(ex);
            throw;
        }
        return reference.Id;
    }

    /// <summary>Whether the incident already names the recording in a reference that was not withdrawn.</summary>
    private Task<bool> IsNamedAsync(DigitalEvidenceReference reference, CancellationToken cancellationToken) =>
        db.DigitalEvidenceReferences.AsNoTracking().AnyAsync(r => r.AgencyId == reference.AgencyId && r.IncidentId == reference.IncidentId
            && r.SystemCode == reference.SystemCode && r.ExternalId == reference.ExternalId && r.WithdrawnAtUtc == null && r.Id != reference.Id,
            cancellationToken);
}

public sealed class WithdrawDigitalEvidenceReferenceHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<WithdrawDigitalEvidenceReferenceCommand>
{
    public async Task Handle(WithdrawDigitalEvidenceReferenceCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await DigitalEvidenceRules.WritableIncidentAsync(db, request.IncidentId, cancellationToken);
        var reference = await db.DigitalEvidenceReferences.WhereVisibleTo(db.Access)
                            .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.IncidentId == request.IncidentId && r.Id == request.ReferenceId, cancellationToken)
                        ?? throw new InvalidOperationException(DigitalEvidenceRules.NotFound);
        reference.Withdraw(request.Reason, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetDigitalEvidenceReferencesHandler(IApplicationDbContext db, ICurrentUserContext currentUser, IUserLookupService users)
    : IRequestHandler<GetDigitalEvidenceReferencesQuery, IReadOnlyList<DigitalEvidenceReferenceDto>>
{
    public async Task<IReadOnlyList<DigitalEvidenceReferenceDto>> Handle(GetDigitalEvidenceReferencesQuery request, CancellationToken cancellationToken)
    {
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, InvolvementOwnerTypes.Incident, request.IncidentId, cancellationToken))
            throw new InvalidOperationException("Incident record not found.");

        var rows = await db.DigitalEvidenceReferences.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(r => r.IncidentId == request.IncidentId && (request.IncludeWithdrawn || r.WithdrawnAtUtc == null))
            .OrderBy(r => r.CapturedAtUtc).ThenBy(r => r.RecordedAtUtc).ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return [];

        var settings = await AgencySettings.ReadAsync(db, rows[0].AgencyId, cancellationToken);
        var templates = DigitalEvidenceLinks.FromSetting(settings.Effective(ConfigurationKeys.DigitalEvidenceLinkTemplates));
        var names = await users.GetNamesInJurisdictionAsync(
            rows.Select(r => r.RecordedByUserId).Concat(rows.Where(r => r.WithdrawnByUserId is not null).Select(r => r.WithdrawnByUserId!.Value)).Distinct(),
            rows[0].JurisdictionId, cancellationToken);
        // Typed text on an incident (roadmap 1.27): an id or a reason that names a victim who has a pseudonym is not shown to a user
        // who may not see the name. An id is withheld whole, and its link with it: what is left of it would find nothing.
        var screened = (await ScreenPseudonyms.LoadAsync(db, currentUser, [request.IncidentId], cancellationToken)).For(request.IncidentId);

        var hidden = rows.Select(r => r.ExternalId).Where(screened.HidesCode).ToHashSet(StringComparer.Ordinal);
        return rows.Select(r =>
        {
            var withheld = hidden.Contains(r.ExternalId);
            return new DigitalEvidenceReferenceDto(
                r.Id, r.SystemCode, withheld ? null : r.ExternalId, withheld, r.CategoryCode, r.CapturedAtUtc, r.Sha256,
                withheld || r.IsWithdrawn ? null : DigitalEvidenceLinks.LinkFor(templates, r.SystemCode, r.ExternalId),
                r.RecordedAtUtc, r.RecordedByUserId, names.GetValueOrDefault(r.RecordedByUserId),
                r.WithdrawnAtUtc, r.WithdrawnByUserId, r.WithdrawnByUserId is { } by ? names.GetValueOrDefault(by) : null,
                screened.TextWithCodes(r.WithdrawalReason, hidden));
        }).ToList();
    }
}
