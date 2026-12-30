using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>
/// Writes dispatch's correction on the report that took the older value from the call, on a connection whose rule has that done (roadmap
/// 1G.0, D17; PR 22, automatic acceptance: the kind <see cref="InterfaceAcceptanceRegistry.ReportCorrection"/>, off by default): it answers
/// the waiting "Change to a report" suggestion itself, so whatever it does not write waits in the review queue as it would without the choice.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>What it writes</b>: the call number and when it was reported, and only where the report still says what dispatch said before.</item>
/// <item><b>What it leaves to a person</b>, the whole suggestion each time: a corrected address, whose place of the index is chosen by a person
/// (D14); a report that is approved or once was, waits for its review, or is closed; one that says something else by now; one
/// where a person has overruled dispatch before (<see cref="OverruledAsync"/>); a value the report cannot hold. Since PR 22 also: a report
/// that carries any restriction, whoever sent the message; the report of a call about a child, the corrected call or another one the report is
/// linked to (<see cref="CallsAboutAChild"/>); a time moved further than the rule's option;
/// a call number another call's report or another report has (<see cref="CallNumberHolders"/>); and the fourth correction of one report
/// from one call in a day. The suggestion keeps why (<see cref="InterfaceSuggestion.Reason"/>). A report sealed, held for a court order
/// or under a nondisclosure order is its custodian's, and nothing is said of it.</item>
/// <item><b>A report somebody is editing</b> is looked at again each minute for as long as the agency has the engine wait
/// (<c>InterfaceAcceptLockWaitMinutes</c>), then left to a person. The engine never takes or breaks a lock.</item>
/// <item><b>Whose word it takes</b>: the connected system's, which the agency chose. A person who uploads a file gets no further than by accepting
/// it themselves: what they may not change or see, their file does not change.</item>
/// <item><b>Who did it</b>: nobody. The audit log and the report's Dispatch part say it was automatic, and a person can undo it (D16).</item>
/// </list>
/// <para>
/// Run as <see cref="CallDraftMaker"/> is, by the same worker. The change, where it came from and the suggestion's answer are one save, which
/// fails whole when the report was changed, locked or submitted meanwhile, or the suggestion answered: the row version of each decides. The
/// engine's save guard lets that one change through (<see cref="InterfaceEngineWork.AllowChange"/>), and no other change to a record.
/// </para>
/// <para>
/// A restriction and a court order's mark are rows of their own, which the report's row version does not cover. So both are read a second
/// time inside the transaction of the save, after every other check, and the engine gives up when either has appeared. What is left is the
/// instant between that read and the commit.
/// </para>
/// </remarks>
public sealed class CallChangeApplier(IUserDirectory directory, IUserRecordAccess userAccess, TimeProvider? time = null)
{
    /// <summary>The marks of a court order: a report under one is left with nothing said, also to the administrator.</summary>
    internal const int ClosedByOrder = (int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed);

    /// <summary>How many corrections one report takes from one call by itself within <see cref="OftenWithin"/>: the next waits.</summary>
    public const int CorrectionsBeforeOften = 3;

    /// <summary>The time <see cref="CorrectionsBeforeOften"/> is counted over.</summary>
    public static readonly TimeSpan OftenWithin = TimeSpan.FromHours(24);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Makes the change <paramref name="suggestionId"/> proposes, or says on it why not.</summary>
    /// <exception cref="DbUpdateConcurrencyException">Someone changed the report or answered the suggestion, or dispatch sent the call again, meanwhile.</exception>
    public async Task<EngineAnswerResult> ApplyAsync(
        IApplicationDbContext db, Guid suggestionId, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var (suggestion, ended) = await EngineAnswer.BeginAsync(
            db, suggestionId, jurisdictionId, agencyId, InterfaceAcceptanceRegistry.ReportCorrection, Now, cancellationToken);
        if (suggestion is null)
            return ended;

        // Switched off or stopped since it was asked for: nothing to say, the queue is where such a change waits.
        if (await EngineAnswer.RuleAsync(db, suggestion, InterfaceAcceptanceRegistry.ReportCorrection, cancellationToken) is not { } rule)
            return await EngineAnswer.LeaveAsync(db, suggestion, null, null, Now, cancellationToken);
        var proposed = suggestion.Proposed;
        if (proposed.Any(v => CallSuggestionWriter.PlaceFields.Contains(v.Field)))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.PlaceToChoose, Now, cancellationToken);
        // A value this kind does not write (a later release may propose more): the whole change is a person's.
        if (!rule.Kind.AnswersAll(suggestion.Kind, proposed.Select(v => v.Field)))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.NotMade, Now, cancellationToken);

        // A deleted report opens nothing, a voided one is kept as it was, and one a court order closed is its custodian's: nothing is said of any.
        var report = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(i => i.Id == suggestion.RecordId && i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId, cancellationToken);
        if (report is null || report.Status == RecordStatus.Voided || await IsMarkedAsync(db, report, ClosedByOrder, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, null, Now, cancellationToken);
        // Any other restriction (juvenile, sensitive, internal): a person who may see the report decides, whoever sent the message.
        if (await IsMarkedAsync(db, report, ~ClosedByOrder, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.ReportRestricted, Now, cancellationToken);
        // The engine sees every call, so the crosswalk is asked here, of each call the report is linked to and not only of the one corrected.
        if (await CallsAboutAChild.Of(db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency]), db, agencyId, suggestion.CallId, report.Id)
                .AnyAsync(cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.CallAboutChild, Now, cancellationToken);
        var call = await db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .SingleAsync(c => c.Id == suggestion.CallId && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId, cancellationToken);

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
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.ReportDiffers, Now, cancellationToken);
        if (await OverruledAsync(db, report, before, toWrite, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.DecidedBefore, Now, cancellationToken);
        if (!await SenderMayChangeAsync(db, suggestion, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.UploaderCannotChange, Now, cancellationToken);

        var after = toWrite.Aggregate(before, (held, v) => held.With(v));
        if (after.ReportedOnUtc is { } reported && IncidentTimeRules.InFuture(reported, _time))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.ValueNotValid, Now, cancellationToken);
        // Further than the rule allows: more often a wrong date than a correction.
        if (before.ReportedOnUtc is { } was && after.ReportedOnUtc is { } willBe
            && (willBe - was).Duration() > TimeSpan.FromHours(rule.Options[InterfaceAcceptanceRegistry.LargestTimeChangeHours]))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.LargeChange, Now, cancellationToken);
        if (toWrite.Exists(v => v.Field == CallForServiceMessage.CallNumber)
            && await CallNumberHolders.OfAsync(db, call, report.Id, after.CallNumber, cancellationToken) is { Count: > 0 } holders)
        {
            // Of a report a court order closed nothing is said, so where only such reports have the number the reason kept is the general one.
            var open = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                .Where(i => holders.Contains(i.Id) && i.AgencyId == agencyId)
                .AnyAsync(i => !db.RestrictedRecords.Any(r => r.RecordId == i.Id && r.AgencyId == agencyId && (r.Restrictions & ClosedByOrder) != 0), cancellationToken);
            return await EngineAnswer.LeaveAsync(
                db, suggestion, rule, open ? InterfaceNoDraftReason.NumberInUse : InterfaceNoDraftReason.NotMade, Now, cancellationToken);
        }
        if (await CorrectionsTakenAsync(db, suggestion, report, rule.WritesNothing, cancellationToken) >= CorrectionsBeforeOften)
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.CorrectedOften, Now, cancellationToken);

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var lockTimeout = LockTimeout.FromConfigValue(settings.Effective(ConfigurationKeys.LockTimeoutSeconds));
        // What the report itself refuses is said before anything is counted: a change that would not be made uses up no limit and stops
        // nothing, and a trial says of it what the act would. The marks of a court order are read again first, since a refusal has a word.
        if (await IsMarkedAsync(db, report, ClosedByOrder, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, null, Now, cancellationToken);
        try
        {
            report.EnsureDispatchCorrectionFits(after.CallNumber, after.ReportedOnUtc, lockTimeout);
        }
        catch (DomainException refusal) when (refusal.Code == LockedCode && !rule.WritesNothing)
        {
            // Somebody is editing it: the report is as it was, and the engine looks again in a minute for as long as the agency
            // says. Once that has passed it is a person's, which is the decision (PR 23, A9).
            var looksAgain = suggestion.TryAgainAfterLock(Now, TimeSpan.FromMinutes(InterfaceSettings.From(settings).AcceptLockWaitMinutes));
            if (!looksAgain)
                return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.ReportLocked, Now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return EngineAnswerResult.WaitsForLock;
        }
        catch (DomainException refusal)
        {
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, ReasonOf(refusal), Now, cancellationToken);
        }
        // On trial, and while acceptance is stopped, that is all (PR 23, A10, A16): the decision is kept and nothing else is written.
        // Somebody editing the report was noted and is not waited for.
        if (rule.WritesNothing)
            return await EngineAnswer.WouldAcceptAsync(db, suggestion, rule, Now, cancellationToken);
        // The limits are counted before the act: one that is reached stops the connection's acceptance, and this change waits too.
        if (await AcceptanceLimits.ReachedAsync(db, suggestion, settings, Now, cancellationToken) is { } reached)
            return await AcceptanceLimits.StopAsync(db, suggestion, rule, reached, Now, cancellationToken);
        // The save guard lets this report's correction through for as long as the transaction and what follows its commit take: the
        // read models' copies of the report are written then, by the handlers of what the save raised. Nothing else of the report can
        // be saved under it meanwhile: the correction checks everything before it writes a field, so a path below that leaves the
        // suggestion to a person saves the suggestion alone.
        using var allowed = InterfaceEngineWork.AllowChange(report.Id);
        return await db.InOneTransactionAsync(
            async inTransaction =>
            {
                // The second look (see the remarks): a mark set since the checks above stops the write, with the same word or none.
                if (await IsMarkedAsync(db, report, ClosedByOrder, inTransaction))
                    return await EngineAnswer.LeaveAsync(db, suggestion, rule, null, Now, inTransaction);
                if (await IsMarkedAsync(db, report, ~ClosedByOrder, inTransaction))
                    return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.ReportRestricted, Now, inTransaction);
                // The report as it was read takes it, which was asked above. Changed or locked by somebody since, the save fails by its row version.
                report.CorrectFromDispatch(
                    after.CallNumber, after.ReportedOnUtc, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)), lockTimeout);

                suggestion.AcceptAsChange(Now);
                db.InterfaceRecordSources.Add(InterfaceRecordSource.Of(suggestion, before.ChangesTo(SuggestedFieldsOfReport.Of(report))));
                db.InterfaceAcceptanceDecisions.Add(rule.Decides(suggestion, InterfaceAcceptanceOutcomes.Accepted, null, Now));
                await db.SaveChangesAsync(inTransaction);
                return EngineAnswerResult.Made;
            },
            cancellationToken);
    }

    private const string LockedCode = "record.locked";

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Whether the report carries a restriction of <paramref name="marks"/>, read from the rows themselves: the engine works in system mode,
    /// where every filter by reader lets every record through, so nothing here asks what a reader may see.
    /// </summary>
    private static Task<bool> IsMarkedAsync(IApplicationDbContext db, Incident report, int marks, CancellationToken cancellationToken) =>
        db.RestrictedRecords.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .AnyAsync(r => r.RecordId == report.Id && r.AgencyId == report.AgencyId && (r.Restrictions & marks) != 0, cancellationToken);

    /// <summary>
    /// How many corrections the report has taken from this call by itself within <see cref="OftenWithin"/>, those undone aside: a value
    /// that keeps changing is not settled, and the next one waits for a person. One a later release answered counts whatever kind or status
    /// it gave it (automatic acceptance, A26): only the call is read of it here. Where the rule writes nothing
    /// (<paramref name="writesNothing"/>), those the engine would have written are counted with them, each word of dispatch once and this
    /// one aside: with the kind on the report would have taken them (PR 23, A10).
    /// </summary>
    private async Task<int> CorrectionsTakenAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, Incident report, bool writesNothing, CancellationToken cancellationToken)
    {
        var since = Now - OftenWithin;
        var wouldHave = !writesNothing ? 0 : await EngineAnswer
            .WouldHaveAccepted(db, report.JurisdictionId, report.AgencyId, InterfaceAcceptanceRegistry.ReportCorrection, since)
            .CountAsync(w => w.RecordId == report.Id && w.CallId == suggestion.CallId
                             && !(w.SuggestionId == suggestion.Id && w.Revision == suggestion.Revision), cancellationToken);
        return wouldHave + await (
                from source in db.InterfaceRecordSources.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                join answered in db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.KnownNames]).AsNoTracking()
                    on source.SuggestionId equals answered.Id
                where source.RecordId == report.Id && source.AgencyId == report.AgencyId && source.JurisdictionId == report.JurisdictionId
                      && !source.MadeRecord && source.AcceptedByUserId == Guid.Empty && source.UndoneUtc == null && source.AcceptedUtc >= since
                      && answered.CallId == suggestion.CallId
                select source.Id)
            .CountAsync(cancellationToken);
    }

    /// <summary>
    /// Whether a person has overruled dispatch on this report before, so its next word, the same or another, is not written over theirs: they
    /// rejected or undid a correction of it, or the report no longer <paramref name="holds"/> what the last accepted correction of a value to
    /// write said. That is how its officer overrules one, who does not work the queue: they type the older value back on the report. A reviewer
    /// does so by keeping it as they accept the rest.
    /// </summary>
    /// <remarks>
    /// A correction in a status a later release stored counts as overruled (automatic acceptance, A26): what was decided about it is not
    /// known here, and after a rollback a rejection in that release's words must not read as if nobody had said anything. So does a
    /// rejection or an undoing of a kind of that release's own; what such a kind proposed is not read, since its values may be of another form.
    /// </remarks>
    private static async Task<bool> OverruledAsync(
        IApplicationDbContext db, Incident report, SuggestedFieldsOfReport holds, List<InterfaceProposedValue> toWrite, CancellationToken cancellationToken)
    {
        var answered = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.KnownNames]).AsNoTracking()
            .Where(s => s.RecordId == report.Id && s.JurisdictionId == report.JurisdictionId && s.AgencyId == report.AgencyId
                        && s.Kind != InterfaceSuggestionKind.NewReport
                        && s.Status != InterfaceSuggestionStatus.Waiting && s.Status != InterfaceSuggestionStatus.BeingAccepted
                        && s.Status != InterfaceSuggestionStatus.Withdrawn)
            .OrderByDescending(s => s.AnsweredUtc).ToListAsync(cancellationToken);
        return answered.Exists(s => s.Status != InterfaceSuggestionStatus.Accepted)
               || toWrite.Exists(v => answered.Where(s => s.Kind == InterfaceSuggestionKind.ReportChange)
                                          .SelectMany(s => s.Proposed).FirstOrDefault(p => p.Field == v.Field) is { } last
                                      && !holds.Says(last.Field, last.Value));
    }

    /// <summary>
    /// Whether what it proposes came from the connected system, or in a file of a person who could make the change themselves: who holds
    /// <c>incident.write</c> over the agency's reports and reads them all. An upload takes <c>interface.review</c> alone.
    /// </summary>
    /// <remarks>
    /// Of the report's marks nothing is asked here since PR 22: a report that carries any waits for a person before this
    /// (<see cref="InterfaceNoDraftReason.ReportRestricted"/>), whoever sent the message.
    /// </remarks>
    private async Task<bool> SenderMayChangeAsync(IApplicationDbContext db, InterfaceSuggestion suggestion, CancellationToken cancellationToken)
    {
        var message = await db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(m => m.Id == suggestion.MessageId && m.JurisdictionId == suggestion.JurisdictionId && m.AgencyId == suggestion.AgencyId)
            .Select(m => new { m.ReceivedByUserId }).SingleOrDefaultAsync(cancellationToken);
        if (message is null)
            return false;
        return message.ReceivedByUserId is not { } userId
               || await UploaderMayChangeAsync(suggestion.JurisdictionId, suggestion.AgencyId, userId, cancellationToken);
    }

    /// <summary>Whether the person who uploaded a file could change the agency's reports themselves, as their access is today.</summary>
    internal async Task<bool> UploaderMayChangeAsync(Guid jurisdictionId, Guid agencyId, Guid userId, CancellationToken cancellationToken)
    {
        var user = (await directory.GetAgencyUsersAsync(agencyId, cancellationToken))
            .FirstOrDefault(u => u.UserId == userId && u.JurisdictionId == jurisdictionId);
        if (user is not { IsActive: true })
            return false;
        // As the scope applies in the agency: a supervisor's unit is the whole agency until it organizes access by unit (1.3, D8).
        var access = await userAccess.ForAsync(agencyId, userId, cancellationToken);
        return access.ScopeFor(Permissions.IncidentWrite) == PermissionScope.Agency && access.ScopeFor(Permissions.IncidentRead) == PermissionScope.Agency;
    }

    /// <summary>Why the report refused it, of the queue's fixed list: the refusal's own words can name the report.</summary>
    private static InterfaceNoDraftReason ReasonOf(DomainException refusal) => refusal.Code switch
    {
        LockedCode => InterfaceNoDraftReason.ReportLocked,
        "incident.review.pending" => InterfaceNoDraftReason.ReportInReview,
        Incident.ApprovedForDispatchCode => InterfaceNoDraftReason.ReportApproved,
        Incident.FinishedForDispatchCode => InterfaceNoDraftReason.ReportFinished,
        _ => InterfaceNoDraftReason.ValueNotValid,
    };
}

/// <summary>
/// The calls about a child a report stands on (roadmap 1G.0 PR 22, <see cref="InterfaceNoDraftReason.CallAboutChild"/>): one report can be
/// linked to several calls, and any of them makes it the report of a call about a child.
/// </summary>
internal static class CallsAboutAChild
{
    /// <summary>
    /// Of <paramref name="calls"/>, those whose type is not answered "general" today (<see cref="CallScopeExtensions.WhereTypeIsGeneral"/>: any
    /// other answer, or none, counts as about a child) and that are <paramref name="callId"/> itself or linked to <paramref name="reportId"/>.
    /// The engine gives every call; what tells a reader the reason gives those they may see.
    /// </summary>
    public static IQueryable<CallForService> Of(IQueryable<CallForService> calls, IApplicationDbContext db, Guid agencyId, Guid callId, Guid reportId)
    {
        var general = db.CallsForService.Where(c => c.AgencyId == agencyId).WhereTypeIsGeneral(db.GeneralCallTypes(agencyId)).Select(c => c.Id);
        return calls.Where(c => c.AgencyId == agencyId && !general.Contains(c.Id)
                                && (c.Id == callId || db.CallIncidentLinks.Any(l => l.CallId == c.Id && l.IncidentId == reportId && l.AgencyId == agencyId)));
    }
}

/// <summary>
/// Which reports have a call number already (roadmap 1G.0 PR 22, <see cref="InterfaceNoDraftReason.NumberInUse"/>): dispatch's corrected
/// number is not written on a report while another has it. Dispatch uses a number again after
/// <see cref="CallForService.SameNumberWithin"/>, so only that long either side of the call counts.
/// </summary>
internal static class CallNumberHolders
{
    /// <summary>
    /// The reports, deleted and voided ones aside and <paramref name="reportId"/> itself aside, that have <paramref name="number"/>: the
    /// report of another call of the connection that has it and was received within the days of <paramref name="call"/>, and any other
    /// report of the agency that says it and was reported within them, call or no call. Every report counts, whoever may see it: what
    /// decides says nothing of one a reader may not see (<see cref="SuggestionReading.ToItemsAsync"/>).
    /// </summary>
    public static async Task<List<Guid>> OfAsync(IApplicationDbContext db, CallForService call, Guid reportId, string number, CancellationToken cancellationToken)
    {
        var key = CallReportMatch.KeyOf(number);
        var (since, until) = (call.CallReceivedUtc - CallForService.SameNumberWithin, call.CallReceivedUtc + CallForService.SameNumberWithin);
        var ofCalls = await (
                from other in db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                join link in db.CallIncidentLinks.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking() on other.Id equals link.CallId
                join incident in db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking() on link.IncidentId equals incident.Id
                where other.AgencyId == call.AgencyId && other.JurisdictionId == call.JurisdictionId && other.ConnectionId == call.ConnectionId
                      && other.Id != call.Id && other.CallNumber.Trim().ToUpper() == key
                      && other.CallReceivedUtc >= since && other.CallReceivedUtc <= until
                      && incident.AgencyId == call.AgencyId && incident.Id != reportId && incident.Status != RecordStatus.Voided
                select incident.Id)
            .ToListAsync(cancellationToken);
        var numbered = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(i => i.JurisdictionId == call.JurisdictionId && i.AgencyId == call.AgencyId && i.Id != reportId).WhereNumberedAs([key])
            .Select(i => new { i.Id, At = i.ReportedOnUtc ?? i.CreatedAt }).ToListAsync(cancellationToken);
        return ofCalls
            .Concat(numbered.Where(r => CallReportMatch.AboutWhen(r.At, call.CallReceivedUtc)).Select(r => r.Id))
            .Distinct().ToList();
    }
}
