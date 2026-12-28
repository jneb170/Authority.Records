using System.Security.Cryptography;
using System.Text;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The PDF of one print of an arrest's affidavit, kept when it is made (post-MVP item 12, PR 2): a second rendering would be another
/// PDF, and what is kept of a sworn affidavit is the paper that was signed. A print marked "DRAFT" (no statement, or no affiant) keeps
/// no file. When one print is marked as signed, the files of the others are deleted and their output log rows stay. Never changed.
/// Not an aggregate, so the jurisdiction and agency query filters are added by hand.
/// </summary>
public sealed class ArrestAffidavitFile : IMultiTenant, IAgencyOwned
{
    public const int MaxOutputNumberLength = 40;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid AffidavitId { get; private set; }
    public Guid ArrestId { get; private set; }

    /// <summary>The print's row in the output log, and its number as every page of the print shows it.</summary>
    public Guid OutputId { get; private set; }

    public string OutputNumber { get; private set; } = string.Empty;

    public byte[] Content { get; private set; } = [];

    /// <summary>The SHA-256 of <see cref="Content"/>, hex.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public int Length { get; private set; }

    /// <summary>
    /// A fingerprint of the statement and the filled parts as this print shows them (<see cref="FingerprintOf"/>): marking the
    /// affidavit as sworn is refused when they no longer give it.
    /// </summary>
    public string Fingerprint { get; private set; } = string.Empty;

    /// <summary>
    /// The incident whose number, and whose offense's date and place, this print gives: a reader who may not open it does not open the
    /// print, whatever incident the arrest has today. Null where the arrest had none.
    /// </summary>
    public Guid? IncidentId { get; private set; }

    /// <summary>
    /// Fingerprints of the two parts that can hold the name or a detail of a protected victim: the accused's name with the statement, and
    /// the places. While they are those of a print of today, everybody who may print it may open this one; otherwise it can hold what has
    /// been replaced or left out since, and only a reader who may see those names opens it.
    /// </summary>
    public string StatementFingerprint { get; private set; } = string.Empty;

    /// <inheritdoc cref="StatementFingerprint"/>
    public string PlacesFingerprint { get; private set; } = string.Empty;

    /// <summary>One of <see cref="AffidavitForms"/>: the closing words this print has.</summary>
    public string Form { get; private set; } = AffidavitForms.Oath;

    /// <summary>The affiant this print names, to compare with whoever gave the oath.</summary>
    public Guid? AffiantUserId { get; private set; }

    public string AffiantName { get; private set; } = string.Empty;
    public string? AffiantBadge { get; private set; }

    public Guid PrintedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private ArrestAffidavitFile() { } // EF Core materialization

    /// <summary>The file of a print of <paramref name="affidavit"/>, written once when it is made.</summary>
    public static ArrestAffidavitFile For(
        ArrestAffidavit affidavit, Guid outputId, string outputNumber, byte[] content, AffidavitFingerprints fingerprints, string form, Guid? incidentId,
        Guid? affiantUserId, string affiantName, string? affiantBadge, Guid printedByUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(affidavit);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
            throw new ArgumentException("An affidavit's file is not empty.", nameof(content));
        if (!AffidavitForms.IsKnown(form))
            throw new ArgumentException("An affidavit is printed with the oath or the declaration.", nameof(form));
        if (string.IsNullOrWhiteSpace(affiantName))
            throw new ArgumentException("A print with no affiant is a draft, which keeps no file.", nameof(affiantName));
        return new ArrestAffidavitFile
        {
            Id = Guid.NewGuid(),
            JurisdictionId = affidavit.JurisdictionId,
            AgencyId = affidavit.AgencyId,
            AffidavitId = affidavit.Id,
            ArrestId = affidavit.ArrestId,
            OutputId = outputId,
            OutputNumber = outputNumber,
            Content = content.ToArray(),
            Sha256 = HashOf(content),
            Length = content.Length,
            Fingerprint = fingerprints.Whole,
            StatementFingerprint = fingerprints.Statement,
            PlacesFingerprint = fingerprints.Places,
            IncidentId = incidentId,
            Form = form,
            AffiantUserId = affiantUserId,
            AffiantName = affiantName.Trim(),
            AffiantBadge = string.IsNullOrWhiteSpace(affiantBadge) ? null : affiantBadge.Trim(),
            PrintedByUserId = printedByUserId,
            CreatedAtUtc = nowUtc,
        };
    }

    public static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    /// <summary>
    /// The fingerprint of what an affidavit says: its form, then every part in order, each with its length in front so that no two
    /// lists of parts read alike. The caller gives the same parts, in the same order, for a print and for the check before swearing.
    /// </summary>
    public static string FingerprintOf(string form, IEnumerable<string?> parts)
    {
        var text = new StringBuilder(form);
        foreach (var part in parts)
            text.Append('\u001f').Append(part?.Length ?? -1).Append(':').Append(part);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}

/// <summary>What a print's words were (<see cref="ArrestAffidavitFile.FingerprintOf"/>): all of them, and the two parts that can hold a protected name.</summary>
public sealed record AffidavitFingerprints(string Whole, string Statement, string Places);
