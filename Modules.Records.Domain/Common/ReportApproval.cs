namespace Modules.Records.Domain.Common;

/// <summary>
/// Where a report stands in supervisor review (roadmap 1.1, <c>Documents/specs/1.1-report-approval.md</c>).
/// Kept beside <see cref="RecordStatus"/>, not inside it: review happens before a report is opened (the first
/// approval opens it) and again after a reopen, so it is not one more step of Draft, Open, Closed.
/// </summary>
public static class ReviewStatuses
{
    /// <summary>A draft never submitted, or whose submission was withdrawn.</summary>
    public const string NotSubmitted = "NotSubmitted";

    /// <summary>Submitted and waiting for a reviewer. Nothing about the report changes meanwhile.</summary>
    public const string Pending = "Pending";

    /// <summary>Sent back to its authors with comments to address before it is submitted again.</summary>
    public const string Returned = "Returned";

    /// <summary>Approved by a reviewer (or self-approved where the agency allows it).</summary>
    public const string Approved = "Approved";

    /// <summary>Reopened after it was closed while its type needs approval: it must be approved again before it closes.</summary>
    public const string Reopened = "Reopened";

    /// <summary>Changed after approval where the agency asks for re-approval (PR 3): approved again before it closes.</summary>
    public const string Amended = "Amended";

    /// <summary>Left Draft while its type needed no approval, or before review existed. Behaves as before 1.1.</summary>
    public const string NotRequired = "NotRequired";

    public const int MaxLength = 20;

    public static readonly IReadOnlyList<string> All =
        [NotSubmitted, Pending, Returned, Approved, Reopened, Amended, NotRequired];

    /// <summary>The states from which a report can be submitted, whatever the setting says now.</summary>
    public static bool CanSubmitFrom(string status) =>
        status is NotSubmitted or Returned or Reopened or Amended;

    /// <summary>States that still need an approval before the report may close, while approval is required.</summary>
    public static bool AwaitsApproval(string status) =>
        status is NotSubmitted or Pending or Returned or Reopened or Amended;

    public static string Label(string? status) => status switch
    {
        NotSubmitted => "Not submitted",
        Pending      => "Waiting for review",
        Returned     => "Returned",
        Approved     => "Approved",
        Reopened     => "Reopened, needs approval",
        Amended      => "Amended, needs approval",
        NotRequired  => "No review required",
        _            => status ?? string.Empty,
    };
}

/// <summary>How a submission for review ended. Each submission is one <c>IncidentReview</c> row, never removed.</summary>
public static class ReviewOutcomes
{
    public const string Pending   = "Pending";
    public const string Approved  = "Approved";
    public const string Returned  = "Returned";
    public const string Withdrawn = "Withdrawn";

    public const int MaxLength = 20;

    public static string Label(string? outcome) => outcome switch
    {
        Pending   => "Waiting for review",
        Approved  => "Approved",
        Returned  => "Returned",
        Withdrawn => "Withdrawn",
        _         => outcome ?? string.Empty,
    };
}

/// <summary>The report types an agency can route for approval, the values of <see cref="ConfigurationKeys.ReportApprovalRequired"/>.</summary>
public static class ReportApprovalTypes
{
    public const string Incident   = "Incident";
    public const string Supplement = "Supplement";
    public const string Arrest     = "Arrest";

    /// <summary>The setting's value for "no report type needs approval".</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<string> All = [Incident, Supplement, Arrest];

    /// <summary>The roadmap's default: every incident report and its supplements.</summary>
    public const string Default = "Incident,Supplement";

    /// <summary>
    /// The types the setting names, or the default when it is unset or holds anything that is not a known type
    /// (so a typo never turns approval off). "None" is the only way to require nothing.
    /// </summary>
    public static IReadOnlySet<string> FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return Parse(Default)!;
        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return new HashSet<string>(StringComparer.Ordinal);
        return Parse(trimmed) ?? Parse(Default)!;
    }

    /// <summary>The types in <paramref name="value"/>, or null when any part is not a known type or none is given.</summary>
    public static IReadOnlySet<string>? Parse(string? value)
    {
        var parts = (value ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return null;

        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var known = All.FirstOrDefault(t => string.Equals(t, part, StringComparison.OrdinalIgnoreCase));
            if (known is null)
                return null;
            result.Add(known);
        }

        return result;
    }
}

/// <summary>Values for <see cref="ConfigurationKeys.ReportApprovalMode"/>.</summary>
public static class ReportApprovalModes
{
    /// <summary>Someone who did not write or change the report approves it. The roadmap's default.</summary>
    public const string Supervisor = "Supervisor";

    /// <summary>An author who holds the approve permission may approve their own report, recorded as a self-approval.</summary>
    public const string SelfApproval = "SelfApproval";

    public const string Default = Supervisor;

    public static readonly IReadOnlyList<string> All = [Supervisor, SelfApproval];

    public static string FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && All.Contains(trimmed) ? trimmed : Default;
    }
}

/// <summary>Values for <see cref="ConfigurationKeys.ReportApprovalNibrsErrors"/>.</summary>
public static class ReportApprovalNibrsModes
{
    /// <summary>NIBRS errors are shown to the reviewer and recorded with the approval, but do not stop it.</summary>
    public const string Warn = "Warn";

    /// <summary>A report with NIBRS errors cannot be approved until they are fixed.</summary>
    public const string Block = "Block";

    public const string Default = Warn;

    public static readonly IReadOnlyList<string> All = [Warn, Block];

    public static string FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && All.Contains(trimmed) ? trimmed : Default;
    }
}

/// <summary>
/// The agency's review settings for one report type, read when a command runs (never cached on the record).
/// Built by the application layer from <c>AgencyConfiguration</c>.
/// </summary>
public sealed record ReportReviewPolicy(
    bool ApprovalRequired, string Mode, string NibrsMode, string AmendmentMode = ReportAmendmentModes.Default)
{
    public bool AllowsSelfApproval => Mode == ReportApprovalModes.SelfApproval;
    public bool BlocksOnNibrsErrors => NibrsMode == ReportApprovalNibrsModes.Block;

    /// <summary>A change made in an amendment sends the approved report back for approval (PR 3).</summary>
    public bool AmendmentRequiresReapproval => AmendmentMode == ReportAmendmentModes.RequiresReapproval;

    /// <summary>No approval needed; the behaviour before 1.1.</summary>
    public static ReportReviewPolicy NotRequired { get; } =
        new(false, ReportApprovalModes.Default, ReportApprovalNibrsModes.Default);

    /// <summary>The roadmap's defaults for a type that needs approval.</summary>
    public static ReportReviewPolicy Defaults { get; } =
        new(true, ReportApprovalModes.Default, ReportApprovalNibrsModes.Default);
}

/// <summary>Limits on review text.</summary>
public static class ReportReviewRules
{
    /// <summary>Longest return comment or approval note.</summary>
    public const int MaxCommentsLength = 2000;

    /// <summary>Longest reason for amending an approved report.</summary>
    public const int MaxAmendmentReasonLength = 500;
}

/// <summary>
/// What a change to an approved report needs (roadmap 1.1 PR 3, the <c>ReportAmendmentMode</c> setting). Either way
/// it is made in an amendment that records who, when and why, and every change is in the audit trail.
/// </summary>
public static class ReportAmendmentModes
{
    /// <summary>The amendment and the audit trail are the record of the change; the report stays approved.</summary>
    public const string Audited = "Audited";

    /// <summary>The first change in an amendment sends the report back for approval (<see cref="ReviewStatuses.Amended"/>).</summary>
    public const string RequiresReapproval = "RequiresReapproval";

    public const string Default = Audited;

    public static readonly IReadOnlyList<string> All = [Audited, RequiresReapproval];

    public static string FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && All.Contains(trimmed) ? trimmed : Default;
    }
}

/// <summary>
/// Values for <see cref="ConfigurationKeys.SupplementWriting"/>: who may write a supplement on an opened report (post-MVP
/// item 3). Each choice takes in the ones before it, and none reaches a report the writer cannot see or reaches past the
/// scope of a permission: it only decides who, of those who may see and write on the report, adds to it.
/// </summary>
public static class SupplementWriters
{
    /// <summary>Only those working the report's case: its primary investigator, or a holder of <c>case.supervise</c>, while the case is open.</summary>
    public const string Case = "Case";

    /// <summary>
    /// Also anyone who may edit the report (<c>incident.write</c> at a scope that covers it), and the officers named on it
    /// (reporting, assisting) who write reports (<c>incident.write</c>): the backup officer.
    /// </summary>
    public const string Involved = "Involved";

    /// <summary>Also anyone who writes reports (<c>incident.write</c>) and can see this one.</summary>
    public const string ReportWriters = "ReportWriters";

    public const string Default = Involved;

    public static readonly IReadOnlyList<string> All = [Case, Involved, ReportWriters];

    /// <summary>The stored value as the application takes it: one of <see cref="All"/>, otherwise the default.</summary>
    public static string FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && All.Contains(trimmed) ? trimmed : Default;
    }
}

/// <summary>
/// How an author's request to reopen a closed incident report ended (roadmap 1.1 PR 8). Each request is one
/// <c>IncidentReopenRequest</c> row, never removed.
/// </summary>
public static class ReopenRequestOutcomes
{
    /// <summary>Waiting for someone who may reopen reports to decide it.</summary>
    public const string Pending   = "Pending";

    /// <summary>The report was reopened: by approving the request, or by someone else reopening it in one step meanwhile.</summary>
    public const string Approved  = "Approved";

    /// <summary>Declined with a reason; the report stays closed.</summary>
    public const string Declined  = "Declined";

    /// <summary>Taken back by the person who asked, or ended because the report was voided or they reopened it themselves.</summary>
    public const string Withdrawn = "Withdrawn";

    public const int MaxLength = 20;

    /// <summary>Longest reason for asking, or for declining: the reopen reason's limit, since an approved request's reason becomes it.</summary>
    public const int MaxReasonLength = 500;

    public static string Label(string? outcome) => outcome switch
    {
        Pending   => "Waiting for a decision",
        Approved  => "Approved",
        Declined  => "Declined",
        Withdrawn => "Withdrawn",
        _         => outcome ?? string.Empty,
    };
}

/// <summary>
/// What Records did with an approved incident report in its own check after approval (post-MVP item 14,
/// <c>Documents/specs/records-review.md</c>), or what the officer answered. Each is one <c>IncidentRecordsCheck</c> row beside the
/// report, added and never changed: the report's own review state does not move.
/// </summary>
public static class RecordsCheckOutcomes
{
    /// <summary>Records looked at the report as it stood and found nothing to send back.</summary>
    public const string Checked = "Checked";

    /// <summary>Records sent the report back to its officer with a note; it stays approved.</summary>
    public const string SentBack = "SentBack";

    /// <summary>The officer answered a report sent back, which returns it to Records.</summary>
    public const string Answered = "Answered";

    public const int MaxLength = 20;

    /// <summary>Longest note: what Records asks the officer to correct, or the officer's few words back.</summary>
    public const int MaxNoteLength = 2000;

    public static string Label(string? outcome) => outcome switch
    {
        Checked  => "Checked by Records",
        SentBack => "Sent back for a correction",
        Answered => "Answered by the officer",
        _        => outcome ?? string.Empty,
    };
}

/// <summary>What the officer says of a report Records sent back (post-MVP item 14, decision 5).</summary>
public static class RecordsCheckAnswers
{
    /// <summary>The report is right as it stands; the note says why.</summary>
    public const string NothingToChange = "NothingToChange";

    /// <summary>Corrected somewhere the report's own changes do not show, such as a linked record; the note says where.</summary>
    public const string Fixed = "Fixed";

    public const int MaxLength = 20;

    public static readonly IReadOnlyList<string> All = [NothingToChange, Fixed];

    public static string Label(string? answer) => answer switch
    {
        NothingToChange => "Nothing to change",
        Fixed           => "Fixed",
        _               => answer ?? string.Empty,
    };
}
