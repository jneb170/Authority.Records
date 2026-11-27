using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Demo accounts from Identity: users carrying the per-visitor claim
/// (<see cref="DemoUserMatching.DemoVisitorClaimType"/>) and the shared demo account
/// (<see cref="DemoUserMatching.LoginEmailConfigKey"/>), matched the way
/// <see cref="DemoUserMatching.IsDemoPrincipal"/> matches a signed-in principal (#131).
/// </summary>
public sealed class DemoAccountDirectory(IServiceScopeFactory scopes, IConfiguration configuration) : IDemoAccountDirectory
{
    private readonly string _demoEmail =
        DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    public async Task<IReadOnlySet<Guid>> FindDemoAccountsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Select(id => id.ToString()).Distinct().ToList();
        if (ids.Count == 0)
            return new HashSet<Guid>();

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var visitors = await authDb.UserClaims.AsNoTracking()
            .Where(c => c.ClaimType == DemoUserMatching.DemoVisitorClaimType && ids.Contains(c.UserId))
            .Select(c => c.UserId)
            .ToListAsync(cancellationToken);

        var normalizedDemoEmail = _demoEmail.ToUpperInvariant();
        var shared = await authDb.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id)
                        && (u.NormalizedEmail == normalizedDemoEmail || u.NormalizedUserName == normalizedDemoEmail))
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        var result = new HashSet<Guid>();
        foreach (var id in visitors.Concat(shared))
            if (Guid.TryParse(id, out var guid))
                result.Add(guid);
        return result;
    }
}
