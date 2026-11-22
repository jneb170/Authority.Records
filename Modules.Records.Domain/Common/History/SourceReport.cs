namespace Modules.Records.Domain.Common.History;

/// <summary>The report a dated value came from, such as the arrest at which a new address was given.</summary>
public sealed record SourceReport
{
    public string OwnerType { get; }
    public Guid OwnerId { get; }

    public SourceReport(string ownerType, Guid ownerId)
    {
        if (!InvolvementOwnerTypes.IsSupported(ownerType))
            throw new ArgumentException($"Unsupported source report type '{ownerType}'.", nameof(ownerType));
        if (ownerId == Guid.Empty)
            throw new ArgumentException("Source report id is required.", nameof(ownerId));

        OwnerType = ownerType;
        OwnerId = ownerId;
    }
}
