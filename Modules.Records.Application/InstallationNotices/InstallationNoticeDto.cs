namespace Modules.Records.Application.InstallationNotices;

/// <summary>The installation's notice as Super, who sets it, sees it. Everyone else is shown its message and time only.</summary>
/// <param name="Message">The text every signed-in user is shown.</param>
/// <param name="AtUtc">When the maintenance begins; the notice shows until then.</param>
/// <param name="SetAtUtc">When this message and time were set: how long ahead users were told is counted from here.</param>
/// <param name="SetBy">Who set it, by name; null when the account is gone.</param>
/// <param name="Version">Sent back with a change, so nobody writes over a notice they have not seen.</param>
public sealed record InstallationNoticeDto(string Message, DateTime AtUtc, DateTime SetAtUtc, string? SetBy, Guid Version);
