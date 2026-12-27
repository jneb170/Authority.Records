using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>
/// Writes dispatch's correction on the report that took the older value from the call, on a connection that accepts by itself (roadmap 1G.0,
/// D17, <see cref="InterfaceConnection.AcceptsAutomatically"/>; off by default): it answers the waiting "Change to a report" suggestion itself,
/// so whatever it does not write waits in the review queue as it would without the choice.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>What it writes</b>: the call number and when it was reported, and only where the report still says what dispatch said before.</item>
/// <item><b>What it leaves to a person</b>, the whole suggestion each time: a corrected address, whose place of the index is chosen by a person
/// (D14); a report that is approved or once was, waits for its review, is closed, or is being edited; one that says something else by now; one
/// where a person has overruled dispatch before (<see cref="OverruledAsync"/>); a value the report cannot hold. The suggestion keeps why
/// (<see cref="InterfaceNoDraftReason"/>). A report sealed or held for a court order is its custodian's, and nothing is said of it.</item>
/// <item><b>Whose word it takes</b>: the connected system's, which the agency chose. A person who uploads a file gets no further than by accepting
/// it themselves: what they may not change or see, their file does not change.</item>
/// <item><b>Who did it</b>: nobody. The audit log and the report's Dispatch part say it was automatic, and a person can undo it (D16).</item>
/// </list>
/// <para>
/// Run as <see cref="CallDraftMaker"/> is, by the same worker. The change, where it came from and the suggestion's answer are one save, which
/// fails whole when the report was changed, locked or submitted meanwhile, or the suggestion answered: the row version of each decides. The
/// engine's save guard lets that one change through (<see cref="InterfaceEngineWork.AllowChange"/>), and no other change to a record.
/// </para>
/// </remarks>
public sealed class CallChangeApplier(IUserDirectory directory, IUserRecordAccess userAccess, TimeProvider? time = null)
{
    private const int ClosedByOrder = (int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Makes the change <paramref name="suggestionId"/> proposes, or says on it why not.</summary>
    /// <exception cref="DbUpdateConcurrencyException">Someone changed the report or answered the suggestion, or dispatch sent the call again, meanwhile.</exception>
    public async Task<EngineAnswerResult> ApplyAsync(
        IApplicationDbContext db, Guid suggestionId, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var (suggestion, ended) = await EngineAnswer.BeginAsync(db, suggestionId, jurisdictionId, agencyId, Now, cancellationToken);
        if (suggestion is null)
            return ended;

        // Switched off since it was asked for: nothing to say, the queue is where such a change waits.
        if (!await EngineAnswer.IsAutomaticAsync(db, suggestion, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, null, cancellationToken);
        var proposed = suggestion.Proposed;
        if (proposed.Any(v => CallSuggestionWriter.PlaceFields.Contains(v.Field)))
            return await EngineAnswer.LeaveAsync(db, suggestion, InterfaceNoDraftReason.PlaceToChoose, cancellationToken);

        // A deleted report opens nothing, a voided one is kept as it was, and one a court order closed is its custodian's: nothing is said of any.
        var report = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(i => i.Id == suggestion.RecordId && i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId, cancellationToken);
        if (report is null || report.Status == RecordStatus.Voided
            || await db.RestrictedRecords.IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(r => r.RecordId == report.Id && (r.Restrictions & ClosedByOrder) != 0, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, null, cancellationToken);

        var before = SuggestedFieldsOfReport.Of(report);
        var toWrite = proposed.Where(v => !before.Says(v.Field, v.Value)).ToList();
        // A person wrote the same meanwhile: nothing is left to answer.
        if (toWrite.Count == 0)
        {
            suggestion.Withdraw(Now);
            await db.SaveChangesAsync(cancellationToken);
            return EngineAnswerResult.LeftToPerson;
        }
        if (toWrite.Any(v => !before.Says(v.Field, v.Earlier)))
            return await EngineAnswer.LeaveAsync(db, suggestion, InterfaceNoDraftReason.ReportDiffers, cancellationToken);
        if (await OverruledAsync(db, report, before, toWrite, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, InterfaceNoDraftReason.DecidedBefore, cancellationToken);
        if (!await SenderMayChangeAsync(db, suggestion, report, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, InterfaceNoDraftReason.UploaderCannotChange, cancellationToken);

        var after = toWrite.Aggregate(before, (held, v) => held.With(v));
        if (after.ReportedOnUtc is { } reported && IncidentTimeRules.InFuture(reported, _time))
            return await EngineAnswer.LeaveAsync(db, suggestion, InterfaceNoDraftReason.ValueNotValid, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        try
        {
            report.CorrectFromDispatch(
                after.CallNumber, after.ReportedOnUtc, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)),
                LockTimeout.FromConfigValue(settings.Effective(ConfigurationKeys.LockTimeoutSeconds)));
        }
        catch (DomainException refusal)
        {
            return await EngineAnswer.LeaveAsync(db, suggestion, ReasonOf(refusal), cancellationToken);
        }

        suggestion.AcceptAsChange(Now);
        db.InterfaceRecordSources.Add(InterfaceRecordSource.Of(suggestion, before.ChangesTo(SuggestedFieldsOfReport.Of(report))));
        using (InterfaceEngineWork.AllowChange(report.Id))
            await db.SaveChangesAsync(cancellationToken);
        return EngineAnswerResult.Made;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Whether a person has overruled dispatch on this report before, so its next word, the same or another, is not written over theirs: they
    /// rejected or undid a correction of it, or the report no longer <paramref name="holds"/> what the last accepted correction of a value to
    /// write said. That is how its officer overrules one, who does not work the queue: they type the older value back on the report. A reviewer
    /// does so by keeping it as they accept the rest.
    /// </summary>
    private static async Task<bool> OverruledAsync(
        IApplicationDbContext db, Incident report, SuggestedFieldsOfReport holds, List<InterfaceProposedValue> toWrite, CancellationToken cancellationToken)
    {
        var answered = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.RecordId == report.Id && s.JurisdictionId == report.JurisdictionId && s.AgencyId == report.AgencyId
                        && s.Kind == InterfaceSuggestionKind.ReportChange
                        && (s.Status == InterfaceSuggestionStatus.Accepted || s.Status == InterfaceSuggestionStatus.Rejected
                            || s.Status == InterfaceSuggestionStatus.Undone))
            .OrderByDescending(s => s.AnsweredUtc).ToListAsync(cancellationToken);
        return answered.Exists(s => s.Status != InterfaceSuggestionStatus.Accepted)
               || toWrite.Exists(v => answered.SelectMany(s => s.Proposed).FirstOrDefault(p => p.Field == v.Field) is { } last
                                      && !holds.Says(last.Field, last.Value));
    }

    /// <summary>
    /// Whether what it proposes came from the connected system, or in a file of a person who could make the change themselves: who holds
    /// <c>incident.write</c> over the agency's reports, and whose permissions let them see this one. An upload takes <c>interface.review</c> alone.
    /// </summary>
    /// <remarks>
    /// The engine works in system mode, where the visibility filters let every record through, so the report's marks are compared with the
    /// uploader's permissions here. Their own part in a restricted report (a grant, its access list) is not asked: such a change waits for a person.
    /// </remarks>
    private async Task<bool> SenderMayChangeAsync(IApplicationDbContext db, InterfaceSuggestion suggestion, Incident report, CancellationToken cancellationToken)
    {
        var message = await db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(m => m.Id == suggestion.MessageId && m.JurisdictionId == suggestion.JurisdictionId && m.AgencyId == suggestion.AgencyId)
            .Select(m => new { m.ReceivedByUserId }).SingleOrDefaultAsync(cancellationToken);
        if (message is null)
            return false;
        if (message.ReceivedByUserId is not { } userId)
            return true;

        var user = (await directory.GetAgencyUsersAsync(suggestion.AgencyId, cancellationToken))
            .FirstOrDefault(u => u.UserId == userId && u.JurisdictionId == suggestion.JurisdictionId);
        if (user is not { IsActive: true })
            return false;
        // As the scope applies in the agency: a supervisor's unit is the whole agency until it organizes access by unit (1.3, D8).
        var access = await userAccess.ForAsync(suggestion.AgencyId, userId, cancellationToken);
        if (access.ScopeFor(Permissions.IncidentWrite) != PermissionScope.Agency || access.ScopeFor(Permissions.IncidentRead) != PermissionScope.Agency)
            return false;
        var marks = await db.RestrictedRecords.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(r => r.RecordId == report.Id).Select(r => r.Restrictions).ToListAsync(cancellationToken);
        return marks.TrueForAll(m => access.UnqualifiedOn(m, report.OwningUnitId) == 0);
    }

    /// <summary>Why the report refused it, of the queue's fixed list: the refusal's own words can name the report.</summary>
    private static InterfaceNoDraftReason ReasonOf(DomainException refusal) => refusal.Code switch
    {
        "record.locked" => InterfaceNoDraftReason.ReportLocked,
        "incident.review.pending" => InterfaceNoDraftReason.ReportInReview,
        Incident.ApprovedForDispatchCode => InterfaceNoDraftReason.ReportApproved,
        Incident.FinishedForDispatchCode => InterfaceNoDraftReason.ReportFinished,
        _ => InterfaceNoDraftReason.ValueNotValid,
    };
}
