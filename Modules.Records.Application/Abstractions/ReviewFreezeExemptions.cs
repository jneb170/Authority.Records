namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The saves allowed to change an incident's children, or an arrest and what it keeps beside it (1.1 PR 7), while the
/// report waits for review (roadmap 1.1, "The freeze and contributor tracking" in
/// <c>Documents/specs/1.1-report-approval.md</c>). Each changes which master record a report points to, or only its
/// version, not what the report says, and is audited by its own events. They are neither refused nor counted as a change by the user.
/// </summary>
public static class ReviewFreezeExemptions
{
    /// <summary>A name merge, unmerge or relink moving report links to another name record.</summary>
    public const string NameMerge = "NameMerge";

    /// <summary>
    /// A victim pseudonym's withdrawal moving the versions of the report and its narratives (roadmap 1.27 PR 3): what they
    /// say is unchanged, but a form loaded while the pseudonym was in force is then refused as stale.
    /// </summary>
    public const string PseudonymWithdrawal = "PseudonymWithdrawal";

    /// <summary>
    /// An attachment cleared of protected names, or its clearance withdrawn (roadmap 1.8, D13): what the report holds is
    /// unchanged, only who may see the file, so a holder of <c>records.pseudonym</c> may do it while the report waits for
    /// review or after it is approved, and does not become a contributor to it.
    /// </summary>
    public const string AttachmentClearing = "AttachmentClearing";

    public static readonly IReadOnlyList<string> All = [NameMerge, PseudonymWithdrawal, AttachmentClearing];
}
