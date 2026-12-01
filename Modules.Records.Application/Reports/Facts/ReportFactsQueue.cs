namespace Modules.Records.Application.Reports.Facts;

/// <summary>
/// <c>ReportFactsQueue</c>: work for <c>ReportFactsWorker</c> (roadmap 1.21, D34). A row asks for one record's facts to
/// be built again (an incident, arrest, citation or case), or for every record a change reaches to be queued: a location
/// corrected, a charge of the catalog changed, or the whole agency (the first fill, and a change to a setting every row
/// depends on). A save that would otherwise touch thousands of records adds one row and does not wait for them (D33).
/// Rows are worked off and deleted; the same record queued twice is built once per pass.
/// </summary>
public sealed class ReportFactsQueueEntry : IReportFact
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>
    /// The agency whose records are queued, or <see cref="Guid.Empty"/> for a location or a charge, which reach every
    /// agency of the jurisdiction: their records are queued under their own agencies when the row is expanded.
    /// </summary>
    public Guid AgencyId { get; private set; }

    /// <summary>One of <see cref="ReportFactRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The record's id, or the location's, the charge's or the agency's.</summary>
    public Guid RecordId { get; private set; }

    public DateTime QueuedAtUtc { get; private set; }

    private ReportFactsQueueEntry() { } // EF

    public ReportFactsQueueEntry(Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, DateTime nowUtc)
    {
        if (recordType.Length is 0 or > ReportFactRecordTypes.MaxLength)
            throw new ArgumentException($"Unknown record type: {recordType}.", nameof(recordType));
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        RecordType = recordType;
        RecordId = recordId;
        QueuedAtUtc = nowUtc;
    }
}

/// <summary>
/// <c>ReportFactsState</c>: one row per agency, saying whether its facts may be read (D34). Until the first fill has
/// finished every report answers "Figures are being prepared" (<c>report-facts-building</c>), never zeros.
/// </summary>
public sealed class ReportFactsState : IReportFact
{
    public Guid AgencyId { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>When the first fill queued every record of the agency.</summary>
    public DateTime FirstFillQueuedAtUtc { get; private set; }

    /// <summary>When the queue first ran dry after that: from then on the facts may be read.</summary>
    public DateTime? FirstFillCompletedAtUtc { get; private set; }

    /// <summary>When the worker's refresh (hourly by default) last compared the facts with the records and queued what differed.</summary>
    public DateTime? LastRefreshAtUtc { get; private set; }

    /// <summary>
    /// The builder version (<c>ReportFactBuilder.Version</c>) the agency's rows were last queued for. When the builder's is
    /// newer the worker queues the whole agency again; the reports keep reading the older rows meanwhile, marked refreshing.
    /// </summary>
    public int BuilderVersion { get; private set; }

    private ReportFactsState() { } // EF

    public ReportFactsState(Guid jurisdictionId, Guid agencyId, DateTime nowUtc, int builderVersion)
    {
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        FirstFillQueuedAtUtc = nowUtc;
        BuilderVersion = builderVersion;
    }

    /// <summary>The agency's every record is queued again for <paramref name="builderVersion"/>.</summary>
    public void Requeued(int builderVersion) => BuilderVersion = builderVersion;

    public bool FirstFillCompleted => FirstFillCompletedAtUtc is not null;

    public void CompleteFirstFill(DateTime nowUtc) => FirstFillCompletedAtUtc ??= nowUtc;

    public void Refreshed(DateTime nowUtc) => LastRefreshAtUtc = nowUtc;
}
