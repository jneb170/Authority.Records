using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants;

/// <summary>
/// Turns warrants into what a reader sees (roadmap 1.16): labels from the agency's picklists and charge catalog, names
/// from the shared index (withheld without <see cref="Permissions.NameRead"/>), linked records only of types the caller
/// can read, the status sentence for today, the pack check and the advisories.
/// </summary>
internal sealed class WarrantPresenter
{
    private readonly IReadOnlyDictionary<Guid, (string Value, string Label)> _picklist;
    private readonly IReadOnlyDictionary<Guid, ChargeSummary> _charges;
    private readonly IReadOnlyDictionary<Guid, NameSummary> _names;
    private readonly IReadOnlyDictionary<Guid, NameFacts> _facts;
    private readonly WarrantLinks _links;
    private readonly DateOnly _today;

    private WarrantPresenter(
        IReadOnlyDictionary<Guid, (string Value, string Label)> picklist,
        IReadOnlyDictionary<Guid, ChargeSummary> charges,
        IReadOnlyDictionary<Guid, NameSummary> names,
        IReadOnlyDictionary<Guid, NameFacts> facts,
        WarrantLinks links,
        DateOnly today)
    {
        _picklist = picklist;
        _charges = charges;
        _names = names;
        _facts = facts;
        _links = links;
        _today = today;
    }

    public static async Task<WarrantPresenter> LoadAsync(
        IApplicationDbContext db, WarrantAgency agency, IReadOnlyCollection<Warrant> warrants, DateTime nowUtc,
        CancellationToken cancellationToken, bool withLinks = true)
    {
        var picklistIds = warrants.Select(w => w.TypeId)
            .Concat(warrants.SelectMany(w => w.Cautions.Select(c => c.CautionId)))
            .Concat(warrants.Where(w => w.BondTypeId is not null).Select(w => w.BondTypeId!.Value))
            .Distinct()
            .ToList();
        var picklist = picklistIds.Count == 0
            ? new Dictionary<Guid, (string, string)>()
            : await db.PicklistItems.AsNoTracking()
                .Where(p => picklistIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Value, p.Label })
                .ToDictionaryAsync(p => p.Id, p => (p.Value, p.Label), cancellationToken);

        var chargeIds = warrants.SelectMany(w => w.Charges.Where(c => c.ChargeId is not null).Select(c => c.ChargeId!.Value)).Distinct().ToList();
        var charges = chargeIds.Count == 0
            ? new Dictionary<Guid, ChargeSummary>()
            : (await db.Charges.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(c => chargeIds.Contains(c.Id))
                .Select(c => new { c.Id, c.OffenseName, c.StatuteCitation, c.OffenseLevel })
                .ToListAsync(cancellationToken))
                .ToDictionary(c => c.Id, c => new ChargeSummary(c.OffenseName, c.StatuteCitation, c.OffenseLevel?.ToString()));

        var nameIds = warrants.Select(w => w.SubjectNameId).Distinct().ToList();
        var names = nameIds.Count == 0
            ? new Dictionary<Guid, NameSummary>()
            : await db.NameReadModels.AsNoTracking()
                .WhereVisibleTo(db.Access)
                .Where(n => nameIds.Contains(n.Id))
                .Select(n => new NameSummary(n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth))
                .ToDictionaryAsync(n => n.Id, cancellationToken);

        // The deceased flag decides a warning (D34), read to decide (#284) whatever the caller may read of names; the
        // descriptors for the pack check (D9) only for a caller who reads names, since the list names what is missing.
        var facts = nameIds.Count == 0
            ? new Dictionary<Guid, NameFacts>()
            : (await db.Names.AsNoTracking()
                .ReadToDecide(db.Access)
                .Where(n => nameIds.Contains(n.Id))
                .Select(n => new
                {
                    n.Id, n.DeceasedDate, n.SexId, n.RaceId, n.HeightInches, n.WeightLbs, n.HairColorId, n.EyeColorId,
                    n.DateOfBirth, n.FbiNumber, n.SocialSecurityNumber, n.DriversLicenseNumber,
                })
                .ToListAsync(cancellationToken))
                .ToDictionary(n => n.Id, n => new NameFacts(
                    n.DeceasedDate is not null,
                    db.Access.CanReadNames ? PackCheck(n.SexId, n.RaceId, n.HeightInches, n.WeightLbs, n.HairColorId, n.EyeColorId,
                        n.DateOfBirth, n.FbiNumber, n.SocialSecurityNumber, n.DriversLicenseNumber) : []));

        var links = withLinks ? await WarrantLinks.LoadAsync(db, warrants, cancellationToken) : WarrantLinks.Empty;
        return new WarrantPresenter(picklist, charges, names, facts, links, agency.Today(nowUtc));
    }

    /// <summary>
    /// The NCIC Wanted Person fields missing from a name record (D9), as the <c>ncic-cjis</c> digest names them; the
    /// CSA's manual governs (N7).
    /// </summary>
    private static IReadOnlyList<string> PackCheck(
        Guid? sex, Guid? race, int? height, int? weight, Guid? hair, Guid? eyes, DateTime? dateOfBirth,
        string? fbi, string? ssn, string? licence)
    {
        var missing = new List<string>();
        if (sex is null) missing.Add("Sex");
        if (race is null) missing.Add("Race");
        if (height is null) missing.Add("Height");
        if (weight is null) missing.Add("Weight");
        if (hair is null) missing.Add("Hair colour");
        if (eyes is null) missing.Add("Eye colour");
        if (dateOfBirth is null && string.IsNullOrWhiteSpace(fbi) && string.IsNullOrWhiteSpace(ssn) && string.IsNullOrWhiteSpace(licence))
            missing.Add("Date of birth or a numeric identifier");
        return missing;
    }

    public DateOnly Today => _today;

    public bool PastStatedExpiry(Warrant warrant) => warrant.IsActive() && warrant.ExpiresOn is { } expires && expires < _today;

    public bool SubjectDeceased(Warrant warrant) => _facts.TryGetValue(warrant.SubjectNameId, out var f) && f.Deceased;

    /// <summary>The status sentence: what the reader must know first, the most urgent first.</summary>
    public string SentenceFor(Warrant warrant)
    {
        static string Date(DateOnly d) => d.ToString("yyyy-MM-dd");
        var parts = new List<string>();
        if (warrant.IsActive())
        {
            parts.Add("Active warrant.");
            if (SubjectDeceased(warrant))
                parts.Add("The subject is recorded as deceased: recall or cancel this warrant.");
            if (PastStatedExpiry(warrant))
                parts.Add($"Past its stated expiry date of {Date(warrant.ExpiresOn!.Value)}: confirm with the court.");
            if (warrant.StateFileOwner == WarrantStateFileOwner.OtherAgency)
                parts.Add($"Entered by {warrant.OwnerAgencyName}: confirm with that agency.");
        }
        else
        {
            parts.Add(warrant.WarrantStatus switch
            {
                WarrantStatus.Served => "Served: no longer active.",
                WarrantStatus.Recalled => "Recalled by the court: no longer active.",
                WarrantStatus.Quashed => "Quashed: no longer active.",
                WarrantStatus.Expired => "Expired: no longer active.",
                WarrantStatus.ReturnedUnserved => "Returned to the court unserved: no longer active.",
                WarrantStatus.Superseded => "Superseded by a later warrant: no longer active.",
                _ => "Cancelled: no longer active.",
            });
        }
        parts.Add("Per this agency's records: confirm before acting.");
        return string.Join(' ', parts);
    }

    public WarrantDto ToDto(Warrant warrant, IReadOnlyList<WarrantAdvisoryDto> advisories) => new(
        warrant.Id,
        warrant.RecordNumber,
        warrant.WarrantStatus,
        SentenceFor(warrant),
        warrant.TypeId,
        Label(warrant.TypeId),
        warrant.WarrantNumber,
        warrant.CourtCaseNumber,
        warrant.IssuingCourtName,
        warrant.IssuingCourtOri,
        warrant.IssuingState,
        warrant.JudgeName,
        warrant.IssuedOn,
        warrant.ReceivedOn,
        warrant.ExpiresOn,
        PastStatedExpiry(warrant),
        SubjectOf(warrant),
        warrant.Level,
        warrant.Charges.OrderBy(c => c.Sequence).Select(ChargeOf).ToList(),
        BondOf(warrant),
        CautionsOf(warrant),
        warrant.CautionNote,
        warrant.Extradition,
        warrant.ExtraditionCode(),
        ExtraditionCodes.Describe(warrant.Extradition),
        warrant.ExtraditionLimits,
        warrant.StateFileOwner,
        warrant.OwnerAgencyName,
        warrant.OwnerAgencyOri,
        warrant.NotEnteredReason,
        warrant.PaperLocation,
        warrant.Notes,
        warrant.IncidentId is { } incidentId && _links.Incidents.TryGetValue(incidentId, out var incidentNumber)
            ? new WarrantLinkedRecordDto(incidentId, incidentNumber) : null,
        warrant.CitationId is { } citationId && _links.Citations.TryGetValue(citationId, out var citationNumber)
            ? new WarrantLinkedRecordDto(citationId, citationNumber) : null,
        warrant.CaseId is { } caseId && _links.Cases.TryGetValue(caseId, out var caseIncidentNumber)
            ? new WarrantLinkedRecordDto(caseId, caseIncidentNumber) : null,
        warrant.IsSealed,
        warrant.SealedReason,
        warrant.StateFileOwner == WarrantStateFileOwner.ThisAgency && _facts.TryGetValue(warrant.SubjectNameId, out var facts)
            ? facts.PackCheckMissing : [],
        advisories,
        warrant.IsLocked,
        warrant.LockedByUserId,
        warrant.CreatedAt,
        warrant.ContentVersion);

    public WarrantListItemDto ToListItem(Warrant warrant) => new(
        warrant.Id,
        warrant.RecordNumber,
        warrant.WarrantNumber,
        warrant.TypeId,
        Label(warrant.TypeId),
        warrant.WarrantStatus,
        warrant.SubjectNameId,
        _names.TryGetValue(warrant.SubjectNameId, out var name) ? name.DisplayName : null,
        warrant.SubjectNameAsOnWarrant,
        CautionsOf(warrant).Select(c => c.Label ?? c.Value ?? string.Empty).ToList(),
        warrant.Level,
        warrant.IssuedOn,
        warrant.ReceivedOn,
        PastStatedExpiry(warrant),
        warrant.IsSealed);

    public WarrantOnNameDto ToOnName(Warrant warrant) => new(
        warrant.Id,
        warrant.RecordNumber,
        Restricted: false,
        warrant.WarrantStatus,
        warrant.IsActive(),
        SentenceFor(warrant),
        Label(warrant.TypeId),
        warrant.WarrantNumber,
        warrant.IssuingCourtName,
        warrant.IssuedOn,
        CautionsOf(warrant),
        warrant.Charges.OrderBy(c => c.Sequence).Select(OffenseOf).ToList(),
        BondOf(warrant),
        ExtraditionCodes.Describe(warrant.Extradition),
        warrant.Level);

    /// <summary>A sealed active warrant under <c>RestrictedNotice</c> (D21): that it exists, nothing more.</summary>
    public static WarrantOnNameDto Restricted(Guid warrantId) => new(
        null, null, Restricted: true, WarrantStatus.Active, IsActive: true,
        "Active warrant: details restricted. Contact the warrants unit before release. Per this agency's records: confirm before acting.",
        null, null, null, null, [], [], null, null, null)
    {
        AuditWarrantId = warrantId,
    };

    private WarrantSubjectDto SubjectOf(Warrant warrant)
    {
        _names.TryGetValue(warrant.SubjectNameId, out var name);
        return new WarrantSubjectDto(
            warrant.SubjectNameId,
            name?.RecordNumber,
            name?.DisplayName,
            name?.DateOfBirth,
            warrant.SubjectNameAsOnWarrant,
            warrant.SubjectDateOfBirthOnWarrant,
            SubjectDeceased(warrant));
    }

    private WarrantChargeDto ChargeOf(WarrantCharge charge)
    {
        ChargeSummary? summary = charge.ChargeId is { } id && _charges.TryGetValue(id, out var found) ? found : null;
        return new WarrantChargeDto(charge.Id, charge.Sequence, charge.ChargeId, summary?.Name, summary?.Statute, summary?.Level,
            charge.OffenseText, charge.Counts, charge.NcicOffenseCode, charge.OriginalCaseNumber);
    }

    private string OffenseOf(WarrantCharge charge)
    {
        var text = charge.OffenseText
            ?? (charge.ChargeId is { } id && _charges.TryGetValue(id, out var summary) ? summary.Name : "Charge");
        return charge.Counts > 1 ? $"{text} ({charge.Counts} counts)" : text;
    }

    private WarrantBondDto BondOf(Warrant warrant) => new(
        warrant.BondKind, warrant.BondAmount, warrant.BondTypeId,
        warrant.BondTypeId is { } bondType ? Label(bondType) : null, warrant.BondNote);

    /// <summary>The cautions, NCIC's armed-and-dangerous first, then the other NCIC codes in code order, then the agency's own.</summary>
    private IReadOnlyList<WarrantCautionDto> CautionsOf(Warrant warrant) => warrant.Cautions
        .Select(c => (c.CautionId, Value: ValueOf(c.CautionId), Label: Label(c.CautionId)))
        .Select(c => new WarrantCautionDto(c.CautionId, c.Value, c.Label, c.Value is not null && NcicCautionCodes.Values.Contains(c.Value)))
        .OrderBy(c => c.IsNcicCode ? 0 : 1)
        .ThenBy(c => c.Value, StringComparer.Ordinal)
        .ToList();

    private string? ValueOf(Guid picklistId) => _picklist.TryGetValue(picklistId, out var item) ? item.Value : null;

    private string? Label(Guid picklistId) => _picklist.TryGetValue(picklistId, out var item) ? item.Label : null;

    private sealed record ChargeSummary(string Name, string? Statute, string? Level);

    private sealed record NameFacts(bool Deceased, IReadOnlyList<string> PackCheckMissing);

    private sealed record NameSummary(
        Guid Id, long RecordNumber, string NameType, string Last, string? First, string? Middle, DateTime? DateOfBirth)
    {
        public string DisplayName =>
            NameType == NameTypes.Business || string.IsNullOrWhiteSpace(First) ? Last
            : string.IsNullOrWhiteSpace(Middle) ? $"{Last}, {First}" : $"{Last}, {First} {Middle}";
    }
}

/// <summary>
/// The records warrants link to, as the caller may see them (D14): an incident's or citation's record number only with
/// that type's read permission, a case (shown by its incident's number) only with the case read permission.
/// </summary>
internal sealed record WarrantLinks(
    IReadOnlyDictionary<Guid, long> Incidents,
    IReadOnlyDictionary<Guid, long> Citations,
    IReadOnlyDictionary<Guid, long> Cases)
{
    public static readonly WarrantLinks Empty = new(new Dictionary<Guid, long>(), new Dictionary<Guid, long>(), new Dictionary<Guid, long>());

    public static async Task<WarrantLinks> LoadAsync(IApplicationDbContext db, IReadOnlyCollection<Warrant> warrants, CancellationToken cancellationToken)
    {
        var incidentIds = warrants.Where(w => w.IncidentId is not null).Select(w => w.IncidentId!.Value).Distinct().ToList();
        var incidents = incidentIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(i => !i.IsDeleted && incidentIds.Contains(i.Id)) // the read model has no soft-delete filter
                .Select(i => new { i.Id, i.RecordNumber })
                .ToDictionaryAsync(i => i.Id, i => i.RecordNumber, cancellationToken);

        var citationIds = warrants.Where(w => w.CitationId is not null).Select(w => w.CitationId!.Value).Distinct().ToList();
        var citations = citationIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.Citations.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(c => citationIds.Contains(c.Id))
                .Select(c => new { c.Id, c.RecordNumber })
                .ToDictionaryAsync(c => c.Id, c => c.RecordNumber, cancellationToken);

        var caseIds = warrants.Where(w => w.CaseId is not null).Select(w => w.CaseId!.Value).Distinct().ToList();
        var cases = caseIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.CaseReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(c => caseIds.Contains(c.Id))
                .Select(c => new { c.Id, c.IncidentRecordNumber })
                .ToDictionaryAsync(c => c.Id, c => c.IncidentRecordNumber, cancellationToken);

        return new WarrantLinks(incidents, citations, cases);
    }
}
