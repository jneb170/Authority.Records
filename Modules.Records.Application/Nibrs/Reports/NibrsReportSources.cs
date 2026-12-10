using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Reports;

/// <summary>
/// Builds a record's report as it stands now (roadmap 1.2, specification section 5), for the tracker, the acceptance
/// command and the NIBRS views alike, so all three compare the same projection. Every read goes through the tenant and
/// agency query filters, never across tenants; the report is the agency's, so it reads every linked record whatever the
/// caller may see, as the check does.
/// </summary>
public static class NibrsReportSources
{
    public static NibrsArrestSourceKind ToArrestKind(NibrsReportSourceKind kind) => kind switch
    {
        NibrsReportSourceKind.Arrest => NibrsArrestSourceKind.Arrest,
        NibrsReportSourceKind.Citation => NibrsArrestSourceKind.Citation,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An incident is not an arrest or citation."),
    };

    public static NibrsReportSourceKind FromArrestKind(NibrsArrestSourceKind kind) =>
        kind == NibrsArrestSourceKind.Arrest ? NibrsReportSourceKind.Arrest : NibrsReportSourceKind.Citation;

    /// <summary>The incident's Group A report against <paramref name="context"/> (built by <see cref="IncidentNibrsContext"/>).</summary>
    public static NibrsReportAssessment Assess(Incident incident, NibrsCheckContext context) =>
        NibrsIncidentReport.WhyNotReported(incident, context) is { } why
            ? NibrsReportAssessment.NotReportedFor(why)
            : NibrsReportAssessment.Reported(NibrsIncidentReport.Build(incident, context));

    /// <summary>The incident's Group A report, with its context built here.</summary>
    public static async Task<NibrsReportAssessment> ForIncidentAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var (context, _, _) = await IncidentNibrsContext.BuildWithArrestsAsync(db, incident, cancellationToken);
        return Assess(incident, context);
    }

    /// <summary>
    /// The Group B report kept under <paramref name="kind"/> and <paramref name="id"/>: the apprehension that holds the
    /// record, when it is still a Group B report with that record as its primary.
    /// </summary>
    /// <param name="classified">The record's apprehension, or null when the record is gone (deleted).</param>
    public static NibrsReportAssessment AssessGroupB(NibrsClassifiedApprehension? classified, NibrsArrestSourceKind kind, Guid id, AgencyNibrsSettings settings)
    {
        if (classified is null)
        {
            return NibrsReportAssessment.NotReportedFor(new NibrsNotReported(NibrsNotReportedReason.Deleted,
                kind == NibrsArrestSourceKind.Arrest ? "The arrest is deleted." : "The citation is deleted."));
        }

        if (NibrsGroupBArrestReport.WhyNotReported(classified.Apprehension, classified.Report, kind, id) is { } why)
            return NibrsReportAssessment.NotReportedFor(why);

        return NibrsReportAssessment.Reported(NibrsGroupBArrestReport.Build(
            classified.Apprehension, classified.Report, new NibrsArrestCheckContext(settings.Ori, settings.Today(DateTime.UtcNow))));
    }

    /// <summary>The Group B report kept under an arrest or citation, with its apprehension loaded here.</summary>
    public static async Task<NibrsReportAssessment> ForGroupBAsync(
        IApplicationDbContext db, Guid jurisdictionId, NibrsArrestSourceKind kind, Guid id, AgencyNibrsSettings settings, CancellationToken cancellationToken)
    {
        var set = await NibrsArresteeLoader.ForRecordAsync(db, jurisdictionId, kind, id, settings, cancellationToken);
        return AssessGroupB(set.Containing(kind, id), kind, id, settings);
    }

    /// <summary>
    /// The current report of the record <paramref name="state"/> is kept for, read inside the row's agency whatever the
    /// caller's filters (the outbox processor's are jurisdiction-wide). A source the filters do not return is deleted:
    /// it is the row's own agency's, so nothing else hides it.
    /// </summary>
    public static async Task<NibrsReportAssessment> CurrentAsync(
        IApplicationDbContext db, NibrsReportState state, Func<Guid, Task<AgencyNibrsSettings>> settingsOf, CancellationToken cancellationToken)
    {
        if (state.SourceKind == NibrsReportSourceKind.Incident)
            return await IncidentCurrentAsync(db, state.JurisdictionId, state.AgencyId, state.SourceId, cancellationToken);

        var settings = await settingsOf(state.AgencyId);
        return await ForGroupBAsync(db, state.JurisdictionId, ToArrestKind(state.SourceKind), state.SourceId, settings, cancellationToken);
    }

    /// <summary>
    /// The current report of the record kept under <paramref name="kind"/> and <paramref name="sourceId"/> in
    /// <paramref name="agencyId"/>, whether or not the state ever accepted it: read as <see cref="CurrentAsync(IApplicationDbContext, NibrsReportState, Func{Guid, Task{AgencyNibrsSettings}}, CancellationToken)"/>
    /// reads it, a source the filters do not return being deleted.
    /// </summary>
    public static Task<NibrsReportAssessment> CurrentAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, NibrsReportSourceKind kind, Guid sourceId, AgencyNibrsSettings settings,
        CancellationToken cancellationToken) =>
        kind == NibrsReportSourceKind.Incident
            ? IncidentCurrentAsync(db, jurisdictionId, agencyId, sourceId, cancellationToken)
            : ForGroupBAsync(db, jurisdictionId, ToArrestKind(kind), sourceId, settings, cancellationToken);

    private static async Task<NibrsReportAssessment> IncidentCurrentAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid incidentId, CancellationToken cancellationToken)
    {
        var incident = await db.Incidents.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == incidentId && i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId, cancellationToken);
        return incident is null
            ? NibrsReportAssessment.NotReportedFor(new NibrsNotReported(NibrsNotReportedReason.Deleted, "The incident is deleted."))
            : await ForIncidentAsync(db, incident, cancellationToken);
    }
}

/// <summary>
/// A record's NIBRS report status as its NIBRS view shows it, recomputed live (roadmap 1.2, specification section 5):
/// what the state accepted and whether the record still reports the same, so a missed event cannot show a wrong state.
/// </summary>
/// <param name="IsReported">The record is that kind of report now.</param>
/// <param name="NotReportedReason">
/// Why it is not, when it is not: in detail only where the reader may open what the detail names, otherwise in words
/// that name no other record (<see cref="NibrsNotReported.Neutral"/>).
/// </param>
/// <param name="CurrentFingerprint">
/// The fingerprint of the report as it stands, null when it is not reported: what the screen sends as
/// <c>ExpectedFingerprint</c> when the clerk records that the state accepted the report shown. Given only to a reader
/// who holds <c>nibrs.report</c> and may open every record the report draws on: it hashes every segment, arrestees'
/// DE 47 to 52 included, so a reader who could not see those values could test guesses against it.
/// </param>
/// <param name="Status">The status now; null when the state never accepted it. A report the state deleted stays Deleted.</param>
/// <param name="ChangeSummary">Which segments differ from what the state accepted, or why the report needs deleting.</param>
/// <param name="AcceptedKeys">The ORI and the numbers and date the state accepted it under, which a deletion names.</param>
/// <param name="LastSubmission">
/// The last submission sent to the state that carried the report, with the state's results on it reduced for this reader
/// (roadmap 1.15, "Report status and the work queue"; <see cref="NibrsLastSubmissions"/>): given only to a reader who holds
/// <c>nibrs.report</c> at a scope that covers the record, as the submission's items are. Null otherwise, or when none did,
/// and never filled on the answer of a recorded acceptance or deletion (read the record's view for it).
/// </param>
public sealed record NibrsReportStatusDto(
    NibrsReportSourceKind SourceKind,
    Guid SourceId,
    NibrsReportType ReportType,
    bool IsReported,
    string? NotReportedReason,
    string? CurrentFingerprint,
    NibrsReportStatus? Status,
    string? ChangeSummary,
    DateOnly? AcceptedOn,
    DateTime? AcceptedAtUtc,
    string? AcceptedReference,
    NibrsReportKeys? AcceptedKeys,
    DateOnly? DeletedOn,
    NibrsLastSubmissionDto? LastSubmission = null)
{
    /// <summary>The status <paramref name="state"/> has against <paramref name="current"/>, without changing it, for one reader.</summary>
    /// <param name="disclosure">What this reader may be told; see the parameters of this record.</param>
    public static NibrsReportStatusDto From(
        NibrsReportSourceKind sourceKind, Guid sourceId, NibrsReportType reportType, NibrsReportAssessment current, NibrsReportState? state,
        NibrsReportDisclosure disclosure)
    {
        var (status, summary) = state is null ? ((NibrsReportStatus?)null, (string?)null) : state.Evaluate(current);
        return new NibrsReportStatusDto(
            sourceKind,
            sourceId,
            reportType,
            current.Report is not null,
            disclosure.ReasonDetail ? current.NotReported?.Detail : current.NotReported?.Neutral,
            disclosure.Fingerprint ? current.Fingerprint : null,
            status,
            disclosure.Arrestees ? summary : NibrsReportState.WithoutArresteeDetail(summary),
            state?.AcceptedOn,
            state?.AcceptedAtUtc,
            state?.AcceptedReference,
            state?.Keys,
            state?.DeletedOn);
    }
}

/// <summary>What a report status may tell one reader (roadmap 1.2, specification "What each view shows to whom").</summary>
/// <param name="Fingerprint">The current fingerprint: the reader holds <c>nibrs.report</c> and may open every record the report draws on.</param>
/// <param name="ReasonDetail">Why the record is not reported, in detail: the reader may open whatever the detail names.</param>
/// <param name="Arrestees">Which segments changed, the Arrestee segment included: the reader may open every arrestee.</param>
public sealed record NibrsReportDisclosure(bool Fingerprint, bool ReasonDetail, bool Arrestees)
{
    /// <summary>Nothing beyond what a list or the audit trail says: no fingerprint, no detail, no arrestee changes.</summary>
    public static NibrsReportDisclosure Neutral { get; } = new(false, false, false);
}
