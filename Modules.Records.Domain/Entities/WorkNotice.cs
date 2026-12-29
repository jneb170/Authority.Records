using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Something that happened to a user's work, told to them on the home page (roadmap 4.4): their report came back, a case was given
/// to them. It holds who is told, what kind of thing happened, to which record, who did it and when, all as ids and codes: never a
/// name, a number or a word of the record. What the user reads is asked of the record each time, through the rules its own page
/// uses, so a record they may no longer see takes its notices with it.
/// </summary>
/// <remarks>
/// One row per user, agency, thing and topic (<see cref="WorkNoticeTopics"/>): a report returned, sent in again and then
/// approved is one row that says the last of it.
/// </remarks>
public sealed class WorkNotice : IMultiTenant, IAgencyOwned
{
    /// <summary>The most notices kept for a user in an agency; the oldest goes when another comes.</summary>
    public const int MaxPerUser = 100;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The record's agency: the user reads it while working there.</summary>
    public Guid AgencyId { get; private set; }

    /// <summary>Whom it tells.</summary>
    public Guid UserId { get; private set; }

    /// <summary>One of <see cref="WorkNoticeKinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The kind's topic, which a later notice about the same thing replaces.</summary>
    public string Topic { get; private set; } = string.Empty;

    /// <summary>The record it leads to: one of <see cref="WorkNoticeRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>What it is about: the record itself, a supplement's link to its report, or a case's task.</summary>
    public Guid AboutId { get; private set; }

    /// <summary>Who did it.</summary>
    public Guid ByUserId { get; private set; }

    /// <summary>When it happened: what the list is sorted by, and what its age is counted from.</summary>
    public DateTime HappenedAtUtc { get; private set; }

    /// <summary>
    /// When the user cleared it, or it was settled by what came next (the returned report was sent in again). The row stays until its
    /// days are over, so that the same event delivered twice does not bring it back.
    /// </summary>
    public DateTime? ClearedAtUtc { get; private set; }

    private WorkNotice() { } // EF

    public WorkNotice(
        Guid jurisdictionId, Guid agencyId, Guid userId, string kind, string recordType, Guid recordId, Guid aboutId, Guid byUserId,
        DateTime happenedAtUtc)
    {
        Topic          = WorkNoticeKinds.TopicOf(kind);
        if (!WorkNoticeRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"No notice leads to a record of type {recordType}.", nameof(recordType));
        // A notice about a connection says one thing, and nothing about a report is ever told as a connection's: the interface engine,
        // which may write no part of a record, may write these (InterfaceEngineSaveGuard).
        if ((recordType == WorkNoticeRecordTypes.InterfaceConnection) != (kind == WorkNoticeKinds.AcceptanceStopped))
            throw new ArgumentException($"A notice of kind {kind} does not lead to a record of type {recordType}.", nameof(recordType));
        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId       = agencyId;
        UserId         = userId;
        Kind           = kind;
        RecordType     = recordType;
        RecordId       = recordId;
        AboutId        = aboutId;
        ByUserId       = byUserId;
        HappenedAtUtc  = happenedAtUtc;
    }
}

/// <summary>
/// What a notice can say happened. The words are the screen's. A report is an incident, an arrest or a field contact, by the
/// notice's record type; a supplement is told on its incident.
/// </summary>
public static class WorkNoticeKinds
{
    /// <summary>A report the user wrote, sent in or answers for was returned for changes.</summary>
    public const string Returned = "Returned";
    public const string Approved = "Approved";

    /// <summary>A report the user returned was sent in again.</summary>
    public const string BackForReview = "BackForReview";

    public const string SupplementReturned = "SupplementReturned";
    public const string SupplementApproved = "SupplementApproved";
    public const string SupplementBackForReview = "SupplementBackForReview";

    /// <summary>The user asked for a closed report to be reopened, and that was granted.</summary>
    public const string ReopenApproved = "ReopenApproved";
    public const string ReopenDeclined = "ReopenDeclined";

    /// <summary>The user is the case's investigator now.</summary>
    public const string CaseAssigned = "CaseAssigned";

    /// <summary>The user's request to suspend or close a case was approved.</summary>
    public const string CaseRequestApproved = "CaseRequestApproved";
    public const string CaseRequestReturned = "CaseRequestReturned";

    /// <summary>The user has a task on a case.</summary>
    public const string TaskAssigned = "TaskAssigned";

    /// <summary>A task the user gave somebody was done.</summary>
    public const string TaskDone = "TaskDone";

    /// <summary>
    /// A connection's automatic acceptance stopped itself (roadmap 1G.0 PR 23, A18), told to who may start it again. The record is the
    /// connection; why it stopped is read from it each time.
    /// </summary>
    public const string AcceptanceStopped = "AcceptanceStopped";

    private static readonly IReadOnlyDictionary<string, string> Topics = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Returned]                = WorkNoticeTopics.Review,
        [Approved]                = WorkNoticeTopics.Review,
        [BackForReview]           = WorkNoticeTopics.BackForReview,
        [SupplementReturned]      = WorkNoticeTopics.Review,
        [SupplementApproved]      = WorkNoticeTopics.Review,
        [SupplementBackForReview] = WorkNoticeTopics.BackForReview,
        [ReopenApproved]          = WorkNoticeTopics.Reopen,
        [ReopenDeclined]          = WorkNoticeTopics.Reopen,
        [CaseAssigned]            = WorkNoticeTopics.Assignment,
        [CaseRequestApproved]     = WorkNoticeTopics.CaseRequest,
        [CaseRequestReturned]     = WorkNoticeTopics.CaseRequest,
        [TaskAssigned]            = WorkNoticeTopics.Task,
        [TaskDone]                = WorkNoticeTopics.Task,
        [AcceptanceStopped]       = WorkNoticeTopics.AcceptanceStop,
    };

    public static IReadOnlyCollection<string> All { get; } = [.. Topics.Keys];

    public static string TopicOf(string kind) =>
        Topics.TryGetValue(kind, out var topic) ? topic : throw new ArgumentException($"Unknown kind of notice: {kind}.", nameof(kind));
}

/// <summary>What a notice is the last word on: a later one of the same topic about the same thing takes its place.</summary>
public static class WorkNoticeTopics
{
    public const string Review = "Review";
    public const string BackForReview = "BackForReview";
    public const string Reopen = "Reopen";
    public const string Assignment = "Assignment";
    public const string CaseRequest = "CaseRequest";
    public const string Task = "Task";
    public const string AcceptanceStop = "AcceptanceStop";
}

/// <summary>The records a notice leads to.</summary>
public static class WorkNoticeRecordTypes
{
    /// <summary>An interface connection, as the audit log names one: no record of a person, and nobody's work but its administrators'.</summary>
    public const string InterfaceConnection = "InterfaceConnection";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        PinnedRecordTypes.Incident, PinnedRecordTypes.Arrest, PinnedRecordTypes.Case, RestrictableRecordTypes.FieldContact, InterfaceConnection,
    };
}
