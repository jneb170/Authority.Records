using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>Creates warrants (roadmap 1.16). The constructor checks every rule of the warrant's facts.</summary>
public sealed class WarrantFactory
{
    public Warrant Create(Guid jurisdictionId, Guid agencyId, WarrantDetails details, DateOnly agencyToday, Guid createdByUserId)
        => new(jurisdictionId, agencyId, details, agencyToday, createdByUserId);
}
