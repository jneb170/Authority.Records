using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>Creates protection orders (roadmap 1.18). The constructor checks every rule of the order's facts.</summary>
public sealed class ProtectionOrderFactory
{
    public ProtectionOrder Create(
        Guid jurisdictionId,
        Guid agencyId,
        ProtectionOrderDetails details,
        ProtectionOrderExpiry expiry,
        DateOnly agencyToday,
        Guid createdByUserId)
        => new(jurisdictionId, agencyId, details, expiry, agencyToday, createdByUserId);
}
