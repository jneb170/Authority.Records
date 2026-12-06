using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Reports;

/// <summary>
/// A report whose period, filters or result are larger than the fixed limits allow (roadmap 1.21, D34): more cells than
/// <see cref="ReportLimits.MaxCells"/>, more rows than <see cref="ReportLimits.MaxRowsRead"/>, or reads that ran past the
/// timeout. Refused, never cut short: answered as <c>report-too-large</c> (422).
/// </summary>
public sealed class ReportTooLargeException(string message) : InvalidOperationException(message)
{
    public const string ErrorCode = "report-too-large";

    public string Code => ErrorCode;
}

/// <summary>
/// A report, or a part of one the reader asked for (an area breakdown, officer rows, the juvenile split), that needs a
/// permission the reader does not hold (D11, D16, D17): answered as <c>report-needs-permission</c> (403), naming it.
/// </summary>
public sealed class ReportNeedsPermissionException(string permission, bool agencyWide = false)
    : UnauthorizedAccessException(agencyWide
        ? $"This report needs {permission} for the whole agency; you hold it for some records only."
        : $"This report needs {permission}.")
{
    public const string ErrorCode = "report-needs-permission";

    public string Code => ErrorCode;

    /// <summary>The permission the reader lacks, or holds narrower than the agency-wide scope the output needs (roadmap 1.3, PR 5).</summary>
    public string Permission { get; } = permission;
}

/// <summary>How a report refuses a reader a permission it needs.</summary>
internal static class ReportRefusal
{
    /// <summary>
    /// A switched-off module is the agency's choice, and says so (<see cref="ModuleSwitchedOffException"/>); otherwise the
    /// refusal names the permission the reader lacks, or, when <paramref name="heldNarrower"/>, says they hold it for some
    /// records only and the report needs it agency-wide (roadmap 1.3, PR 5).
    /// </summary>
    public static UnauthorizedAccessException Needs(IAgencyModules modules, Guid agencyId, string permission, bool heldNarrower = false) =>
        PermissionRefusal.For(modules, agencyId, permission) is ModuleSwitchedOffException off
            ? off
            : new ReportNeedsPermissionException(permission, agencyWide: heldNarrower);
}
