namespace Modules.Records.Domain.Common;

/// <summary>
/// Converts a stored <see cref="ConfigurationKeys.LockTimeoutSeconds"/> value into a
/// <see cref="TimeSpan"/>, applying the system default when the value is missing,
/// non-numeric, or non-positive. Shared by the lock-acquisition handlers and the
/// background lock-cleanup sweep so both interpret the setting identically.
/// </summary>
public static class LockTimeout
{
    public static TimeSpan FromConfigValue(string? value) =>
        int.TryParse(value, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.FromSeconds(ConfigurationKeys.DefaultLockTimeoutSeconds);

    /// <summary>
    /// The one expiry rule: a lock taken at <paramref name="lockedAtUtc"/> is held until
    /// <paramref name="timeout"/> has passed, and is free from that moment on, whether or not the
    /// cleanup sweep has cleared it yet (#127).
    /// </summary>
    public static bool IsActive(DateTime? lockedAtUtc, TimeSpan timeout, DateTime nowUtc) =>
        lockedAtUtc.HasValue && lockedAtUtc.Value.Add(timeout) > nowUtc;
}
