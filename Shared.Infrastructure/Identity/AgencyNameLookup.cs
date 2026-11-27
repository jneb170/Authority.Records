using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>Agency names from the identity store, where the agencies live, on an accounts context of its own (see <see cref="AccountsContextLease"/>).</summary>
public sealed class AgencyNameLookup(IServiceScopeFactory scopes) : IAgencyNameLookup
{
    public async Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => (string?)a.Name)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
