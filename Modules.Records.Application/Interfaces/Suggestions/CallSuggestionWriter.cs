using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>What a call said before the message being applied, which its row no longer does (the call is replaced whole, D10).</summary>
internal sealed record CallAsHeld(
    string CallNumber, DateTime CallReceivedUtc, string? Address, string? PlaceName, string? City, CallReportNeed ReportNeed)
{
    public static CallAsHeld Of(CallForService call) =>
        new(call.CallNumber, call.CallReceivedUtc, call.Address, call.PlaceName, call.City, call.ReportNeed);
}

/// <summary>
/// Makes, refreshes or withdraws the suggestions one applied message of a call calls for (roadmap 1G.0, D13, D14), in the
/// message's own save. The inbound worker's side: it reads the reports started from the call to compare what they took, and
/// writes only suggestions (D24).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>New report</b>: the call's disposition says a report is needed and no report is linked to it, deleted and voided ones aside.
/// Made once for each time dispatch comes to say so: a call whose suggestion was answered makes no other until dispatch has said
/// otherwise in between.</item>
/// <item><b>Change to a report</b>: a value the report took from the call and still holds has changed: the call number, when the
/// call was received (the report's "reported on"), or, for a report with a place, the address. Nothing else of the call makes one,
/// and the caller and the remarks are neither compared nor mentioned (D11).</item>
/// </list>
/// The engine is asked to answer one itself (D17) by each message that proposes it, on a connection whose rule for that kind of data is on
/// (roadmap 1G.0 PR 22, automatic acceptance: <see cref="InterfaceAcceptanceRegistry"/>): a new report under "draft reports from calls", a
/// change under "dispatch's corrections". See <see cref="CallDraftMaker"/> and <see cref="CallChangeApplier"/>. A suggestion of a kind or
/// status a later release stored is not read here, so it is neither refreshed nor withdrawn (<see cref="SuggestionNames"/>), and no
/// second suggestion is made beside one of ours in a status this release does not know.
///
/// One that waits while its question is settled (a report was started from the call, or the report a change is for was deleted) is kept
/// in step with what dispatch says rather than withdrawn, because deleting, voiding or restoring that report can open it again
/// (<see cref="SuggestionScope.WhereOpen"/>), and dispatch may never send another message of the call.
/// </remarks>
internal static class CallSuggestionWriter
{
    /// <summary>
    /// Works out what <paramref name="message"/> means for the call's suggestions, without saving. True when it made one or changed
    /// what one proposes: the message's outcome is then <see cref="InterfaceMessageOutcome.Suggested"/>.
    /// </summary>
    /// <param name="before">What the call said until this message; null for a call this message added.</param>
    public static async Task<bool> ApplyAsync(
        IApplicationDbContext db, InterfaceMessage message, CallForService call, CallAsHeld? before, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // A call this message added has no report and no suggestion yet.
        List<InterfaceSuggestion> made = [];
        List<LinkedReport> reports = [];
        if (before is not null)
        {
            // The worker works in no agency, so each read names the call's. The filter on known names stays on (A26).
            made = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency])
                .Where(s => s.CallId == call.Id && s.JurisdictionId == call.JurisdictionId && s.AgencyId == call.AgencyId)
                .ToListAsync(cancellationToken);
            reports = await (
                    from link in db.CallIncidentLinks.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                    join incident in db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete]).AsNoTracking()
                        on link.IncidentId equals incident.Id
                    where link.CallId == call.Id && link.AgencyId == call.AgencyId && incident.AgencyId == call.AgencyId
                    select new LinkedReport(
                        incident.Id, incident.IsDeleted, incident.Status, incident.CFSNum, incident.ReportedOnUtc, incident.LocationId))
                .ToListAsync(cancellationToken);
        }

        // A suggestion of ours that a later release left in a status this one cannot read (A26): what was decided about it is not known
        // here, so no second one is made beside it, for the new report or for that report's change. One of a kind this release does not
        // know is about something else and stops nothing.
        var heldElsewhere = before is null
            ? []
            : (await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.KnownNames]).AsNoTracking()
                .Where(s => s.CallId == call.Id && s.JurisdictionId == call.JurisdictionId && s.AgencyId == call.AgencyId)
                .Select(s => new { s.Id, s.Kind, s.RecordId })
                .ToListAsync(cancellationToken))
            .Where(s => made.TrueForAll(m => m.Id != s.Id))
            .ToList();

        InterfaceSuggestion? unanswered = null;
        var suggested = !heldElsewhere.Exists(s => s.Kind == InterfaceSuggestionKind.NewReport)
                        && ApplyNewReport(db, message, call, before, reports, made, nowUtc, out unanswered);
        List<InterfaceSuggestion> changes = [];
        foreach (var report in reports.Where(r => !heldElsewhere.Exists(s => s.Kind == InterfaceSuggestionKind.ReportChange && s.RecordId == r.Id)))
        {
            suggested |= ApplyChange(db, message, call, before!, report, made, nowUtc, out var change);
            if (change is not null)
                changes.Add(change);
        }
        if (unanswered is null && changes.Count == 0)
            return suggested;

        // Asked again by each message, whatever it changed: the officer dispatch names is no part of what is proposed, and a message
        // that comes while a draft is being made ends that try, so no draft is of what dispatch no longer says.
        // Each kind by its own rule (A2), on trial as well (PR 23, A10): the engine then keeps what it would have done. A change is asked for under the corrections' rule whatever it proposes: one with an address in it
        // is then left with the reason, as built (A4).
        if (unanswered is not null
            && await EngineAnswer.RuleAsync(db, call.ConnectionId, call.AgencyId, InterfaceAcceptanceRegistry.ReportDraft, cancellationToken) is { } drafts)
            unanswered.AskEngine(nowUtc, message, drafts.SetUtc);
        if (changes.Count > 0
            && await EngineAnswer.RuleAsync(db, call.ConnectionId, call.AgencyId, InterfaceAcceptanceRegistry.ReportCorrection, cancellationToken) is { } corrections)
            changes.ForEach(c => c.AskEngine(nowUtc, message, corrections.SetUtc));
        return suggested;
    }

    /// <param name="unanswered">The suggestion of a new report that waits after this message, made by it or before; null when none does.</param>
    private static bool ApplyNewReport(
        IApplicationDbContext db, InterfaceMessage message, CallForService call, CallAsHeld? before, List<LinkedReport> reports,
        List<InterfaceSuggestion> made, DateTime nowUtc, out InterfaceSuggestion? unanswered)
    {
        unanswered = null;
        var mine = made.Where(s => s.Kind == InterfaceSuggestionKind.NewReport).ToList();
        var waiting = mine.FirstOrDefault(s => s.IsOpen);
        if (call.ReportNeed != CallReportNeed.Needed)
        {
            waiting?.Withdraw(nowUtc);
            return false;
        }

        var settled = reports.Any(r => !r.Deleted && r.Status != RecordStatus.Voided);
        var proposed = NewReportValues(call);
        if (waiting is not null)
        {
            unanswered = settled ? null : waiting;
            return waiting.Refresh(message, proposed, nowUtc) && !settled;
        }
        if (settled)
            return false;
        // Answered (or undone) already, and dispatch says nothing new about it. One withdrawn was answered by nobody.
        if (mine.Any(s => s.Status != InterfaceSuggestionStatus.Withdrawn) && before?.ReportNeed == CallReportNeed.Needed)
            return false;
        unanswered = InterfaceSuggestion.NewReport(message, call, proposed, nowUtc);
        db.InterfaceSuggestions.Add(unanswered);
        return true;
    }

    /// <param name="unanswered">The suggestion of a change to the report that waits after this message; null when none does, or the report is deleted.</param>
    private static bool ApplyChange(
        IApplicationDbContext db, InterfaceMessage message, CallForService call, CallAsHeld before, LinkedReport report,
        List<InterfaceSuggestion> made, DateTime nowUtc, out InterfaceSuggestion? unanswered)
    {
        unanswered = null;
        var mine = made.Where(s => s.Kind == InterfaceSuggestionKind.ReportChange && s.RecordId == report.Id).ToList();
        var waiting = mine.FirstOrDefault(s => s.IsOpen);
        // Nothing new is suggested for a deleted report.
        if (report.Deleted && waiting is null)
            return false;
        // A voided report is kept as it was.
        var proposed = report.Status == RecordStatus.Voided ? [] : ChangeValues(call, before, report, waiting?.Proposed, mine);
        if (proposed.Count == 0)
        {
            waiting?.Withdraw(nowUtc);
            return false;
        }

        if (waiting is not null)
        {
            unanswered = report.Deleted ? null : waiting;
            return waiting.Refresh(message, proposed, nowUtc) && !report.Deleted;
        }
        unanswered = InterfaceSuggestion.ReportChange(message, call, report.Id, proposed, nowUtc);
        db.InterfaceSuggestions.Add(unanswered);
        return true;
    }

    private static List<InterfaceProposedValue> NewReportValues(CallForService call)
    {
        List<InterfaceProposedValue> values =
        [
            new(CallForServiceMessage.CallNumber, call.CallNumber),
            new(CallForServiceMessage.ReceivedAt, SuggestedValues.Instant(call.CallReceivedUtc)),
        ];
        foreach (var (field, value) in new[]
                 {
                     (CallForServiceMessage.Address, call.Address), (CallForServiceMessage.PlaceName, call.PlaceName), (CallForServiceMessage.City, call.City),
                 })
            if (value is not null)
                values.Add(new(field, value));
        return values;
    }

    /// <summary>
    /// What <paramref name="report"/> took from the call and still holds, and dispatch says otherwise now. What a waiting
    /// suggestion compares with stays what it was when the report took it, however many messages came since. So does what
    /// <paramref name="made"/>, the report's suggestions so far, compared with: one that was rejected leaves the report with the older
    /// value, which the message after it still corrects.
    /// </summary>
    private static List<InterfaceProposedValue> ChangeValues(
        CallForService call, CallAsHeld before, LinkedReport report, IReadOnlyList<InterfaceProposedValue>? waiting, List<InterfaceSuggestion> made)
    {
        InterfaceProposedValue? Waiting(string field) => waiting?.FirstOrDefault(v => v.Field == field);
        var fields = new SuggestedFieldsOfReport(report.CfsNum, report.ReportedOnUtc, report.LocationId);
        List<InterfaceProposedValue> values = [];

        // A number or a time: what the report holds, when dispatch once said it and says otherwise now. Asked again only by a message that
        // changes it, so what a reviewer rejected doesn't come back with each message.
        void Compare(string field, string earlier, string now, Func<string, string, bool> same)
        {
            IEnumerable<string> said = Waiting(field)?.Earlier is { } compared
                ? [compared]
                : same(earlier, now)
                    ? []
                    : [earlier, .. made.SelectMany(s => s.Proposed).Where(v => v.Field == field).Select(v => v.Earlier).OfType<string>()];
            if (said.FirstOrDefault(value => fields.Says(field, value)) is { } held && !same(held, now))
                values.Add(new(field, now, held));
        }

        Compare(CallForServiceMessage.CallNumber, before.CallNumber, call.CallNumber, Same);
        Compare(
            CallForServiceMessage.ReceivedAt, SuggestedValues.Instant(before.CallReceivedUtc), SuggestedValues.Instant(call.CallReceivedUtc),
            (one, other) => SuggestedValues.Minute(one) == SuggestedValues.Minute(other));

        // The report holds a place of the location index, chosen by whoever wrote it, not the address: so it is a change of the
        // address that is suggested, for a report that has a place. Dispatch leaving the address out corrects nothing, and neither does
        // sending one after a message without any: the call no longer says which one was corrected, if one was.
        var held = waiting?.Any(v => PlaceFields.Contains(v.Field)) == true
            ? (Address: Waiting(CallForServiceMessage.Address)?.Earlier, Place: Waiting(CallForServiceMessage.PlaceName)?.Earlier, City: Waiting(CallForServiceMessage.City)?.Earlier)
            : (before.Address, Place: before.PlaceName, before.City);
        if (report.LocationId is not null && (call.Address ?? call.PlaceName) is not null && (held.Address ?? held.Place) is not null
            && !(Same(held.Address, call.Address) && Same(held.Place, call.PlaceName) && Same(held.City, call.City)))
        {
            foreach (var (field, now, earlier) in new[]
                     {
                         (CallForServiceMessage.Address, call.Address, held.Address), (CallForServiceMessage.PlaceName, call.PlaceName, held.Place),
                         (CallForServiceMessage.City, call.City, held.City),
                     })
                if (now is not null || earlier is not null)
                    values.Add(new(field, now, earlier));
        }
        return values;
    }

    /// <summary>The call's fields that say where it was: proposed together, and answered by one place of the index.</summary>
    internal static readonly IReadOnlySet<string> PlaceFields = new HashSet<string>(StringComparer.Ordinal)
    {
        CallForServiceMessage.Address, CallForServiceMessage.PlaceName, CallForServiceMessage.City,
    };

    private static bool Same(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>A report started from the call, or linked to it, as far as what it took from it goes.</summary>
    private sealed record LinkedReport(Guid Id, bool Deleted, RecordStatus Status, string CfsNum, DateTime? ReportedOnUtc, Guid? LocationId);
}

/// <summary>The forms a suggestion's values are kept in: a time as a mapping makes it, compared to the minute as a report keeps it.</summary>
internal static class SuggestedValues
{
    private const string Format = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static string Instant(DateTime utc) => utc.ToString(Format, CultureInfo.InvariantCulture);

    public static DateTime Read(string instant) =>
        DateTime.ParseExact(instant, Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static DateTime Minute(string instant) => ToTheMinute(Read(instant));

    public static DateTime ToTheMinute(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);
}
