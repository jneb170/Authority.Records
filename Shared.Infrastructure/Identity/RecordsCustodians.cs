using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary><see cref="IRecordsCustodians"/> over the agency's directory, which leaves the public demo's accounts out.</summary>
public sealed class RecordsCustodians(IUserDirectory users) : IRecordsCustodians
{
    public async Task<int> CountAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken = default) =>
        (await IdsAsync(jurisdictionId, agencyId, cancellationToken)).Count;

    public async Task<IReadOnlyCollection<Guid>> IdsAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken = default) =>
        jurisdictionId == Guid.Empty || agencyId == Guid.Empty
            ? []
            : (await users.GetAgencyUsersAsync(agencyId, cancellationToken))
                .Where(u => u.IsActive && u.JurisdictionId == jurisdictionId && u.Roles.Contains(RoleNames.CustodianOfRecords))
                .Select(u => u.UserId).ToList();
}
