using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;
using AgencyEntity = Shared.Infrastructure.Identity.Agency;
using JurisdictionEntity = Shared.Infrastructure.Identity.Jurisdiction;

namespace Modules.Records.UI.Services;

/// <summary>
/// Jurisdictions, for Super administrators. Each call works on an accounts context of its own
/// (<see cref="AccountsContextLease"/>), never the circuit's (roadmap 1.6D).
/// </summary>
public sealed class JurisdictionManagementService(IServiceScopeFactory scopes) : IJurisdictionManagementService
{
    public async Task<List<JurisdictionEntity>> GetAllAsync()
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        return await accounts.Context.Jurisdictions.AsNoTracking().OrderBy(j => j.Name).ToListAsync();
    }

    public async Task<JurisdictionEntity?> GetByIdAsync(Guid id)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        return await accounts.Context.Jurisdictions.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id);
    }

    public async Task<JurisdictionEntity> CreateAsync(string name, string state, string code)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var authDb = accounts.Context;
        var jurisdiction = JurisdictionEntity.Create(name, state, code);
        authDb.Jurisdictions.Add(jurisdiction);
        await authDb.SaveChangesAsync();
        return jurisdiction;
    }

    public async Task<(bool Success, string? Error)> UpdateAsync(Guid id, string name, string state, string code)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var authDb = accounts.Context;
        var jurisdiction = await authDb.Jurisdictions.FindAsync(id);
        if (jurisdiction is null) return (false, "Jurisdiction not found.");
        jurisdiction.Update(name, state, code);
        await authDb.SaveChangesAsync();
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> DeleteAsync(Guid id)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var authDb = accounts.Context;
        var hasAgencies = await authDb.Agencies.AnyAsync(a => a.JurisdictionId == id);
        if (hasAgencies)
            return (false, "Cannot delete a jurisdiction that has agencies assigned.");

        var hasUsers = await authDb.Users.AnyAsync(u => u.JurisdictionId == id);
        if (hasUsers)
            return (false, "Cannot delete a jurisdiction that has users assigned.");

        var jurisdiction = await authDb.Jurisdictions.FindAsync(id);
        if (jurisdiction is null) return (false, "Jurisdiction not found.");

        authDb.Jurisdictions.Remove(jurisdiction);
        await authDb.SaveChangesAsync();
        return (true, null);
    }
}
