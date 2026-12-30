using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>
/// Which suggestions the current user sees, and which of them still wait for an answer (roadmap 1G.0, D14). Every read of a
/// suggestion a person asks for goes through <see cref="WhereVisibleTo"/>, so one they may not see reads as one that does not exist.
/// </summary>
internal static class SuggestionScope
{
    /// <summary>
    /// The agency's suggestions about calls the user sees (<see cref="CallScopeExtensions.WhereVisibleTo"/>, D11). A call linked to a
    /// report shows only to who may read that report, so a change to a report the user may not see is left out with its call.
    /// </summary>
    public static IQueryable<InterfaceSuggestion> WhereVisibleTo(this IQueryable<InterfaceSuggestion> query, RecordAccess access, IApplicationDbContext db)
    {
        var agencyId = access.AgencyId;
        var calls = db.CallsForService.WhereVisibleTo(access, db);
        return query.Where(s => s.AgencyId == agencyId && calls.Any(c => c.Id == s.CallId));
    }

    /// <summary>
    /// Those a person can still answer. One for a new report is settled while a report started from its call another way, or linked
    /// to it, stands, and one for a change once its report is deleted or voided, without a word written on the suggestion: deleting
    /// or voiding that report opens the first again, and restoring this one the second. What decides is read whatever the user may see, so the queue's count of those withheld is of the
    /// ones that wait.
    /// </summary>
    public static IQueryable<InterfaceSuggestion> WhereOpen(this IQueryable<InterfaceSuggestion> query, RecordAccess access, IApplicationDbContext db)
    {
        var reports = db.Incidents.ReadToDecide(access).Where(i => !i.IsDeleted).Select(i => new { i.Id, Voided = i.Status == RecordStatus.Voided });
        return query.Where(s =>
            (s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted)
            && (s.Kind == InterfaceSuggestionKind.NewReport
                ? !db.CallIncidentLinks.Any(l => l.CallId == s.CallId && reports.Any(i => i.Id == l.IncidentId && !i.Voided))
                : reports.Any(i => i.Id == s.RecordId && !i.Voided)));
    }

    /// <summary>The suggestion as the user sees it, tracked, or "Suggestion not found.".</summary>
    public static async Task<InterfaceSuggestion> FindAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.InterfaceSuggestions.WhereVisibleTo(db.Access, db).FirstOrDefaultAsync(s => s.Id == id, cancellationToken)
        ?? throw new InvalidOperationException("Suggestion not found.");
}

/// <summary>
/// The accept or undo of a suggestion a save of a report carries out (roadmap 1G.0, D15, D16), so the suggestion, the report and where
/// the report's values came from are kept in one save or not at all. Only this assembly's own handlers set one
/// (<c>AcceptSuggestionHandler</c>, <c>UndoSuggestionHandler</c>): nothing a client sends names one.
/// </summary>
internal sealed record SuggestionStep(Guid SuggestionId, bool Undo = false);

/// <summary>What of a report a suggestion can fill or change, as it stands before or after a save.</summary>
internal sealed record SuggestedFieldsOfReport(string CallNumber, DateTime? ReportedOnUtc, Guid? LocationId)
{
    public static SuggestedFieldsOfReport Of(Incident incident) => new(incident.CFSNum, incident.ReportedOnUtc, incident.LocationId);

    /// <summary>
    /// Whether the report says what dispatch said in <paramref name="field"/> (<see cref="CallForServiceMessage"/>): a number whatever its letters'
    /// case, a time to the minute. False for a field a report holds in another form (the address), and for one dispatch said nothing in.
    /// </summary>
    public bool Says(string field, string? value) => value is not null && field switch
    {
        CallForServiceMessage.CallNumber => string.Equals(CallNumber.Trim(), value, StringComparison.OrdinalIgnoreCase),
        CallForServiceMessage.ReceivedAt => ReportedOnUtc is { } at && SuggestedValues.ToTheMinute(at) == SuggestedValues.Minute(value),
        _ => false,
    };

    /// <summary>These, with a call number or a time received as <paramref name="value"/> proposes it.</summary>
    public SuggestedFieldsOfReport With(InterfaceProposedValue value) => (value.Field, value.Value) switch
    {
        (CallForServiceMessage.CallNumber, { } number) => this with { CallNumber = number },
        (CallForServiceMessage.ReceivedAt, { } at) => this with { ReportedOnUtc = SuggestedValues.Minute(at) },
        _ => throw new ArgumentOutOfRangeException(nameof(value), value.Field, "Not a value the engine writes on a report."),
    };

    /// <summary>What <paramref name="after"/> holds that this does not.</summary>
    public IReadOnlyList<InterfaceFieldChange> ChangesTo(SuggestedFieldsOfReport after) =>
        Enum.GetValues<InterfaceReportField>()
            .Where(f => f != InterfaceReportField.Unknown)
            .Select(f => new InterfaceFieldChange(f, Text(f), after.Text(f)))
            .Where(c => c.Before != c.After)
            .ToList();

    /// <summary>The field in the form a source keeps it.</summary>
    public string? Text(InterfaceReportField field) => field switch
    {
        InterfaceReportField.CallNumber => CallNumber,
        InterfaceReportField.ReportedOn => ReportedOnUtc is { } at ? SuggestedValues.Instant(at) : null,
        InterfaceReportField.Location => LocationId?.ToString(),
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    /// <summary>These, with the fields of <paramref name="changes"/> as they were before.</summary>
    public SuggestedFieldsOfReport PutBack(IEnumerable<InterfaceFieldChange> changes) =>
        changes.Aggregate(this, (held, change) => change.Field switch
        {
            InterfaceReportField.CallNumber => held with { CallNumber = change.Before ?? string.Empty },
            InterfaceReportField.ReportedOn => held with { ReportedOnUtc = change.Before is { } at ? SuggestedValues.Read(at) : null },
            InterfaceReportField.Location => held with { LocationId = change.Before is { } id ? Guid.Parse(id) : null },
            _ => throw new ArgumentOutOfRangeException(nameof(changes)),
        });
}

/// <summary>
/// Writes the answer on the suggestion, and the report's source row, in the report's own save (D15, D16). Called by the handlers of
/// the commands a person's own screens send, after every check of theirs: the suggestion adds none, and lifts one. An undo puts the
/// report's earlier place back without asking whether the person may read locations (<see cref="Incidents.IncidentLocationRules"/>).
/// </summary>
internal static class SuggestionCompletion
{
    /// <summary>
    /// The suggestion the user's running accept is of, tracked. Read before the report's save takes a number or a lock, so an accept
    /// that lost its mark (dispatch changed the call, or it took too long) makes nothing.
    /// </summary>
    public static async Task<InterfaceSuggestion> MarkedAsync(IApplicationDbContext db, Guid suggestionId, Guid userId, CancellationToken cancellationToken)
    {
        var suggestion = await SuggestionScope.FindAsync(db, suggestionId, cancellationToken);
        suggestion.EnsureMarkedBy(userId);
        return suggestion;
    }

    /// <summary>Accepted: <paramref name="incident"/>, in this save, is or has what it proposed.</summary>
    public static void Accept(
        IApplicationDbContext db, InterfaceSuggestion suggestion, Incident incident, IReadOnlyList<InterfaceFieldChange> changes, Guid userId, DateTime nowUtc)
    {
        suggestion.Accept(userId, incident.Id, nowUtc);
        db.InterfaceRecordSources.Add(InterfaceRecordSource.Of(suggestion, changes));
    }

    /// <summary>Undone: this save puts back what the accept wrote, or deletes the draft it made.</summary>
    public static async Task UndoAsync(IApplicationDbContext db, Guid suggestionId, Incident incident, Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var suggestion = await SuggestionScope.FindAsync(db, suggestionId, cancellationToken);
        var source = await db.InterfaceRecordSources.SingleAsync(s => s.SuggestionId == suggestion.Id, cancellationToken);
        if (source.RecordId != incident.Id)
            throw new InvalidOperationException("The suggestion was accepted for another report.");
        suggestion.Undo(userId, nowUtc);
        source.MarkUndone(userId, nowUtc);
    }
}
