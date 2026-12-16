namespace Modules.Records.Domain.Common;

/// <summary>
/// The records an attachment can belong to (roadmap 1.8, D3), each with the prefix its attachments' references carry
/// ("INC-A3"). An attachment has one owner and is never linked to a second record: a file needed on two records is
/// attached twice.
/// </summary>
/// <remarks>
/// The first half of 1.8 (amendment A1) takes files on the four reports only (<see cref="Reports"/>); the index types
/// are named here because the table and the references already hold them, and PR 4c's owner check adds them.
/// 1.11 adds <c>EvidenceItem</c> when it builds the item (question 14): nothing should assume eight types.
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

    /// <summary>The owners the first half of 1.8 accepts files on (A1). The index records follow with PR 4c.</summary>
    public static readonly IReadOnlyList<string> Reports = [Incident, Arrest, Citation, Case];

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
