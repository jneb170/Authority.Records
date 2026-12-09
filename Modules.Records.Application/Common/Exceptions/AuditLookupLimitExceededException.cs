namespace Modules.Records.Application.Common.Exceptions;

/// <summary>
/// An identifier lookup in the audit log past the agency's hourly limit for each user (roadmap 1.4 PR 6b2,
/// <c>AuditIdentifierLookupsPerHour</c>), or with the lookup switched off (a limit of 0). The message is for the user, and
/// names no identifier. <c>/api/v1</c> answers it 429 <c>audit-lookup-limit</c>; the Logs page shows the message.
/// </summary>
public sealed class AuditLookupLimitExceededException : Exception
{
    public AuditLookupLimitExceededException(int limit, TimeSpan? retryAfter)
        : base(Describe(limit, retryAfter))
    {
        Limit = limit;
        RetryAfter = retryAfter;
    }

    /// <summary>The agency's limit: how many different identifiers each user may look up in an hour.</summary>
    public int Limit { get; }

    /// <summary>How long until the user may look up another identifier; null when the lookup is off.</summary>
    public TimeSpan? RetryAfter { get; }

    private static string Describe(int limit, TimeSpan? retryAfter)
    {
        if (limit <= 0)
            return "The identifier lookup is switched off for this agency (its audit settings).";
        var minutes = Math.Max(1, (int)Math.Ceiling((retryAfter ?? TimeSpan.Zero).TotalMinutes));
        return $"You have looked up {limit} different identifier{(limit == 1 ? "" : "s")} in the last hour, the agency's limit. "
               + $"Try another in {minutes} minute{(minutes == 1 ? "" : "s")}; the ones already looked up can be searched again.";
    }
}
