using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The agencies in the identity store (roadmap 1.26), each call on an accounts context of its own (see
/// <see cref="AccountsContextLease"/>), never the circuit's: the setup page and the layout read agencies at once.
/// </summary>
public sealed class AgencyDirectory(IServiceScopeFactory scopes) : IAgencyDirectory
{
    public async Task<AgencyListing?> FindAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => new AgencyListing(a.Id, a.JurisdictionId, a.Name, a.Code, a.IsActive))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AgencyListing>> ListActiveAsync(Guid jurisdictionId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var agencies = await lease.Context.Agencies.AsNoTracking()
            .Where(a => a.JurisdictionId == jurisdictionId && a.IsActive)
            .Select(a => new AgencyListing(a.Id, a.JurisdictionId, a.Name, a.Code, a.IsActive))
            .ToListAsync(cancellationToken);
        // Ordered here, not in SQL, so every database gives the same order.
        return [.. agencies.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id)];
    }

    public async Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.Jurisdictions.AsNoTracking()
            .Where(j => j.Id == jurisdictionId)
            .Select(j => (string?)j.State)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default)
    {
        // Compared here, not in SQL, so every database ignores case alike; a jurisdiction has a handful of agencies.
        var wanted = code.Trim();
        await using var lease = AccountsContextLease.Create(scopes);
        var codes = await lease.Context.Agencies.AsNoTracking()
            .Where(a => a.JurisdictionId == jurisdictionId)
            .Select(a => a.Code)
            .ToListAsync(cancellationToken);
        return codes.Any(c => string.Equals((c ?? string.Empty).Trim(), wanted, StringComparison.OrdinalIgnoreCase));
    }

    public async Task CreateAsync(
        Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default)
    {
        // The agency and the creator's membership are saved together, on the call's own context: a failed save leaves
        // nothing behind for a later call, since the context goes with the lease.
        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        authDb.Agencies.Add(Agency.CreateWithId(agencyId, jurisdictionId, name, code));
        if (memberUserId is not null)
            authDb.UserAgencies.Add(ApplicationUserAgency.Create(memberUserId, agencyId));
        try
        {
            await authDb.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new Modules.Records.Domain.Common.Exceptions.DomainException("agency.setup.failed",
                "The agency could not be created. Nothing was set up; try again.", ex);
        }
    }
}
