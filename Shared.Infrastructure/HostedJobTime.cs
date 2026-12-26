using Microsoft.Extensions.Logging;

namespace Shared.Infrastructure;

/// <summary>
/// The range a background job's times from host settings have to be in. A time <see cref="Task.Delay(TimeSpan)"/> refuses
/// (below zero, or past about 49 days) ends the job until the next restart while the host stays up, and a zero interval has it
/// run without a break. So a time outside its range is logged and the job's own default is used instead: these jobs are
/// upkeep, and a mistake in their settings does not keep the host from starting.
/// </summary>
internal static class HostedJobTime
{
    /// <summary>The longest wait before a first pass. Zero is the shortest.</summary>
    public static readonly TimeSpan LongestInitialDelay = TimeSpan.FromDays(7);

    /// <summary>The shortest time between passes: less would have the job run all but without a break.</summary>
    public static readonly TimeSpan ShortestInterval = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan LongestInterval = TimeSpan.FromDays(7);

    public static TimeSpan InitialDelay(TimeSpan value, TimeSpan fallback, string setting, ILogger logger) =>
        Within(value, TimeSpan.Zero, LongestInitialDelay, fallback, setting, logger);

    public static TimeSpan Interval(TimeSpan value, TimeSpan fallback, string setting, ILogger logger) =>
        Within(value, ShortestInterval, LongestInterval, fallback, setting, logger);

    private static TimeSpan Within(TimeSpan value, TimeSpan shortest, TimeSpan longest, TimeSpan fallback, string setting, ILogger logger)
    {
        if (value >= shortest && value <= longest)
            return value;

        logger.LogError(
            "{Setting} is {Value}, which is not from {Shortest} to {Longest} (days.hours:minutes:seconds). {Fallback} is used instead.",
            setting, value, shortest, longest, fallback);
        return fallback;
    }
}
