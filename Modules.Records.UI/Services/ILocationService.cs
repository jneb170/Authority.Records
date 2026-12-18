using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

/// <summary>
/// A location as the Texas citation PDF's model builder reads it (<c>CitationTexasPrintModelBuilder</c>). The rest of the
/// service went with the classic location and arrest pages that called it (classic retirement A4 and B11).
/// </summary>
public interface ILocationService
{
    Task<LocationDto?> GetByIdAsync(Guid id);
}
