using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary><see cref="IRecordsCustodians"/> over the agency's directory, which leaves the public demo's accounts out.</summary>
public sealed class RecordsCustodians(IUserDirectory users) : IRecordsCustodians
{
    public async Task<int> CountAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken = default) =>
        jurisdictionId == Guid.Empty || agencyId == Guid.Empty
            ? 0
            : (await users.GetAgencyUsersAsync(agencyId, cancellationToken))
                .Count(u => u.IsActive && u.JurisdictionId == jurisdictionId && u.Roles.Contains(RoleNames.CustodianOfRecords));
}
