using System.Security.Cryptography;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The PDF of an issued release copy, stored exactly as it left the agency and never changed (roadmap 1.19, D21):
/// downloading the copy later returns these bytes, whatever the record or the settings say since. Not an aggregate, so
/// the jurisdiction and agency query filters are added by hand.
/// </summary>
public sealed class ReleaseCopyFile : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CopyId { get; private set; }

    public byte[] Content { get; private set; } = [];

    /// <summary>The SHA-256 of <see cref="Content"/>, hex, as the copy and its output row record it.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public int Length { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private ReleaseCopyFile() { } // EF Core materialization

    /// <summary>The file of <paramref name="copy"/>, written once when it is issued.</summary>
    public static ReleaseCopyFile For(ReleaseCopy copy, byte[] content, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
            throw new ArgumentException("A release copy's file is not empty.", nameof(content));
        return new ReleaseCopyFile
        {
            Id = Guid.NewGuid(),
            JurisdictionId = copy.JurisdictionId,
            AgencyId = copy.AgencyId,
            CopyId = copy.Id,
            Content = content.ToArray(),
            Sha256 = HashOf(content),
            Length = content.Length,
            CreatedAtUtc = nowUtc,
        };
    }

    public static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content));
}
