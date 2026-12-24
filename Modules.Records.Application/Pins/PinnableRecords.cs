using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Pins;

/// <summary>One pinned record as the home page shows it: what it is, what to call it and where it stands.</summary>
/// <param name="RecordType">One of <see cref="PinnedRecordTypes"/>.</param>
/// <param name="Identifier">The record's number as the agency writes it, else "#" and its record number; a name's "Last, First"; a location's address.</param>
/// <param name="Status">The record's status where it has one (an incident's, an arrest's, a case's, a warrant's; a citation's Pending or Issued); null otherwise.</param>
public sealed record PinnedRecordItemDto(
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Identifier,
    string? Status,
    DateTime PinnedAtUtc) : IAuditSubject
{
    // A case's number is its incident's, so a case is named by its id alone, as everywhere else in the audit trail.
    public AuditSubject GetAuditSubject() =>
        RecordType == PinnedRecordTypes.Case ? AuditSubject.ById(RecordType, RecordId) : new(RecordType, RecordId, RecordNumber);
}

/// <summary>
/// The one place that decides whether a record can be pinned and shown as a pin: the user may see it, through the same
/// read model queries and <c>WhereVisibleTo</c> rules as the lists and the record's own page (roadmap 1.3), in the active
/// agency or, for the shared indices, the jurisdiction. A record the user cannot see (deleted, restricted, juvenile-only,
/// out of scope, a type they may not read, a module switched off) is absent from the answer, whatever the reason, so
/// neither the pin request nor the pinned list can say anything about it.
/// </summary>
internal static class PinnableRecords
{
    /// <summary>The visible records among <paramref name="ids"/> of one type, by id.</summary>
    public static async Task<Dictionary<Guid, Visible>> VisibleAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, string recordType, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Visible>();
        if (ids.Count == 0)
            return found;
        var jurisdictionId = tenant.GetJurisdictionId();
        var access = db.Access;

        switch (recordType)
        {
            case PinnedRecordTypes.Incident:
                foreach (var r in await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access)
                             .Where(r => r.JurisdictionId == jurisdictionId && !r.IsDeleted && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.IncidentNum, r.Status }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, NumberOr(r.IncidentNum, r.RecordNumber), r.Status);
                break;
            case PinnedRecordTypes.Arrest:
                foreach (var r in await db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access)
                             .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.ArrestNum, r.Status }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, NumberOr(r.ArrestNum, r.RecordNumber), r.Status);
                break;
            case PinnedRecordTypes.Citation:
                foreach (var r in await db.CitationReadModels.AsNoTracking().WhereVisibleTo(access)
                             .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.CitationNum, r.IsIssued }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, NumberOr(r.CitationNum, r.RecordNumber), r.IsIssued ? "Issued" : "Pending");
                break;
            case PinnedRecordTypes.Case:
                foreach (var r in await db.CaseReadModels.AsNoTracking().WhereVisibleTo(access)
                             .Where(r => r.JurisdictionId == jurisdictionId && !r.IncidentRemoved && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.IncidentRecordNumber, r.IncidentNum, r.Status }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.IncidentRecordNumber, NumberOr(r.IncidentNum, r.IncidentRecordNumber), r.Status);
                break;
            case PinnedRecordTypes.Name:
                foreach (var r in await db.NameReadModels.AsNoTracking().WhereVisibleTo(access)
                             .Where(r => r.JurisdictionId == jurisdictionId && r.MergedIntoNameId == null && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.LastOrBusinessName, r.FirstName, r.NameType }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, NameIdentifier(r.RecordNumber, r.LastOrBusinessName, r.FirstName, r.NameType), null);
                break;
            case PinnedRecordTypes.Location:
                var locations = await db.LocationReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .ToListAsync(ct);
                // Named without a protected person's name for a user who may not see it (roadmap 1.12).
                var words = await ScreenPseudonyms.ForPlacesAsync(db, user, locations, ct);
                foreach (var r in locations)
                    found[r.Id] = new Visible(r.RecordNumber, () => LocationAddressText.Identifier(r, words), null);
                break;
            // Property and vehicles are the jurisdiction's shared indices, read as their own pages read them (the aggregate, whose
            // soft-delete filter leaves out a deleted one), for a user who may read the index.
            case PinnedRecordTypes.PropertyItem when access.CanReadProperty:
                foreach (var r in await db.PropertyItems.AsNoTracking()
                             .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.PropertyDescriptionCode }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, $"{PropertyItemRules.DescriptionLabel(r.PropertyDescriptionCode)} #{r.RecordNumber}", null);
                break;
            case PinnedRecordTypes.Vehicle when access.CanReadVehicles:
                foreach (var r in await db.Vehicles.AsNoTracking()
                             .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.ModelYear, r.Model }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, VehicleIdentifier(r.RecordNumber, r.ModelYear, r.Model), null);
                break;
            case PinnedRecordTypes.Warrant:
                foreach (var r in await db.Warrants.AsNoTracking().WhereVisibleTo(access)
                             .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.WarrantNumber, r.WarrantStatus }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, FirstText(r.WarrantNumber) ?? $"#{r.RecordNumber}", r.WarrantStatus.ToString());
                break;
        }

        return found;
    }

    /// <summary>The words a refusal uses, the ones a request for the record's own page would say ("Incident not found.").</summary>
    public static string NotFoundMessage(string recordType) => recordType switch
    {
        PinnedRecordTypes.PropertyItem => "Property item not found.",
        _ => $"{recordType} not found.",
    };

    /// <param name="Label">Asked for by the list alone: writing a place's records on the audit row whom it names.</param>
    internal sealed record Visible(long RecordNumber, Func<string> Label, string? Status)
    {
        public Visible(long recordNumber, string identifier, string? status) : this(recordNumber, () => identifier, status) { }

        public string Identifier => Label();
    }

    private static string NumberOr(string? number, long recordNumber) =>
        string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number.Trim();

    private static string VehicleIdentifier(long recordNumber, int? year, string? model)
    {
        var text = string.Join(' ', new[] { year?.ToString(System.Globalization.CultureInfo.InvariantCulture), model?.Trim() }.Where(v => !string.IsNullOrWhiteSpace(v)));
        return text.Length == 0 ? $"#{recordNumber}" : $"{text} #{recordNumber}";
    }

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string NameIdentifier(long recordNumber, string last, string? first, string nameType)
    {
        last = last.Trim();
        if (last.Length == 0)
            return $"#{recordNumber}";
        if (nameType.Equals("Business", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(first))
            return last;
        return $"{last}, {first.Trim()}";
    }
}
