using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>Rejects a suggestion, with a reason from the list that fits its kind (D15). It changes no record.</summary>
/// <param name="Revision">The version of what it proposes the reviewer read; refused when dispatch has changed it since.</param>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Change, Subject = AuditSubjects.InterfaceSuggestion, SubjectKey = nameof(SuggestionId))]
public sealed record RejectSuggestionCommand(Guid SuggestionId, int Revision, InterfaceSuggestionRejection Reason) : IRequest;

/// <summary>
/// Undoes an accept (D16), as the person undoing. A change: the fields it changed are put back through the report's own save, refused
/// once one of them differs from what the accept wrote, the place it held is gone, or the report was approved. A report it made: the draft is deleted by the
/// command that deletes any, refused once it is no longer a draft or anything was added to it.
/// </summary>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Change, Subject = AuditSubjects.InterfaceSuggestion, SubjectKey = nameof(SuggestionId))]
public sealed record UndoSuggestionCommand(Guid SuggestionId) : IRequest;

public sealed class RejectSuggestionValidator : AbstractValidator<RejectSuggestionCommand>
{
    public RejectSuggestionValidator()
    {
        RuleFor(x => x.SuggestionId).NotEmpty();
        RuleFor(x => x.Revision).GreaterThan(0);
        RuleFor(x => x.Reason).IsInEnum().NotEqual(InterfaceSuggestionRejection.AnotherReason).WithMessage("Choose a reason.");
    }
}

public sealed class RejectSuggestionHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? time = null) : IRequestHandler<RejectSuggestionCommand>
{
    public async Task Handle(RejectSuggestionCommand request, CancellationToken cancellationToken)
    {
        InterfaceConnectionRules.RequireAgency(tenant);
        var now = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var suggestion = await SuggestionScope.FindAsync(db, request.SuggestionId, cancellationToken);
        suggestion.EnsureFree(now);
        await SuggestionRules.EnsureOpenAsync(db, suggestion, cancellationToken);
        SuggestionRules.EnsureRevision(suggestion, request.Revision);
        suggestion.Reject(tenant.GetUserId(), request.Reason, now);
        await EngineAnswer.PersonAnsweredAsync(db, suggestion, InterfaceAcceptancePersonDid.Rejected, now, cancellationToken);
        await SuggestionRules.SaveAnswerAsync(db, suggestion, now, cancellationToken);
    }
}

public sealed class UndoSuggestionHandler(IApplicationDbContext db, ISender sender, ITenantProvider tenant, ILogger<UndoSuggestionHandler> logger)
    : IRequestHandler<UndoSuggestionCommand>
{
    /// <summary>The refusal once a field the accept changed says something else.</summary>
    public const string ChangedSinceCode = "interface.suggestion.undo-changed";

    /// <summary>The refusal once the report is approved, or was since the accept, whatever became of the approval.</summary>
    public const string ApprovedCode = "interface.suggestion.undo-approved";

    /// <summary>The refusal when the place the report held before was deleted since.</summary>
    public const string PlaceGoneCode = "interface.suggestion.undo-place-gone";

    /// <summary>The refusal once the report it made is more than the draft it made.</summary>
    public const string AddedToCode = "interface.suggestion.undo-added-to";

    public async Task Handle(UndoSuggestionCommand request, CancellationToken cancellationToken)
    {
        InterfaceConnectionRules.RequireAgency(tenant);
        var suggestion = await SuggestionScope.FindAsync(db, request.SuggestionId, cancellationToken);
        suggestion.EnsureAccepted();
        var source = await db.InterfaceRecordSources.AsNoTracking().SingleAsync(s => s.SuggestionId == suggestion.Id, cancellationToken);
        // A field a later release wrote cannot be put back by this one (automatic acceptance, A26): refused before anything is read by it.
        source.EnsureCanBeUndoneHere();
        db.Detach(suggestion);
        if (source.MadeRecord)
            await DeleteDraftAsync(suggestion, source, cancellationToken);
        else
            await PutBackAsync(suggestion, source, cancellationToken);
    }

    private async Task PutBackAsync(InterfaceSuggestion suggestion, InterfaceRecordSource source, CancellationToken cancellationToken)
    {
        var report = await SuggestedReport.ReadAsync(sender, source.RecordId, cancellationToken);
        if (report.ReviewStatus is ReviewStatuses.Approved or ReviewStatuses.Amended
            || await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access)
                .AnyAsync(i => i.Id == source.RecordId && i.ApprovedAtUtc >= source.AcceptedUtc, cancellationToken))
            throw new DomainException(ApprovedCode, "The report was approved, so this can't be undone. Correct the report itself.");
        var now = SuggestedReport.FieldsOf(report);
        var changes = source.Changes;
        if (changes.Any(c => now.Text(c.Field) != c.After))
            throw new DomainException(ChangedSinceCode, "The report was changed after this was accepted, so it can't be undone. Correct the report itself.");
        var before = now.PutBack(changes);
        if (before.LocationId is { } place && place != now.LocationId
            && !await db.Locations.AsNoTracking().AnyAsync(l => l.Id == place && l.JurisdictionId == suggestion.JurisdictionId, cancellationToken))
            throw new DomainException(PlaceGoneCode, "The place the report had before was deleted, so this can't be undone. Correct the report itself.");
        // Against the version just compared, so a save made in between refuses this one.
        await SuggestedReport.SaveAsync(
            sender, report, before, report.Version, new SuggestionStep(suggestion.Id, Undo: true), tenant.GetUserId(), logger, cancellationToken);
    }

    private async Task DeleteDraftAsync(InterfaceSuggestion suggestion, InterfaceRecordSource source, CancellationToken cancellationToken)
    {
        // As its reader: one they may not see, or deleted already, is not found.
        var status = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).Where(i => i.Id == source.RecordId)
            .Select(i => (RecordStatus?)i.Status).FirstOrDefaultAsync(cancellationToken) ?? throw new InvalidOperationException("Incident not found.");
        if (status != RecordStatus.Draft || await DraftAdditions.AnyAsync(db, source.RecordId, suggestion.CallId, cancellationToken))
            throw new DomainException(AddedToCode, "The report was opened or something was added to it, so accepting it can't be undone. Work on the report itself.");
        await sender.Send(new SoftDeleteIncidentCommand(source.RecordId) { UndoesSuggestionId = suggestion.Id }, cancellationToken);
    }
}

/// <summary>
/// Whether anything was added to a draft since an accept made it (D16), so that undoing the accept never takes away anyone's work.
/// What decides is read whatever the reader may see.
/// </summary>
internal static class DraftAdditions
{
    /// <summary>
    /// The first question covers what the report says, its people, property, narratives, files, charges and officers included: whoever
    /// changes any of it is written down as a contributor in the same save (<c>IncidentReviewFreeze</c>), and making the draft writes
    /// none. Correcting its number and moving it to another unit are supervisory acts that make nobody one, add nothing to it, and come
    /// back with it when it is restored, so they don't stop an undo. The others are of the records that name a report without being part of what it says; <c>DraftAdditionsCoverageTests</c>
    /// fails when a new table names one and is not asked about here. The restriction that its unit's default put on it, with the unit on its
    /// access list for that alone, was written by the save that made it (roadmap 1.3, PR 4c) and is nobody's work; lifting it, marking the
    /// draft or changing who is on its list is.
    /// </summary>
    public static async Task<bool> AnyAsync(IApplicationDbContext db, Guid incidentId, Guid callId, CancellationToken cancellationToken)
    {
        var access = db.Access;
        return await db.IncidentContributors.AnyAsync(c => c.IncidentId == incidentId, cancellationToken)
               || await db.Incidents.ReadToDecide(access).AnyAsync(i => i.Id == incidentId && i.Reviews.Any(), cancellationToken)
               || await db.IncidentArrestLinks.AnyAsync(l => l.IncidentId == incidentId, cancellationToken)
               || await db.IncidentCitationLinks.AnyAsync(l => l.IncidentId == incidentId, cancellationToken)
               || await db.Arrests.ReadToDecide(access).AnyAsync(a => a.PrimaryIncidentId == incidentId, cancellationToken)
               || await db.Cases.ReadToDecide(access).AnyAsync(c => c.IncidentId == incidentId, cancellationToken)
               || await db.Warrants.ReadToDecide(access).AnyAsync(w => w.IncidentId == incidentId, cancellationToken)
               || await db.ProtectionOrders.ReadToDecide(access).AnyAsync(o => o.IncidentId == incidentId, cancellationToken)
               || await db.VictimPseudonyms.ReadToDecide(access).AnyAsync(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.OwnerId == incidentId, cancellationToken)
               || await db.EvidenceItems.AnyAsync(e => e.OwnerType == InvolvementOwnerTypes.Incident && e.OwnerId == incidentId, cancellationToken)
               || await db.DigitalEvidenceReferences.AnyAsync(d => d.IncidentId == incidentId, cancellationToken)
               || await db.EvidenceHolds.AnyAsync(h => h.OwnerId == incidentId, cancellationToken)
               || await db.EvidenceHoldReleases.AnyAsync(r => r.OwnerId == incidentId, cancellationToken)
               || await db.FieldContacts.ReadToDecide(access).AnyAsync(c => c.Links.Any(l => l.RecordId == incidentId), cancellationToken)
               || await db.ReleaseCopies.ReadToDecide(access).AnyAsync(c => c.RecordId == incidentId, cancellationToken)
               || await db.ReleaseRequests.AnyAsync(r => r.RecordLinks.Any(l => l.RecordId == incidentId), cancellationToken)
               // The report is the reason a lookup in the state and national files gives (1G.1, D9), which somebody may have to answer for.
               || await db.Lookups.AnyAsync(l => l.RecordId == incidentId, cancellationToken)
               || await db.IssuedPublicOutputs.AnyAsync(o => o.Records.Any(r => r.RecordId == incidentId), cancellationToken)
               || await db.RecordRestrictionLedger.AnyAsync(
                   r => r.RecordId == incidentId
                        && (r.LiftedAtUtc != null || !db.RecordAccessListEntries.Any(
                            e => e.RecordId == incidentId && e.UnitId != null && e.LimitedTo == r.Category && e.AddedAtUtc == r.AppliedAtUtc)),
                   cancellationToken)
               || await db.RecordAccessListEntries.AnyAsync(e => e.RecordId == incidentId && (e.UnitId == null || e.LimitedTo == null), cancellationToken)
               || await db.CallIncidentLinks.AnyAsync(l => l.IncidentId == incidentId && l.CallId != callId, cancellationToken);
    }
}
