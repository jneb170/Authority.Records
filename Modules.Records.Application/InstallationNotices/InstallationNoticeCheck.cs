namespace Modules.Records.Application.InstallationNotices;

public enum InstallationNoticeCheckOutcome
{
    /// <summary>The notice is for the time asked about, and was set early enough.</summary>
    Covered,

    /// <summary>No notice is set.</summary>
    NoNotice,

    /// <summary>The notice is for another time.</summary>
    OtherTime,

    /// <summary>The notice is for the time asked about, but was set too short a time before it.</summary>
    SetTooLate,
}

/// <summary>
/// Whether users were told of maintenance at a time, early enough (roadmap 1.6, D32): what the release gate asks through the
/// <c>check-notice</c> command.
/// </summary>
public static class InstallationNoticeCheck
{
    /// <summary>
    /// Compares the notice with <paramref name="atUtc"/>, the time the release window begins. The notice holds one time, the one
    /// users read, so it covers that time and no other, to the minute it is shown to. It was set early enough when
    /// <paramref name="lead"/> or more lies between when it was last changed and that time.
    /// </summary>
    public static InstallationNoticeCheckOutcome Evaluate(InstallationNoticeDto? notice, DateTime atUtc, TimeSpan lead)
    {
        if (notice is null) return InstallationNoticeCheckOutcome.NoNotice;
        if (Minute(notice.AtUtc) != Minute(atUtc)) return InstallationNoticeCheckOutcome.OtherTime;
        return notice.AtUtc - notice.SetAtUtc >= lead
            ? InstallationNoticeCheckOutcome.Covered
            : InstallationNoticeCheckOutcome.SetTooLate;
    }

    private static long Minute(DateTime utc) => utc.Ticks / TimeSpan.TicksPerMinute;
}
