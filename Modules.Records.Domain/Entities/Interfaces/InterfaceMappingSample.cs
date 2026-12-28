using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// A sample file an administrator uploaded to map a connection's message type against (roadmap 1G.0, D32, "Mapping and
/// crosswalks"): a real export of the other system, so content, kept encrypted by the field protector and bound to this row
/// (<see cref="ProtectionContext"/>). One per connection and message type: a new upload replaces it. Deleted when a mapping
/// of its message type goes live on its connection, or <see cref="KeptDays"/> after it was uploaded, whichever is first.
/// </summary>
/// <remarks>
/// A log in the court-order catalog (<c>InterfaceMappingSamples</c>, class <c>Log</c>): it names no record of ours, and its
/// own rules clear it. Its size and item count are kept on the row; nothing of what it holds is, but its content.
/// </remarks>
public sealed class InterfaceMappingSample : IMultiTenant, IAgencyOwned
{
    /// <summary>How long a sample is kept at most (D32): it is set-up material, not a record.</summary>
    public const int KeptDays = 30;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public string MessageTypeKey { get; private set; } = string.Empty;
    public int MessageTypeVersion { get; private set; }

    /// <summary>The file, encrypted by the field protector. Never logged, never returned whole.</summary>
    public byte[] Protected { get; private set; } = [];

    public int SizeBytes { get; private set; }
    public int ItemCount { get; private set; }
    public Guid UploadedByUserId { get; private set; }
    public DateTime UploadedUtc { get; private set; }

    /// <summary>When it is deleted if no mapping went live first.</summary>
    public DateTime ExpiresUtc { get; private set; }

    private InterfaceMappingSample() { } // EF Core materialization.

    /// <summary>The associated data its encryption is bound to, so it opens on its own row only.</summary>
    public static string ProtectionContext(Guid sampleId) => $"InterfaceMappingSamples:{sampleId:N}";

    /// <summary>A new sample with id <paramref name="id"/>, whose content <paramref name="protectedContent"/> was protected under <see cref="ProtectionContext"/>.</summary>
    public static InterfaceMappingSample Create(
        Guid id, Guid jurisdictionId, Guid agencyId, Guid connectionId, string messageTypeKey, int messageTypeVersion,
        byte[] protectedContent, int sizeBytes, int itemCount, Guid byUserId, DateTime atUtc)
    {
        if (id == Guid.Empty || jurisdictionId == Guid.Empty || agencyId == Guid.Empty || connectionId == Guid.Empty)
            throw new ArgumentException("A sample belongs to a connection of an agency.");
        if (protectedContent is not { Length: > 0 } || sizeBytes < 1 || itemCount < 0)
            throw new ArgumentException("A sample holds a file.");
        return new InterfaceMappingSample
        {
            Id = id,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            ConnectionId = connectionId,
            MessageTypeKey = messageTypeKey,
            MessageTypeVersion = messageTypeVersion,
            Protected = protectedContent,
            SizeBytes = sizeBytes,
            ItemCount = itemCount,
            UploadedByUserId = byUserId,
            UploadedUtc = atUtc,
            ExpiresUtc = atUtc.AddDays(KeptDays),
        };
    }
}
