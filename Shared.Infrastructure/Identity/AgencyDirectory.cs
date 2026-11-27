using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>The agencies in the identity store (roadmap 1.26).</summary>
public sealed class AgencyDirectory(AuthDbContext authDb) : IAgencyDirectory
{
    public Task<AgencyListing?> FindAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        authDb.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => new AgencyListing(a.Id, a.JurisdictionId, a.Name, a.Code, a.IsActive))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
        authDb.Jurisdictions.AsNoTracking()
            .Where(j => j.Id == jurisdictionId)
            .Select(j => (string?)j.State)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default)
    {
        // Compared here, not in SQL, so every database ignores case alike; a jurisdiction has a handful of agencies.
        var wanted = code.Trim();
        var codes = await authDb.Agencies.AsNoTracking()
            .Where(a => a.JurisdictionId == jurisdictionId)
            .Select(a => a.Code)
            .ToListAsync(cancellationToken);
        return codes.Any(c => string.Equals((c ?? string.Empty).Trim(), wanted, StringComparison.OrdinalIgnoreCase));
    }

    public async Task CreateAsync(
        Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default)
    {
        var agency = authDb.Agencies.Add(Agency.CreateWithId(agencyId, jurisdictionId, name, code));
        var membership = memberUserId is null ? null : authDb.UserAgencies.Add(ApplicationUserAgency.Create(memberUserId, agencyId));
        try
        {
            await authDb.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // The context lives as long as the circuit: forget the failed rows, or the next save would try them again.
            agency.State = EntityState.Detached;
            if (membership is not null)
                membership.State = EntityState.Detached;
            throw new Modules.Records.Domain.Common.Exceptions.DomainException("agency.setup.failed",
                "The agency could not be created. Nothing was set up; try again.", ex);
        }
    }
}
