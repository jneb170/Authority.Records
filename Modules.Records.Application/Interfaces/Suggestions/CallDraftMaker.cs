using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Interfaces.Acceptance;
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

/// <summary>
/// Makes the draft report of a call dispatch marks "report needed", on a connection whose rule has them made (roadmap 1G.0, D17; PR 22,
/// automatic acceptance: the kind <see cref="InterfaceAcceptanceRegistry.ReportDraft"/>, off by default): it answers the call's waiting
/// suggestion itself, so whatever it does not make waits in the
/// review queue as it would without the choice. The officer still finishes the report and a supervisor still approves it.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Whose</b>: the first officer dispatch lists on the call (<see cref="CallForService.OfficerUserId"/>) is its reporting officer, and it
/// belongs to their unit. Only one who could have started the same report from the call themselves: they may write reports, read them, and see
/// the call, a call about a child included. Nobody created it: the audit trail names no person for what the engine did.</item>
/// <item><b>What it says</b>: the agency's next number, dispatch's call number and when dispatch received the call, as a report started
/// from the calls list does (D12). No place (D14), and nothing of the caller or the remarks (D11).</item>
/// <item><b>When it makes none</b>: a report of the call exists or may exist, the call is older than <c>InterfaceCallDraftDays</c>, no such
/// officer, or the connection started a draft for the same officer at the same address within <see cref="RepeatWithin"/> (two calls of one
/// event, which dispatch has not joined yet). The suggestion keeps why (<see cref="InterfaceSuggestion.Reason"/>).</item>
/// </list>
/// <para>
/// One suggestion a call, in a context and a scope of its own: the caller (<c>AcceptanceWorker</c>) works in system mode inside
/// <see cref="InterfaceEngineWork"/>. A try is counted and saved first. The report, its officer, its link to the call, where it came from
/// and the suggestion's answer are then one save, which fails whole when a person answered the suggestion or dispatch sent the call again
/// meanwhile: the suggestion's row version decides. The engine's save guard lets that one draft through
/// (<see cref="InterfaceEngineWork.AllowDraft"/>), and no other change to a record.
/// </para>
/// </remarks>
public sealed class CallDraftMaker(
    IncidentFactory incidents, OfficersOfRecordWriter officers, IUserRecordAccess userAccess, IUserOrganization organization, TimeProvider? time = null)
{
    /// <summary>How close in time two calls at one address are taken for one event (PR 22, <see cref="InterfaceNoDraftReason.CallMayRepeat"/>).</summary>
    public static readonly TimeSpan RepeatWithin = TimeSpan.FromMinutes(30);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Makes the draft <paramref name="suggestionId"/> is due, or says on it why there is none.</summary>
    /// <exception cref="DbUpdateConcurrencyException">Someone answered the suggestion, or dispatch sent the call again, meanwhile.</exception>
    public async Task<EngineAnswerResult> MakeAsync(
        IApplicationDbContext db, Guid suggestionId, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var (suggestion, ended) = await EngineAnswer.BeginAsync(
            db, suggestionId, jurisdictionId, agencyId, InterfaceAcceptanceRegistry.ReportDraft, Now, cancellationToken);
        if (suggestion is null)
            return ended;

        var call = await db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .SingleAsync(c => c.Id == suggestion.CallId && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var choices = InterfaceSettings.From(settings);
        // Switched off or stopped since it was asked for: nothing to say, the queue is where such a call waits.
        if (await EngineAnswer.RuleAsync(db, suggestion, InterfaceAcceptanceRegistry.ReportDraft, cancellationToken) is not { } rule)
            return await EngineAnswer.LeaveAsync(db, suggestion, null, null, Now, cancellationToken);
        var (settled, reason) = await NoDraftAsync(db, call, choices, cancellationToken);
        if (settled || reason is not null)
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, reason, Now, cancellationToken);

        // The officer's own access, as when they start the report themselves.
        if (call.OfficerUserId is not { } officerId || officerId == Guid.Empty)
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.OfficerNotMatched, Now, cancellationToken);
        var officer = await officers.MayWriteReportsAsync(db, jurisdictionId, agencyId, officerId, cancellationToken);
        var access = await userAccess.ForAsync(agencyId, officerId, cancellationToken);
        if (officer is null || !access.CanReadIncidents || !await access.SeesUnlinkedCallAsync(db, call, cancellationToken))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.OfficerCannotStart, Now, cancellationToken);
        if ((await RepeatedCallsAsync(db, call, officerId, cancellationToken)).Count > 0
            || (rule.WritesNothing && await WouldRepeatAsync(db, call, officerId, cancellationToken)))
            return await EngineAnswer.LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.CallMayRepeat, Now, cancellationToken);

        // Clean. On trial, and while acceptance is stopped, that is all that is kept (PR 23, A10, A16); otherwise the limits are counted
        // before the act, and one that is reached stops the connection's acceptance and leaves this call to a person too.
        if (rule.WritesNothing)
            return await EngineAnswer.WouldAcceptAsync(db, suggestion, rule, Now, cancellationToken);
        if (await AcceptanceLimits.ReachedAsync(db, suggestion, settings, Now, cancellationToken) is { } reached)
            return await AcceptanceLimits.StopAsync(db, suggestion, rule, reached, Now, cancellationToken);

        var number = await RecordNumbers.TakeNextAsync(db, jurisdictionId, agencyId, InvolvementOwnerTypes.Incident, Now, cancellationToken);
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
        db.InterfaceAcceptanceDecisions.Add(rule.Decides(suggestion, InterfaceAcceptanceOutcomes.Accepted, null, Now));
        using (InterfaceEngineWork.AllowDraft(incident.Id))
            await db.SaveChangesAsync(cancellationToken);
        return EngineAnswerResult.Made;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// The other calls of the connection from which it started a draft for the same officer at the same address, received within
    /// <see cref="RepeatWithin"/> of this one (PR 22): then this may be the same event, and a person decides. The addresses are compared as
    /// sent (<see cref="SameAddress"/>): a call's address is one line, and nothing here reads its parts. A call with no address is no
    /// repeat of anything: nothing says where it was. Every call counts, whoever may see it: what the queue says of one a reader may not
    /// see is decided where it is read (<see cref="SuggestionReading.ToItemsAsync"/>).
    /// </summary>
    internal static async Task<List<Guid>> RepeatedCallsAsync(IApplicationDbContext db, CallForService call, Guid officerId, CancellationToken cancellationToken)
    {
        if (AddressKey(call.Address) is null)
            return [];
        var (since, until) = (call.CallReceivedUtc - RepeatWithin, call.CallReceivedUtc + RepeatWithin);
        var others = await (
                from drafted in db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                join other in db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking() on drafted.CallId equals other.Id
                where drafted.AgencyId == call.AgencyId && drafted.JurisdictionId == call.JurisdictionId && drafted.ConnectionId == call.ConnectionId
                      && drafted.Kind == InterfaceSuggestionKind.NewReport && drafted.Status == InterfaceSuggestionStatus.Accepted
                      && drafted.AnsweredByUserId == null && drafted.DraftedForUserId == officerId && drafted.CallId != call.Id
                      && other.AgencyId == call.AgencyId && other.CallReceivedUtc >= since && other.CallReceivedUtc <= until
                select new { other.Id, other.Address, other.City })
            .ToListAsync(cancellationToken);
        return others.Where(o => SameAddress(o.Address, o.City, call.Address, call.City)).Select(o => o.Id).Distinct().ToList();
    }

    /// <summary>
    /// The same where the rule writes nothing (PR 23, A10): another call for the officer at the address, of which the engine decided that it
    /// would start the draft. With the kind on it would have, and this call would wait as one that may repeat it. The officer is the one
    /// dispatch lists on that call now. One a person rejected or undid is not counted, as a draft that was undone is not.
    /// </summary>
    private static async Task<bool> WouldRepeatAsync(IApplicationDbContext db, CallForService call, Guid officerId, CancellationToken cancellationToken)
    {
        if (AddressKey(call.Address) is null)
            return false;
        var (since, until) = (call.CallReceivedUtc - RepeatWithin, call.CallReceivedUtc + RepeatWithin);
        var others = await (
                from asked in EngineAnswer.WouldHaveAccepted(db, call.JurisdictionId, call.AgencyId, InterfaceAcceptanceRegistry.ReportDraft)
                join other in db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking() on asked.CallId equals other.Id
                where asked.ConnectionId == call.ConnectionId && other.AgencyId == call.AgencyId && other.JurisdictionId == call.JurisdictionId
                      && other.Id != call.Id && other.OfficerUserId == officerId
                      && other.CallReceivedUtc >= since && other.CallReceivedUtc <= until
                select new { other.Address, other.City })
            .ToListAsync(cancellationToken);
        return others.Exists(o => SameAddress(o.Address, o.City, call.Address, call.City));
    }

    /// <summary>
    /// Whether two calls say the same address, as sent: the text and the city, trimmed, whatever the letters' case, runs of spaces as one.
    /// False when either gives no address.
    /// </summary>
    internal static bool SameAddress(string? address, string? city, string? otherAddress, string? otherCity) =>
        AddressKey(address) is { } one && AddressKey(otherAddress) is { } other && one == other && AddressKey(city) == AddressKey(otherCity);

    private static string? AddressKey(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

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
