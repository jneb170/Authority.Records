using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>
/// Starts a month's NIBRS submission (roadmap 1.15, D1, D18): created <see cref="NibrsSubmissionStatus.Preparing"/>, for the
/// worker to build. The caller gives the agency's next sequence, the format from its state profile (D7), its ORI and
/// cargo theft setting now (D8), its local date, and what the clerk added (D3 (f)), which the submission keeps so a run
/// after a crash builds the same items.
/// </summary>
public sealed class NibrsSubmissionFactory
{
    public NibrsSubmission Prepare(
        Guid jurisdictionId,
        Guid agencyId,
        int reportingYear,
        int reportingMonth,
        int sequence,
        NibrsSubmissionFormat format,
        string? ori,
        bool reportsCargoTheft,
        bool zeroReportRequested,
        DateOnly agencyToday,
        Guid userId,
        IReadOnlyCollection<NibrsReportSource>? include = null,
        Guid? includeRejectedFrom = null)
    {
        if (jurisdictionId == Guid.Empty) throw new ArgumentException("A submission belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty) throw new ArgumentException("A submission belongs to an agency.", nameof(agencyId));
        if (userId == Guid.Empty) throw new ArgumentException("A submission is prepared by a user.", nameof(userId));
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        if (!Enum.IsDefined(format))
            throw new ArgumentOutOfRangeException(nameof(format), format, "No writer is built for this format.");
        if (!NibrsSettings.IsValidOri(ori))
        {
            throw new DomainException("nibrs.submission.ori-required",
                "Set the agency's nine-character ORI before preparing a NIBRS submission (FBI error 101).");
        }
        if (reportingMonth is < 1 or > 12 || reportingYear < NibrsSubmission.FirstReportingYear || reportingYear > DateOnly.MaxValue.Year)
        {
            throw new DomainException("nibrs.submission.month-out-of-range",
                $"The month to report is a month from January {NibrsSubmission.FirstReportingYear} on.");
        }
        if (new DateOnly(reportingYear, reportingMonth, 1) > agencyToday)
            throw new DomainException("nibrs.submission.future-month", "The month to report can't be after the current month.");

        return new NibrsSubmission(
            jurisdictionId, agencyId, reportingYear, reportingMonth, sequence, format, NibrsSettings.NormalizeOri(ori)!,
            reportsCargoTheft, zeroReportRequested, userId, include, includeRejectedFrom);
    }
}
