using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The image an agency prints at the top of its reports (1.7), one per agency. The file is in the mugshot storage
/// under a key the server chose when the image was uploaded; no client or setting can name the key, so the logo can
/// never be pointed at another agency's file. Set and removed only by the agency's administrators.
/// </summary>
public sealed class AgencyPrintLogo : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int MaxBytes = 256 * 1024;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The storage key of the current image; null once the logo has been removed.</summary>
    public string? StorageKey { get; private set; }

    /// <summary>"image/png" or "image/jpeg", from the file's first bytes.</summary>
    public string? ContentType { get; private set; }

    public long? SizeBytes { get; private set; }

    public bool HasImage => StorageKey is not null;

    private AgencyPrintLogo() { } // EF Core materialization: must not raise events.

    private AgencyPrintLogo(Guid jurisdictionId, Guid agencyId)
    {
        if (jurisdictionId == Guid.Empty) throw new ArgumentException("A logo belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty) throw new ArgumentException("A logo belongs to an agency.", nameof(agencyId));
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
    }

    public static AgencyPrintLogo For(Guid jurisdictionId, Guid agencyId) => new(jurisdictionId, agencyId);

    /// <summary>Points the logo at a newly stored image. Returns the key of the image it replaces, for deletion.</summary>
    public string? Replace(string storageKey, string contentType, long sizeBytes, Guid byUserId)
    {
        if (string.IsNullOrWhiteSpace(storageKey)) throw new ArgumentException("A stored image has a key.", nameof(storageKey));
        if (contentType is not ("image/png" or "image/jpeg")) throw new ArgumentException("A logo is a PNG or JPEG image.", nameof(contentType));
        if (sizeBytes is <= 0 or > MaxBytes) throw new ArgumentOutOfRangeException(nameof(sizeBytes));

        var previous = StorageKey;
        StorageKey = storageKey;
        ContentType = contentType;
        SizeBytes = sizeBytes;
        AddDomainEvent(new AgencyPrintLogoChangedDomainEvent(AgencyId, Removed: false, contentType, sizeBytes, byUserId));
        return previous;
    }

    /// <summary>Removes the logo. Returns the key of the image removed, for deletion; null when there was none.</summary>
    public string? Remove(Guid byUserId)
    {
        if (StorageKey is null)
            return null;

        var previous = StorageKey;
        StorageKey = null;
        ContentType = null;
        SizeBytes = null;
        AddDomainEvent(new AgencyPrintLogoChangedDomainEvent(AgencyId, Removed: true, null, null, byUserId));
        return previous;
    }
}
