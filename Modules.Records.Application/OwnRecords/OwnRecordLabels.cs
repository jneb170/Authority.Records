using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.OwnRecords;

/// <summary>
/// The one place that decides whether a record can be on a list the user keeps for themselves, their pins (roadmap 5.5) or the
/// records they opened lately (5.1), and what it is called there: the user may see it, through the same read model queries and
/// <c>WhereVisibleTo</c> rules as the lists and the record's own page (roadmap 1.3), in the active agency or, for the shared
/// indices, the jurisdiction. A record the user cannot see (deleted, restricted, sealed, juvenile-only, out of scope, a type they
/// may not read, a module switched off) is absent from the answer, whatever the reason, so neither a request about it nor the
/// list can say anything about it.
/// </summary>
/// <remarks>
/// A protected victim's name record is answered as its own page is (the ruling under 1.27: the page keeps the true name), since the
/// user names it by an id from that page: nothing here says that somebody is protected, and a row that went away while the page still
/// opens would. A place named after them is worded for the reader, as on its page.
/// </remarks>
internal static class OwnRecordLabels
{
    /// <summary>The visible records among <paramref name="ids"/> of one type, by id.</summary>
    /// <param name="details">
    /// Whether the list shows a second line, <see cref="Visible.Detail"/>: a vehicle then reads its make and plate too, and is called by
    /// its make in place of its number.
    /// </param>
    public static async Task<Dictionary<Guid, Visible>> VisibleAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, string recordType, IReadOnlyCollection<Guid> ids,
        CancellationToken ct, bool details = false)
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
                             .Select(r => new { r.Id, r.RecordNumber, r.LastOrBusinessName, r.FirstName, r.MiddleName, r.NameType, r.DateOfBirth }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, NameIdentifier(r.RecordNumber, r.LastOrBusinessName, r.FirstName, r.NameType), null)
                    {
                        Detail = () => r.DateOfBirth is { } born ? "born " + born.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) : null,
                        NameType = r.NameType,
                        FullName = NameIdentifier(r.RecordNumber, r.LastOrBusinessName, string.Join(' ', new[] { r.FirstName?.Trim(), r.MiddleName?.Trim() }.Where(n => !string.IsNullOrEmpty(n))), r.NameType),
                        DateOfBirth = r.DateOfBirth,
                    };
                break;
            case PinnedRecordTypes.Location:
                var locations = await db.LocationReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .ToListAsync(ct);
                // Named without a protected person's name for a user who may not see it (roadmap 1.12).
                var words = await ScreenPseudonyms.ForPlacesAsync(db, user, locations, ct);
                foreach (var r in locations)
                    found[r.Id] = new Visible(r.RecordNumber, () => LocationAddressText.Identifier(r, words), null)
                    {
                        // The address of a place called by its name, and the name (else the city) of one called by its address.
                        Detail = () => r.Kind == LocationKinds.Address
                            ? NotIn(LocationAddressText.Identifier(r, words), words.FirstName(r.Id, r.CommonPlaceName)) ?? NotIn(LocationAddressText.Identifier(r, words), r.City)
                            : FirstText(LocationAddressText.PlaceDetail(r, words)),
                    };
                break;
            // Property and vehicles are the jurisdiction's shared indices, read as their own pages read them (the aggregate, whose
            // soft-delete filter leaves out a deleted one), for a user who may read the index.
            case PinnedRecordTypes.PropertyItem when access.CanReadProperty:
                foreach (var r in await db.PropertyItems.AsNoTracking()
                             .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                             .Select(r => new { r.Id, r.RecordNumber, r.PropertyDescriptionCode, r.Make, r.Model }).ToListAsync(ct))
                    found[r.Id] = new Visible(r.RecordNumber, $"{PropertyItemRules.DescriptionLabel(r.PropertyDescriptionCode)} #{r.RecordNumber}", null)
                    {
                        Detail = () => Joined(" ", r.Make, r.Model),
                    };
                break;
            case PinnedRecordTypes.Vehicle when access.CanReadVehicles:
                var vehicles = db.Vehicles.AsNoTracking().Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id));
                if (!details)
                {
                    foreach (var r in await vehicles.Select(r => new { r.Id, r.RecordNumber, r.ModelYear, r.Model }).ToListAsync(ct))
                        found[r.Id] = new Visible(r.RecordNumber, VehicleIdentifier(r.RecordNumber, r.ModelYear, r.Model), null);
                    break;
                }
                var described = await vehicles.Include(r => r.Plates).ToListAsync(ct);
                var labels = await VehicleRules.LabelsAsync(db, tenant, described.Select(r => (PicklistTypes.VehicleMake, r.MakeCode)), ct);
                var zoneOf = await VehicleRules.RecordingZonesAsync(db, described, ct);
                foreach (var r in described)
                {
                    // With a second line for the plate, the first says the make and needs no number; without a plate the number tells it apart.
                    var number = $"#{r.RecordNumber}";
                    var title = Joined(" ", r.ModelYear?.ToString(CultureInfo.InvariantCulture), MakeName(labels(PicklistTypes.VehicleMake, r.MakeCode)) ?? r.MakeCode, r.Model);
                    found[r.Id] = new Visible(r.RecordNumber, title ?? number, null)
                    {
                        Detail = () => r.GetCurrentPlates(zoneOf).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Number)) is { } plate
                            ? Joined(" ", plate.StateCode, plate.Number)
                            : title is null ? null : number,
                    };
                }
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

    /// <summary>How many merges are followed from a name to the record that was kept; a longer chain is a data fault and stops there.</summary>
    private const int MaxMerges = 10;

    /// <summary>
    /// For each name among <paramref name="nameIds"/> that was merged into another, the record that was kept, for a list that
    /// follows a merge. Only through records the user may see, each asked as its own page asks: that page says which record a
    /// merged one went to. A name that was not merged, or that the user may not see, is not in the answer.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> KeptNamesAsync(
        IApplicationDbContext db, ITenantProvider tenant, IReadOnlyCollection<Guid> nameIds, CancellationToken ct)
    {
        var kept = new Dictionary<Guid, Guid>();
        var jurisdictionId = tenant.GetJurisdictionId();
        var frontier = nameIds.Distinct().ToList();
        for (var hops = 0; hops < MaxMerges && frontier.Count > 0; hops++)
        {
            var asked = frontier;
            var merged = await db.NameReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId != null && asked.Contains(n.Id))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToDictionaryAsync(n => n.Id, n => n.Into, ct);
            if (hops == 0)
                foreach (var (id, into) in merged)
                    kept[id] = into;
            else
                foreach (var id in kept.Keys.ToList())
                    if (merged.TryGetValue(kept[id], out var into))
                        kept[id] = into;
            frontier = merged.Values.Distinct().ToList();
        }
        return kept;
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

        /// <summary>
        /// What tells the record from others of its kind, for a list with a second line: a person's date of birth, a place's address
        /// or name, a vehicle's plate, an item's make and model. Only what the type's own search shows of it. Null for a
        /// report, whose people and place are its own page's to show.
        /// </summary>
        public Func<string?> Detail { get; init; } = () => null;

        /// <summary>For a name record, whether it is a person or a business (<see cref="NameTypes"/>).</summary>
        public string? NameType { get; init; }

        /// <summary>For a name record, the name with the middle name, as the name search writes it, for a form that is given the person.</summary>
        public string? FullName { get; init; }

        /// <summary>For a name record, the date <see cref="Detail"/> says in words, for a form that asks a child's answers of whom it is given.</summary>
        public DateTime? DateOfBirth { get; init; }
    }

    private static string NumberOr(string? number, long recordNumber) =>
        string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number.Trim();

    private static string VehicleIdentifier(long recordNumber, int? year, string? model)
    {
        var text = string.Join(' ', new[] { year?.ToString(CultureInfo.InvariantCulture), model?.Trim() }.Where(v => !string.IsNullOrWhiteSpace(v)));
        return text.Length == 0 ? $"#{recordNumber}" : $"{text} #{recordNumber}";
    }

    /// <summary>
    /// A make by its name alone: the NCIC table's note to whoever looks one up, "FORD (ALSO SEE ENGLISH FRENCH GERMAN AND ITALIAN
    /// FORD)", is no part of it (as the vehicle's own page, <c>vehicleTitle</c> in <c>features/vehicles/display.ts</c>).
    /// </summary>
    private static string? MakeName(string? label)
    {
        foreach (var note in (string[])["(ALSO SEE ", "(SEE "])
            if (label is not null && label.EndsWith(')') && label.LastIndexOf(note, StringComparison.OrdinalIgnoreCase) is > 0 and var at)
                return label[..at].TrimEnd();
        return label;
    }

    private static string? Joined(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim())) is { Length: > 0 } text ? text : null;

    /// <summary>The text, unless the line above it already says it.</summary>
    private static string? NotIn(string line, string? text) =>
        string.IsNullOrWhiteSpace(text) || line.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase) ? null : text.Trim();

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
