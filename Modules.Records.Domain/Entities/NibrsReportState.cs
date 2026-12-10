using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What the state program holds of one report (roadmap 1.2, specification section 5): the projection the state
/// accepted, its fingerprint and keys, and whether the record still reports the same. One row per reported unit, a
/// Group A Incident Report of an incident or a Group B Arrest Report of an apprehension's primary arrest or citation; no
/// row means never accepted. A row can also hold a copy the state has that the agency never recorded (roadmap 1.15,
/// <see cref="RecordStateCopy"/>): its keys and no projection. Created through <see cref="Factories.NibrsReportStateFactory"/>. It writes only itself,
/// never the record, so it needs no lock.
/// </summary>
public sealed class NibrsReportState : AggregateRoot, IMultiTenant, IAgencyOwned
{
    /// <summary>The state's confirmation number, as long as DPS's.</summary>
    public const int ReferenceMaxLength = 50;
    public const int ChangeSummaryMaxLength = 500;

    /// <summary>DE 2 is 12 characters and DE 41 is 12, but a record's number may be longer than the report can carry (RMS-001, RMS-002).</summary>
    public const int NumberMaxLength = 50;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The incident, or for a Group B report the apprehension's primary arrest or citation.</summary>
    public NibrsReportSourceKind SourceKind { get; private set; }
    public Guid SourceId { get; private set; }

    /// <summary>The source's record number, for the work queue's link; a record keeps its number.</summary>
    public long SourceRecordNumber { get; private set; }

    public NibrsReportType ReportType { get; private set; }
    public NibrsReportStatus Status { get; private set; }

    /// <summary>The projection as the state accepted it (<see cref="NibrsReportJson"/>), with its version.</summary>
    public string AcceptedProjection { get; private set; } = string.Empty;
    public int AcceptedProjectionVersion { get; private set; }
    public string AcceptedFingerprint { get; private set; } = string.Empty;

    /// <summary>The date the state accepted it, as the clerk recorded it (agency-local).</summary>
    public DateOnly AcceptedOn { get; private set; }

    /// <summary>When the acceptance was recorded.</summary>
    public DateTime AcceptedAtUtc { get; private set; }
    public Guid AcceptedByUserId { get; private set; }
    public string? AcceptedReference { get; private set; }

    /// <summary>The keys as accepted (<see cref="Keys"/>): a delete action names them (errors 197, 797 to 799).</summary>
    public string? AcceptedOri { get; private set; }
    public string AcceptedNumber { get; private set; } = string.Empty;
    public DateOnly? AcceptedDate { get; private set; }

    /// <summary>The fingerprint the tracker last computed for the record; null when it was not that kind of report.</summary>
    public string? CurrentFingerprint { get; private set; }

    /// <summary>When the tracker last found the record changed, and which segments differ (or why it needs deleting).</summary>
    public DateTime? ChangedAtUtc { get; private set; }
    public string? ChangeSummary { get; private set; }

    /// <summary>The date the state deleted it, as recorded, and when and by whom that was recorded.</summary>
    public DateOnly? DeletedOn { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    public Guid? DeletedByUserId { get; private set; }

    public NibrsReportKeys Keys => new(AcceptedOri, AcceptedNumber, AcceptedDate);

    private NibrsReportState() { } // EF Core materialization: must not raise events.

    internal NibrsReportState(Guid jurisdictionId, Guid agencyId, NibrsReportSourceKind sourceKind, Guid sourceId, long sourceRecordNumber, NibrsReportType reportType)
    {
        if (jurisdictionId == Guid.Empty) throw new ArgumentException("A report belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty) throw new ArgumentException("A report belongs to an agency.", nameof(agencyId));
        if (sourceId == Guid.Empty) throw new ArgumentException("A report names its record.", nameof(sourceId));
        if (TypeOf(sourceKind) != reportType)
            throw new ArgumentException($"A {sourceKind} is the source of a {TypeOf(sourceKind)} report, not a {reportType} report.", nameof(reportType));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        SourceKind = sourceKind;
        SourceId = sourceId;
        SourceRecordNumber = sourceRecordNumber;
        ReportType = reportType;
    }

    /// <summary>The kind of report a source kind holds: an incident's is a Group A Incident Report, an arrest's or citation's a Group B Arrest Report.</summary>
    public static NibrsReportType TypeOf(NibrsReportSourceKind sourceKind) =>
        sourceKind == NibrsReportSourceKind.Incident ? NibrsReportType.GroupAIncident : NibrsReportType.GroupBArrest;

    /// <summary>
    /// Records that the state accepted <paramref name="report"/>, the record's report as it stands, and that it is the
    /// one the clerk was shown: <paramref name="expectedFingerprint"/> is the fingerprint the screen showed, and a
    /// change made since (while the clerk was keying the report into the state's portal) is refused as a conflict
    /// (<see cref="RecordVersionConflictException"/>) rather than recorded as accepted. Allowed whatever the check
    /// finds: the state's own edits decide acceptance. Allowed from every status: a Deleted report that is reportable
    /// again is accepted as if it never was. This is the clerk's acceptance of a report keyed into the state's portal, or of a
    /// correction; a report a submission sent is accepted as the file held it, from the state's answer on the submission's
    /// item (<see cref="RecordSentAcceptance"/>, roadmap 1.15, D14), and while it waits for that answer the handler refuses
    /// this (D16).
    /// </summary>
    /// <param name="acceptedOn">The date the state accepted it, not after <paramref name="agencyToday"/>.</param>
    /// <param name="reference">The state's confirmation number, optional, up to <see cref="ReferenceMaxLength"/>.</param>
    public void RecordAcceptance(INibrsReport report, string expectedFingerprint, DateOnly acceptedOn, string? reference, DateOnly agencyToday,
        Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ReportType != ReportType)
            throw new ArgumentException($"This is a {ReportType} report, not a {report.ReportType} report.", nameof(report));

        var fingerprint = NibrsReportFingerprint.Of(report);
        if (!string.Equals(fingerprint, expectedFingerprint?.Trim(), StringComparison.Ordinal))
            throw new RecordVersionConflictException("NIBRS report");

        Accept(report, fingerprint, acceptedOn, reference, agencyToday, submissionId: null, userId, nowUtc);
    }

    /// <summary>
    /// Records that the state accepted the report a submission sent (roadmap 1.15, D14): <paramref name="sent"/> is the
    /// report as the file held it, read back from the submission's item, which may be older than the record's report now.
    /// No expected-fingerprint check: what was sent is what the state holds. The caller then applies the record's current
    /// report (<see cref="ApplyCurrent"/>), so a change made after preparing shows at once as
    /// <see cref="NibrsReportStatus.ChangedSinceAcceptance"/>. Allowed from every status, as <see cref="RecordAcceptance"/> is.
    /// </summary>
    /// <param name="acceptedOn">The date the state accepted it (agency-local), not after <paramref name="agencyToday"/>.</param>
    /// <param name="reference">The state's batch or confirmation number, optional, up to <see cref="ReferenceMaxLength"/>.</param>
    /// <param name="submissionId">The submission that sent it.</param>
    public void RecordSentAcceptance(INibrsReport sent, DateOnly acceptedOn, string? reference, DateOnly agencyToday, Guid submissionId,
        Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(sent);
        if (sent.ReportType != ReportType)
            throw new ArgumentException($"This is a {ReportType} report, not a {sent.ReportType} report.", nameof(sent));
        if (submissionId == Guid.Empty)
            throw new ArgumentException("A sent report names its submission.", nameof(submissionId));

        Accept(sent, NibrsReportFingerprint.Of(sent), acceptedOn, reference, agencyToday, submissionId, userId, nowUtc);
    }

    /// <summary>
    /// Records that the state holds a copy of this report the agency never recorded (roadmap 1.15, "Responses": a first
    /// report refused with 056 or 759 because a withdrawn file arrived after all, the previous RMS sent it, or it was keyed
    /// into the portal). Stores the keys sent and no projection, so the report is
    /// <see cref="NibrsReportStatus.ChangedSinceAcceptance"/> ("The state holds a copy this agency did not record: replace
    /// it") and the next submission sends a D and the whole report (D4). Recording 1.2's manual acceptance instead would
    /// hide a copy that may differ. Only for a report never recorded, or one the state deleted: a report whose copy is
    /// recorded already is refused.
    /// </summary>
    /// <param name="sentKeys">The keys the refused report carried: the state holds a report under them.</param>
    /// <param name="recordedOn">The date the state's answer was received (agency-local), not after <paramref name="agencyToday"/>.</param>
    /// <returns>Whether anything changed: the same copy recorded again changes nothing (D16).</returns>
    public bool RecordStateCopy(NibrsReportKeys sentKeys, DateOnly recordedOn, DateOnly agencyToday, Guid submissionId, Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(sentKeys);
        if (submissionId == Guid.Empty)
            throw new ArgumentException("A state copy is learned from a submission.", nameof(submissionId));
        if (HoldsUnrecordedStateCopy && Keys == sentKeys)
            return false;
        if (AcceptedAtUtc != default && Status != NibrsReportStatus.Deleted)
        {
            throw new DomainException("nibrs.report.copy-on-file",
                "This agency already records the state's copy of this report: replace or delete it in the next submission.");
        }
        if (recordedOn > agencyToday)
            throw new DomainException("nibrs.report.accepted-future", "The date the state answered can't be after today.");
        if (string.IsNullOrWhiteSpace(sentKeys.Number) || sentKeys.Number.Length > NumberMaxLength || sentKeys.Ori is { Length: > 9 })
            throw new ArgumentException("The keys name the report as it was sent.", nameof(sentKeys));

        var previous = AcceptedAtUtc == default ? (NibrsReportStatus?)null : Status;

        Status = NibrsReportStatus.ChangedSinceAcceptance;
        AcceptedProjection = string.Empty;
        AcceptedProjectionVersion = 0;
        AcceptedFingerprint = string.Empty;
        CurrentFingerprint = null;
        AcceptedOn = recordedOn;
        AcceptedAtUtc = nowUtc;
        AcceptedByUserId = userId;
        AcceptedReference = null;
        AcceptedOri = sentKeys.Ori;
        AcceptedNumber = sentKeys.Number;
        AcceptedDate = sentKeys.Date;
        ChangedAtUtc = nowUtc;
        ChangeSummary = StateCopySummary;
        DeletedOn = null;
        DeletedAtUtc = null;
        DeletedByUserId = null;

        AddDomainEvent(new NibrsReportStateCopyRecordedDomainEvent(
            Id, SourceKind, SourceId, SourceRecordNumber, ReportType, recordedOn, previous, submissionId, userId));
        return true;
    }

    /// <summary>The state holds a copy recorded by <see cref="RecordStateCopy"/>: its keys, and no projection.</summary>
    public bool HoldsUnrecordedStateCopy =>
        AcceptedAtUtc != default && AcceptedProjection.Length == 0 && Status != NibrsReportStatus.Deleted;

    private void Accept(INibrsReport report, string fingerprint, DateOnly acceptedOn, string? reference, DateOnly agencyToday,
        Guid? submissionId, Guid userId, DateTime nowUtc)
    {
        if (acceptedOn > agencyToday)
            throw new DomainException("nibrs.report.accepted-future", "The date the state accepted the report can't be after today.");

        var trimmed = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (trimmed is { Length: > ReferenceMaxLength })
            throw new DomainException("nibrs.report.reference-too-long", $"The state's confirmation number is at most {ReferenceMaxLength} characters.");

        var keys = report.Keys;
        if (keys.Number.Length > NumberMaxLength)
        {
            throw new DomainException("nibrs.report.number-too-long",
                $"The record's number is longer than {NumberMaxLength} characters, so it can't have been reported. Correct the number format.");
        }

        var previous = AcceptedAtUtc == default ? (NibrsReportStatus?)null : Status;

        Status = NibrsReportStatus.Accepted;
        AcceptedProjection = NibrsReportJson.Serialize(report);
        AcceptedProjectionVersion = report.Version;
        AcceptedFingerprint = fingerprint;
        CurrentFingerprint = fingerprint;
        AcceptedOn = acceptedOn;
        AcceptedAtUtc = nowUtc;
        AcceptedByUserId = userId;
        AcceptedReference = trimmed;
        AcceptedOri = keys.Ori;
        AcceptedNumber = keys.Number;
        AcceptedDate = keys.Date;
        ChangedAtUtc = null;
        ChangeSummary = null;
        DeletedOn = null;
        DeletedAtUtc = null;
        DeletedByUserId = null;

        AddDomainEvent(new NibrsReportAcceptedDomainEvent(
            Id, SourceKind, SourceId, SourceRecordNumber, ReportType, fingerprint, acceptedOn, trimmed, previous, userId, submissionId));
    }

    /// <summary>
    /// Records that the state deleted the report (action D): from <see cref="NibrsReportStatus.DeletionNeeded"/>, and
    /// from <see cref="NibrsReportStatus.Accepted"/> or <see cref="NibrsReportStatus.ChangedSinceAcceptance"/> when the
    /// agency withdraws a report for another reason (an incident referred to another agency, User Manual 1.5).
    /// </summary>
    /// <param name="deletedOn">The date the state deleted it: not after <paramref name="agencyToday"/>, nor before it was accepted.</param>
    public void RecordDeletion(DateOnly deletedOn, DateOnly agencyToday, Guid userId, DateTime nowUtc)
    {
        if (Status == NibrsReportStatus.Deleted)
            throw new DomainException("nibrs.report.already-deleted", "The state's deletion of this report is already recorded.");
        if (deletedOn > agencyToday)
            throw new DomainException("nibrs.report.deleted-future", "The date the state deleted the report can't be after today.");
        if (deletedOn < AcceptedOn)
            throw new DomainException("nibrs.report.deleted-before-accepted", $"The state accepted this report on {AcceptedOn:yyyy-MM-dd}, so it can't have deleted it earlier.");

        var previous = Status;
        Status = NibrsReportStatus.Deleted;
        DeletedOn = deletedOn;
        DeletedAtUtc = nowUtc;
        DeletedByUserId = userId;

        AddDomainEvent(new NibrsReportDeletedDomainEvent(Id, SourceKind, SourceId, SourceRecordNumber, ReportType, deletedOn, previous, userId));
    }

    /// <summary>
    /// The status the record's current report gives, without changing anything: what the tracker would set, and what
    /// the record's own NIBRS view shows, so a missed event cannot show a wrong state on the record itself.
    /// <list type="bullet">
    /// <item>Deleted stays Deleted: a report the state deleted that becomes reportable again is treated as never accepted.</item>
    /// <item>Not that kind of report now: <see cref="NibrsReportStatus.DeletionNeeded"/>, with the reason.</item>
    /// <item>The same fingerprint as accepted: <see cref="NibrsReportStatus.Accepted"/>, also when a change is undone.</item>
    /// <item>Otherwise <see cref="NibrsReportStatus.ChangedSinceAcceptance"/>, naming the segments that differ.</item>
    /// </list>
    /// Every reportable change counts, whatever its size (specification section 5): not a setting.
    /// </summary>
    public (NibrsReportStatus Status, string? ChangeSummary) Evaluate(NibrsReportAssessment current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (Status == NibrsReportStatus.Deleted)
            return (NibrsReportStatus.Deleted, ChangeSummary);
        if (current.Report is null)
            // Stored, listed and audited, so the neutral reason: the detail may name another record or a linked incident.
            return (NibrsReportStatus.DeletionNeeded, Truncate(current.NotReported?.Neutral ?? "The record is no longer reported."));
        if (string.Equals(current.Fingerprint, AcceptedFingerprint, StringComparison.Ordinal))
            return (NibrsReportStatus.Accepted, null);
        return (NibrsReportStatus.ChangedSinceAcceptance, Truncate(Summarize(current.Report)));
    }

    /// <summary>
    /// Applies the tracker's current result (<see cref="Evaluate"/>). Idempotent: it compares fingerprints and never
    /// counts events, so a replay or a rebuild leaves the same result. <see cref="ChangedAtUtc"/> moves when the report
    /// changes again, not when the same result is applied twice. Raises
    /// <see cref="NibrsReportStatusChangedDomainEvent"/> when the status changes.
    /// </summary>
    /// <returns>Whether anything changed.</returns>
    public bool ApplyCurrent(NibrsReportAssessment current, DateTime nowUtc)
    {
        var (status, summary) = Evaluate(current);
        if (Status == NibrsReportStatus.Deleted)
            return false;

        var previous = Status;
        var changedAgain = status != NibrsReportStatus.Accepted
                           && (status != previous || summary != ChangeSummary || current.Fingerprint != CurrentFingerprint);
        if (status == previous && summary == ChangeSummary && current.Fingerprint == CurrentFingerprint)
            return false;

        Status = status;
        ChangeSummary = summary;
        CurrentFingerprint = current.Fingerprint;
        ChangedAtUtc = status == NibrsReportStatus.Accepted ? null : changedAgain ? nowUtc : ChangedAtUtc;

        if (status != previous)
        {
            AddDomainEvent(new NibrsReportStatusChangedDomainEvent(
                Id, SourceKind, SourceId, SourceRecordNumber, ReportType, previous, status, summary));
        }

        return true;
    }

    private string Summarize(INibrsReport current)
    {
        // A copy the state holds that the agency never recorded (RecordStateCopy): nothing to compare it with.
        if (AcceptedProjection.Length == 0)
            return StateCopySummary;

        if (AcceptedProjectionVersion != current.Version)
        {
            return $"The NIBRS projection changed (version {AcceptedProjectionVersion} to {current.Version}) since the state accepted this report: resubmit it whole.";
        }

        var accepted = NibrsReportJson.TryRead(AcceptedProjection);
        var segments = accepted is null ? [] : NibrsReportFingerprint.ChangedSegments(accepted, current);
        return segments.Count == 0
            ? ChangedSummary
            : ChangedPrefix + string.Join(", ", segments.Select(NibrsReportFingerprint.Describe)) + ".";
    }

    private const string ChangedSummary = "Changed since the state accepted it.";
    private const string StateCopySummary = "The state holds a copy this agency did not record: replace it.";
    private const string ChangedPrefix = "Changed since the state accepted it: ";

    /// <summary>
    /// <paramref name="summary"/> for a reader who may not open every arrestee the report carries: a change that names
    /// the Arrestee segment, or Texas Segment 9 (whose arrest transaction and arrestee sequence numbers come from a 370
    /// or 90C arrestee, T-936), says only that the report changed, since which part changed would tell them about an
    /// arrestee they cannot see. Any other summary is returned as it is.
    /// </summary>
    public static string? WithoutArresteeDetail(string? summary)
    {
        if (summary is null || !summary.StartsWith(ChangedPrefix, StringComparison.Ordinal) || !summary.EndsWith('.'))
            return summary;

        var segments = summary[ChangedPrefix.Length..^1].Split(", ");
        return segments.Any(ArresteeBearingSegments.Contains) ? ChangedSummary : summary;
    }

    /// <summary>The segments whose change can say something about an arrestee.</summary>
    private static readonly HashSet<string> ArresteeBearingSegments = new(StringComparer.Ordinal)
    {
        NibrsReportFingerprint.Describe(NibrsReportFingerprint.Arrestee),
        NibrsReportFingerprint.Describe(NibrsReportFingerprint.TexasSexualAssault),
    };

    private static string Truncate(string value) =>
        value.Length <= ChangeSummaryMaxLength ? value : value[..(ChangeSummaryMaxLength - 1)] + "…";
}

/// <summary>
/// The record's report as it stands, for <see cref="NibrsReportState.Evaluate"/>: the projection and its fingerprint,
/// or why the record is not that kind of report now.
/// </summary>
public sealed record NibrsReportAssessment
{
    private NibrsReportAssessment(INibrsReport? report, NibrsNotReported? notReported)
    {
        Report = report;
        Fingerprint = report is null ? null : NibrsReportFingerprint.Of(report);
        NotReported = notReported;
    }

    public INibrsReport? Report { get; }
    public string? Fingerprint { get; }

    /// <summary>Why the record is not that kind of report now; null when it is.</summary>
    public NibrsNotReported? NotReported { get; }

    public static NibrsReportAssessment Reported(INibrsReport report) => new(report ?? throw new ArgumentNullException(nameof(report)), null);

    public static NibrsReportAssessment NotReportedFor(NibrsNotReported why) => new(null, why ?? throw new ArgumentNullException(nameof(why)));
}
