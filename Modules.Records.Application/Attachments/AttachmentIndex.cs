using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// One file of a record's attachment index (roadmap 1.8, D25): what the incident, arrest and case prints list of it. The filing
/// packet's index is its own (<c>FilingPacketFiles</c>, D26). Never the file itself. A file withheld from the reader (D12) carries its reference,
/// type and the time it was added only, as the list shows it.
/// </summary>
/// <param name="Reference">"INC-A3", "CASE-A1": the owner's prefix keeps a case's files apart from its incident's.</param>
/// <param name="TypeLabel">The agency's label for its type, or "No type".</param>
/// <param name="Title">As typed; null when withheld.</param>
/// <param name="Kind">What the file is, from its bytes ("JPEG image", "PDF"); null when withheld.</param>
/// <param name="AddedBy">Who added it, by name; null when withheld.</param>
internal sealed record AttachmentIndexRow(
    Guid Id,
    string OwnerType,
    Guid OwnerId,
    string Reference,
    string TypeLabel,
    string? Title,
    string? Kind,
    long? SizeBytes,
    string? Sha256,
    string? AddedBy,
    DateTime AddedAtUtc,
    bool Withheld);

/// <summary>
/// A record's files as an index (roadmap 1.8, D25, D28): read through the list the record's own screen reads
/// (<see cref="GetAttachmentsByOwnerQuery"/>), so its owner check, agency, removal and pseudonym rules apply unchanged: a record
/// the reader may not see is "not found", another agency's files are never listed, removed ones are left out, and a file that
/// may name a protected victim is listed as withheld to a reader without <c>records.pseudonym</c> over its incidents
/// (<see cref="AttachmentWithholding"/>), never left out. A holder shown such a file has each pseudonym in force named on the
/// row of the request that reads it (a print's), as on the screen.
/// </summary>
/// <remarks>
/// It is not the only list of a record's files: 3.3's executor (D27) reads the table, removed files included.
/// </remarks>
internal static class AttachmentIndex
{
    /// <summary>What an index says in place of a withheld file's title (D12, as the screen says it).</summary>
    public const string WithheldTitle = "Withheld: may name a protected victim";

    /// <summary>A file with no type (the agency's <c>AttachmentTypeRequired</c> is Off).</summary>
    public const string NoType = "No type";

    /// <summary>
    /// The files on one record, in sequence order, removed ones left out. Sent from inside the request that prints, so its
    /// row covers the read; the caller checks <c>records.read</c> first, which the list needs.
    /// </summary>
    public static async Task<IReadOnlyList<AttachmentIndexRow>> ReadAsync(
        ISender sender, IApplicationDbContext db, Guid agencyId, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var files = (await sender.Send(new GetAttachmentsByOwnerQuery(ownerType, ownerId), cancellationToken)).Items
            .Where(a => !a.IsRemoved)
            .ToList();
        if (files.Count == 0)
            return [];
        var labels = await TypeLabelsAsync(db, agencyId, files.Select(a => a.TypeCode), cancellationToken);
        return files.Select(a => new AttachmentIndexRow(
            a.Id,
            a.OwnerType,
            a.OwnerId,
            a.Reference,
            a.TypeCode is { } code ? labels.GetValueOrDefault(code, code) : NoType,
            a.Withheld ? null : a.Title,
            a.Withheld ? null : RecordFileKinds.Describe(a.ContentType, a.FileKind),
            a.Withheld ? null : a.SizeBytes,
            a.Withheld ? null : a.Sha256,
            a.Withheld ? null : a.AddedByName ?? "Unknown",
            a.AddedAtUtc,
            a.Withheld)).ToList();
    }

    /// <summary>
    /// How many files the user may see listed on the record (roadmap 1.8, D28): those its list shows them, a withheld one
    /// included (it is listed as withheld, never left out), removed ones not. Null when the user may not list the record's
    /// files at all (no <c>records.read</c>, or a record they may not access), so nothing is said of how many it holds.
    /// </summary>
    public static async Task<int?> CountVisibleAsync(
        IApplicationDbContext db, ICurrentUserContext user, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        if (!user.HasPermission(Permissions.RecordsRead)
            || !await AgencyRecordAccess.CanAccessOwnerAsync(db, ownerType, ownerId, cancellationToken))
            return null;
        return await AttachmentReads.Visible(db, includeRemoved: false)
            .CountAsync(a => a.OwnerType == ownerType && a.OwnerId == ownerId, cancellationToken);
    }

    /// <summary>A size as the attachments section shows it: "812 bytes", "245.3 KB", "2.4 MB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        1 => "1 byte",
        < 1024 => $"{bytes.ToString(CultureInfo.InvariantCulture)} bytes",
        < 1024 * 1024 => $"{OneDecimal(bytes / 1024d)} KB",
        _ => $"{OneDecimal(bytes / (1024d * 1024d))} MB",
    };

    private static string OneDecimal(double value)
    {
        var text = value.ToString("0.0", CultureInfo.InvariantCulture);
        return text.EndsWith(".0", StringComparison.Ordinal) ? text[..^2] : text;
    }

    /// <summary>
    /// The agency's label for each type code: its <c>AttachmentType</c> item (a retired one too, since a file keeps the code
    /// it was added with), else the list's default label (the list is seeded on demand, A11), else the code itself.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> TypeLabelsAsync(
        IApplicationDbContext db, Guid agencyId, IEnumerable<string?> typeCodes, CancellationToken cancellationToken)
    {
        var codes = typeCodes.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (codes.Count == 0)
            return new Dictionary<string, string>();
        var labels = PicklistDefaults.For(PicklistTypes.AttachmentType)
            .Where(d => codes.Contains(d.Value))
            .ToDictionary(d => d.Value, d => d.Label, StringComparer.Ordinal);
        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.AttachmentType && codes.Contains(p.Value))
            .Select(p => new { p.Value, p.Label })
            .ToListAsync(cancellationToken);
        foreach (var item in items)
            labels[item.Value] = item.Label;
        return labels;
    }
}
