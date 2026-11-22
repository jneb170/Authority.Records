namespace Modules.Records.Domain.Common;

/// <summary>
/// The request-and-approve workflow for suspending or closing a case. The investigator asks; a
/// supervisor who is not working the case approves it or returns it with a note. An agency with
/// nobody else to approve turns the second step off with
/// <see cref="ConfigurationKeys.CaseClosureApproval"/>.
/// </summary>
public static class CaseClosureRequests
{
    // ---- What is asked for ----
    public const string Suspend = "Suspend";
    public const string Close   = "Close";

    public static readonly IReadOnlyList<string> Kinds = [Suspend, Close];

    // ---- How the request ended ----
    public const string Pending   = "Pending";
    public const string Approved  = "Approved";
    public const string Returned  = "Returned";
    public const string Withdrawn = "Withdrawn";

    public static string KindLabel(string? kind) => kind switch
    {
        Suspend => "suspension",
        Close   => "closure",
        _       => kind ?? string.Empty,
    };

    public static string OutcomeLabel(string? outcome) => outcome switch
    {
        Pending   => "Waiting for approval",
        Approved  => "Approved",
        Returned  => "Returned",
        Withdrawn => "Withdrawn",
        _         => outcome ?? string.Empty,
    };
}

/// <summary>Values for <see cref="ConfigurationKeys.CaseClosureApproval"/>.</summary>
public static class CaseClosureApprovalModes
{
    /// <summary>
    /// A supervisor who is not the case's investigator approves every suspension and closure. A
    /// supervisor who is not working the case may still suspend or close it in one step: they are
    /// the approver.
    /// </summary>
    public const string Supervisor = "Supervisor";

    /// <summary>
    /// The investigator may suspend or close their own case without a second person: for an
    /// agency where the officer who works the case is also the one who would approve it.
    /// </summary>
    public const string SelfApproval = "SelfApproval";

    public const string Default = Supervisor;

    public static readonly IReadOnlyList<string> All = [Supervisor, SelfApproval];

    /// <summary>The configured mode, or the default when unset or unknown.</summary>
    public static string FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && All.Contains(trimmed) ? trimmed : Default;
    }

    public static bool AllowsSelfApproval(string? mode) => FromConfigValue(mode) == SelfApproval;
}
