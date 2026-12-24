using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Officers;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>What became of one try to make a draft.</summary>
public enum CallDraftResult
{
    /// <summary>Nothing was due any more: a person answered it, dispatch took it back, or another worker has it.</summary>
    NotDue = 0,

    /// <summary>The draft was made.</summary>
    Made,

    /// <summary>None was made: the suggestion waits for a person, or needs nobody.</summary>
    LeftToPerson,
}

/// <summary>
/// Makes the draft report of a call dispatch marks "report needed", in an agency that has chosen that (roadmap 1G.0, D17,
/// <c>InterfaceCallDrafts</c>; off by default): it answers the call's waiting suggestion itself, so whatever it does not make waits in the
/// review queue as it would without the choice. The officer still finishes the report and a supervisor still approves it.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Whose</b>: the first officer dispatch lists on the call (<see cref="CallForService.OfficerUserId"/>) is its reporting officer, and it
/// belongs to their unit. Only one who could have started the same report from the call themselves: they may write reports, read them, and see
/// the call, a call about a child included. Nobody created it: the audit trail names no person for what the engine did.</item>
/// <item><b>What it says</b>: the agency's next number, dispatch's call number and when dispatch received the call, as a report started
/// from the calls list does (D12). No place (D14), and nothing of the caller or the remarks (D11).</item>
/// <item><b>When it makes none</b>: a report of the call exists or may exist, the call is older than <c>InterfaceCallDraftDays</c>, or no such
/// officer. The suggestion keeps why (<see cref="InterfaceNoDraftReason"/>).</item>
/// </list>
/// <para>
/// One suggestion a call, in a context and a scope of its own: the caller (<c>CallDraftWorker</c>) works in system mode inside
/// <see cref="InterfaceEngineWork"/>. A try is counted and saved first. The report, its officer, its link to the call, where it came from
/// and the suggestion's answer are then one save, which fails whole when a person answered the suggestion or dispatch sent the call again
/// meanwhile: the suggestion's row version decides. The engine's save guard lets that one draft through
/// (<see cref="InterfaceEngineWork.AllowDraft"/>), and no other change to a record.
/// </para>
/// </remarks>
public sealed class CallDraftMaker(
    IncidentFactory incidents, OfficersOfRecordWriter officers, IUserRecordAccess userAccess, IUserOrganization organization, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Makes the draft <paramref name="suggestionId"/> is due, or says on it why there is none.</summary>
    /// <exception cref="DbUpdateConcurrencyException">Someone answered the suggestion, or dispatch sent the call again, meanwhile.</exception>
    public async Task<CallDraftResult> MakeAsync(
        IApplicationDbContext db, Guid suggestionId, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var suggestion = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(s => s.Id == suggestionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken);
        if (suggestion is null || !suggestion.DraftIsDue(Now))
            return CallDraftResult.NotDue;
        var trying = suggestion.BeginDraftTry(Now);
        await db.SaveChangesAsync(cancellationToken);
        if (!trying)
            return CallDraftResult.LeftToPerson;

        var call = await db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .SingleAsync(c => c.Id == suggestion.CallId && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var choices = InterfaceSettings.From(settings);
        // Switched off since it was asked for: nothing to say, the queue is where such a call waits.
        if (!choices.CallDrafts)
            return await LeaveAsync(db, suggestion, null, cancellationToken);
        var (settled, reason) = await NoDraftAsync(db, call, choices, cancellationToken);
        if (settled || reason is not null)
            return await LeaveAsync(db, suggestion, reason, cancellationToken);

        // The officer's own access, as when they start the report themselves.
        if (call.OfficerUserId is not { } officerId || officerId == Guid.Empty)
            return await LeaveAsync(db, suggestion, InterfaceNoDraftReason.OfficerNotMatched, cancellationToken);
        var officer = await officers.MayWriteReportsAsync(db, jurisdictionId, agencyId, officerId, cancellationToken);
        var access = await userAccess.ForAsync(agencyId, officerId, cancellationToken);
        if (officer is null || !access.CanReadIncidents || !await access.SeesUnlinkedCallAsync(db, call, cancellationToken))
            return await LeaveAsync(db, suggestion, InterfaceNoDraftReason.OfficerCannotStart, cancellationToken);

        var number = await IncidentNumbers.TakeNextAsync(db, jurisdictionId, agencyId, Now, cancellationToken);
        var incident = incidents.Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Details = new IncidentDetails { IncidentNum = number, LocalNum = string.Empty, CFSNum = call.CallNumber },
            TimeZone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)),
            ReportedOnUtc = CreateIncidentHandler.ReportedWithCall(call, Now),
        });
        // The officer's unit, as a report they start themselves is given by the save, which has no user here.
        if (organization.For(agencyId, officerId).PrimaryUnitId is { } unitId)
            ((IUnitOwned)incident).StampOwningUnit(unitId);
        db.Incidents.Add(incident);
        officers.NameForEngine(db, incident, officerId, officer);
        db.CallIncidentLinks.Add(new CallIncidentLink(call, incident, linkedByUserId: Guid.Empty, Now));
        suggestion.AcceptAsDraft(incident.Id, officerId, Now);
        db.InterfaceRecordSources.Add(InterfaceRecordSource.Of(suggestion, []));
        using (InterfaceEngineWork.AllowDraft(incident.Id))
            await db.SaveChangesAsync(cancellationToken);
        return CallDraftResult.Made;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private static async Task<CallDraftResult> LeaveAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, InterfaceNoDraftReason? reason, CancellationToken cancellationToken)
    {
        suggestion.LeaveToPerson(reason);
        await db.SaveChangesAsync(cancellationToken);
        return CallDraftResult.LeftToPerson;
    }

    /// <summary>
    /// Whether the call has its report already, or why the engine makes none whoever the officer is. Every report counts, whoever may see it:
    /// what decides says nothing of one a reader may not see (<see cref="SuggestionReading.ToItemsAsync"/>).
    /// </summary>
    private async Task<(bool Settled, InterfaceNoDraftReason? Reason)> NoDraftAsync(
        IApplicationDbContext db, CallForService call, InterfaceSettings choices, CancellationToken cancellationToken)
    {
        var linked = await (
                from link in db.CallIncidentLinks.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                join incident in db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete]).AsNoTracking()
                    on link.IncidentId equals incident.Id
                where link.CallId == call.Id && link.AgencyId == call.AgencyId && incident.AgencyId == call.AgencyId
                select new { incident.IsDeleted, incident.Status })
            .ToListAsync(cancellationToken);
        if (linked.Exists(r => !r.IsDeleted && r.Status != RecordStatus.Voided))
            return (true, null);
        // A person deleted or voided the call's report: another is theirs to decide.
        if (linked.Count > 0)
            return (false, InterfaceNoDraftReason.ReportMayExist);
        if (Now - call.CallReceivedUtc > TimeSpan.FromDays(choices.CallDraftDays))
            return (false, InterfaceNoDraftReason.CallTooOld);
        var numbered = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(i => i.JurisdictionId == call.JurisdictionId && i.AgencyId == call.AgencyId).WhereNumberedAs([CallReportMatch.KeyOf(call.CallNumber)])
            .Select(i => i.ReportedOnUtc ?? i.CreatedAt).ToListAsync(cancellationToken);
        return numbered.Exists(at => CallReportMatch.AboutWhen(at, call.CallReceivedUtc))
            ? (false, InterfaceNoDraftReason.ReportMayExist)
            : (false, null);
    }
}

/// <summary>
/// Which reports may be a call's though nobody linked them to it: an officer wrote one and typed the call's number. Dispatch uses a number
/// again after <see cref="CallForService.SameNumberWithin"/>, so one reported at another time is of another call.
/// </summary>
internal static class CallReportMatch
{
    /// <summary>The number as it is compared, whatever its letters' case.</summary>
    public static string KeyOf(string number) => number.Trim().ToUpperInvariant();

    /// <summary>The reports, deleted and voided ones aside, that have one of the call numbers <paramref name="keys"/> (<see cref="KeyOf"/>).</summary>
    public static IQueryable<Incident> WhereNumberedAs(this IQueryable<Incident> reports, IReadOnlyList<string> keys) =>
        reports.Where(i => !i.IsDeleted && i.Status != RecordStatus.Voided && keys.Contains(i.CFSNum.Trim().ToUpper()));

    /// <param name="reportedUtc">When it was reported, or, for a report that does not say, when it was started.</param>
    public static bool AboutWhen(DateTime reportedUtc, DateTime receivedUtc) => (reportedUtc - receivedUtc).Duration() <= CallForService.SameNumberWithin;
}
