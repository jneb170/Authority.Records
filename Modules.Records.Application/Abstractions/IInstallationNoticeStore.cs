using Modules.Records.Application.InstallationNotices;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The installation's one maintenance notice (roadmap 1.6, D32), kept with the accounts because no agency owns it.
/// Implemented in <c>Shared.Infrastructure</c> over <c>AuthDbContext</c>.
/// </summary>
public interface IInstallationNoticeStore
{
    /// <summary>The notice as it was last set, its time passed or not; null when none is set.</summary>
    Task<InstallationNoticeDto?> FindAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the notice in place of the one whose version is <paramref name="expectedVersion"/> (null: of none), and says it was
    /// set at <paramref name="nowUtc"/>. The same message and time again change nothing, when it was set included. Throws
    /// <see cref="Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException"/> when another notice, or none, is there.
    /// </summary>
    Task<InstallationNoticeDto> SetAsync(
        string message, DateTime atUtc, Guid setByUserId, DateTime nowUtc, Guid? expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>Takes the notice away; throws as <see cref="SetAsync"/> does when it is not the one that was read.</summary>
    Task ClearAsync(Guid expectedVersion, CancellationToken cancellationToken = default);
}
