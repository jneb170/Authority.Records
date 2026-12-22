using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>Creates field contacts (roadmap 1.17). The constructor checks every rule a draft must meet.</summary>
public sealed class FieldContactFactory
{
    public FieldContact Create(Guid jurisdictionId, Guid agencyId, FieldContactDetails details, Guid createdByUserId)
        => new(jurisdictionId, agencyId, details, createdByUserId);
}
