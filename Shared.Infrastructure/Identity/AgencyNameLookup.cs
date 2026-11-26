using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>Agency names from the identity store, where the agencies live.</summary>
public sealed class AgencyNameLookup(AuthDbContext authDb) : IAgencyNameLookup
{
    public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        authDb.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => (string?)a.Name)
            .FirstOrDefaultAsync(cancellationToken);
}
