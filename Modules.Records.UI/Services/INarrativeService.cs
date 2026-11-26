using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public interface INarrativeService
{
    Task<IReadOnlyList<NarrativeDto>> GetByOwnerAsync(string ownerType, Guid ownerId);
    Task<NarrativeDto?> GetByIdAsync(Guid id);
    /// <param name="asSupplement">A supplement to an opened incident, written from the case page (issue #123).</param>
    Task<long> CreateAsync(string ownerType, Guid ownerId, string title, string content, bool asSupplement = false);
    Task UpdateContentAsync(Guid id, string title, string content, Guid? expectedVersion = null);
    Task AcquireLockAsync(Guid id);
    Task RenewLockAsync(Guid id);
    Task ReleaseLockAsync(Guid id);
    Task SoftDeleteAsync(Guid id);
    Task RestoreAsync(Guid id);
}
