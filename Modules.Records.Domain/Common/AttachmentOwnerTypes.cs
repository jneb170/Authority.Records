namespace Modules.Records.Domain.Common;

/// <summary>
/// The records an attachment can belong to (roadmap 1.8, D3), each with the prefix its attachments' references carry
/// ("INC-A3"). An attachment has one owner and is never linked to a second record: a file needed on two records is
/// attached twice.
/// </summary>
/// <remarks>
/// The first half of 1.8 (amendment A1) took files on the four reports only (<see cref="Reports"/>); PR 4c added the index
/// records (<see cref="IndexRecords"/>). 1.11 adds <c>EvidenceItem</c> when it builds the item (question 14): nothing should assume eight types.
/// </remarks>
public static class AttachmentOwnerTypes
{
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";
    public const string Case = "Case";
    public const string Name = "Name";
    public const string Location = "Location";
    public const string Property = "Property";
    public const string Vehicle = "Vehicle";

    /// <summary>Every owner type, in the order a list of them is shown.</summary>
    public static readonly IReadOnlyList<string> All = [Incident, Arrest, Citation, Case, Name, Location, Property, Vehicle];

    /// <summary>The reports: owners with a lifecycle, a review and, but for a case, a lock that a change to their files follows (D6).</summary>
    public static readonly IReadOnlyList<string> Reports = [Incident, Arrest, Citation, Case];

    /// <summary>
    /// The shared index records (D11): a file on one is seen by the agency that added it only, and is refused while another
    /// user holds the record's lock (D6).
    /// </summary>
    public static readonly IReadOnlyList<string> IndexRecords = [Name, Location, Property, Vehicle];

    /// <summary>
    /// The owners whose files a holder of <c>records.pseudonym</c> may clear (D13): an incident's and a case's, whose
    /// reports cannot change. A name's cannot be cleared (D12 b), a citation's is never withheld, and an arrest can be linked to
    /// another report after a clearance, whose older pseudonym the clearance never weighed (PR 4c).
    /// </summary>
    public static readonly IReadOnlyList<string> Clearable = [Incident, Case];

    public static bool IsKnown(string? ownerType) => ownerType is not null && All.Contains(ownerType);

    /// <summary>The prefix of a reference to an attachment of this owner type, or null for an unknown type.</summary>
    public static string? PrefixOf(string? ownerType) => ownerType switch
    {
        Incident => "INC",
        Arrest => "ARR",
        Citation => "CIT",
        Case => "CASE",
        Name => "NAME",
        Location => "LOC",
        Property => "PROP",
        Vehicle => "VEH",
        _ => null,
    };

    /// <summary>
    /// How a print, a filing and a court refer to an attachment (D4): the owner's prefix and the attachment's sequence
    /// on that owner, "INC-A3". Stable for the life of the attachment on its owner.
    /// </summary>
    public static string Reference(string ownerType, int sequence) =>
        $"{PrefixOf(ownerType) ?? throw new ArgumentException($"Unknown attachment owner type '{ownerType}'.", nameof(ownerType))}-A{sequence}";
}

/// <summary>
/// What is known about whether a stored attachment carries malicious code (roadmap 1.8, D18). Without a scanner
/// configured every file is <see cref="NotScanned"/>, and the screens say so.
/// </summary>
public static class AttachmentScanStatuses
{
    /// <summary>No scanner is configured: the file was stored without a scan.</summary>
    public const string NotScanned = "NotScanned";

    /// <summary>The scanner found nothing.</summary>
    public const string Clean = "Clean";

    /// <summary>The scanner could not answer: the file is served to no one until a rescan says it is clean.</summary>
    public const string Pending = "Pending";

    public static readonly IReadOnlyList<string> All = [NotScanned, Clean, Pending];

    public static bool IsKnown(string? status) => status is NotScanned or Clean or Pending;
}
