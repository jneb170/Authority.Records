using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services;

public interface IAgencyManagementService
{
    Task<List<Agency>> GetByJurisdictionAsync(Guid jurisdictionId);
    Task<Agency?> GetByIdAsync(Guid id);
    Task<Agency> CreateAsync(Guid jurisdictionId, string name, string code);
    /// <summary>Renames an agency: refused for an agency the caller does not belong to (#118), with the reason.</summary>
    Task<(bool Success, string? Error)> UpdateAsync(Guid id, string name, string code);
    Task<(bool Success, string? Error)> DeleteAsync(Guid id);
}
