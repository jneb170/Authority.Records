using Modules.Records.Application.Evidence.Dispositions;
using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;

public sealed class GetNameMergePreviewHandler : IRequestHandler<GetNameMergePreviewQuery, NameMergePreviewDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetNameMergePreviewHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<NameMergePreviewDto?> Handle(GetNameMergePreviewQuery request, CancellationToken cancellationToken)
    {
        // Refused as the merge is, not shown with a problem: what it counts for a protected victim's record is not what it counts for another's.
        await NameMergePseudonyms.EnsureNobodyIsHiddenAsync(_db, _currentUser, cancellationToken);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken);

        var numbers = new[] { request.FirstRecordNumber, request.SecondRecordNumber };
        var names = await _db.Names
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && numbers.Contains(n.RecordNumber))
            .WithAllDetail()
            .ToListAsync(cancellationToken);

        var first = names.FirstOrDefault(n => n.RecordNumber == request.FirstRecordNumber);
        var second = names.FirstOrDefault(n => n.RecordNumber == request.SecondRecordNumber);
        if (first is null || second is null)
            return null;

        var problems = new List<string>();
        if (first.Id == second.Id)
            problems.Add("Choose two different names.");
        if (first.NameType != second.NameType)
            problems.Add("A person and a business cannot be merged.");
        foreach (var name in new[] { first, second }.DistinctBy(n => n.Id))
        {
            if (name.IsRetired)
                problems.Add($"Name {name.RecordNumber} has already been merged into another record.");
            else if (name.IsLockedByAnother(userId, lockTimeout))
                problems.Add($"Name {name.RecordNumber} is being edited by another user. Try again when it is released.");
        }

        var fields = await FieldsAsync(first, second, cancellationToken);

        var (candidateId, score, evidence) = await EvidenceAsync(jurisdictionId, first.Id, second.Id, cancellationToken);

        return new NameMergePreviewDto(
            await SideAsync(first, cancellationToken),
            await SideAsync(second, cancellationToken),
            fields,
            candidateId,
            score,
            evidence,
            problems);
    }

    private async Task<NameMergeSideDto> SideAsync(Name name, CancellationToken cancellationToken)
    {
        var access = _db.Access;

        // Limited to the reviewer's agency (issue #118) and to the record types the reviewer can read (roadmap 1.3). A
        // type the reviewer cannot read is withheld (null), not counted as none. The links counted are those the merge
        // moves and counts for the reviewer (NameMergeLinkView, D35), so the preview and the merge's result agree: a
        // link on a deleted record (or a person on a deleted report, or a filing on a deleted incident's case) only for
        // those who may see that type's deleted records (D30).
        int? arrests = access.CanReadArrests
            ? await _db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(access)
                .CountAsync(a => a.NameId == name.Id, cancellationToken)
            : null;
        int? citations = access.CanReadCitations
            ? await _db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(access)
                .CountAsync(c => c.DefendantNameId == name.Id, cancellationToken)
            : null;
        int? filings = access.CanReadCases
            ? await NameMergeLinkView.FilingsOnVisibleCases(_db, access)
                .CountAsync(f => f.DefendantNameId == name.Id, cancellationToken)
            : null;
        int? involvements = access.ReadableReportTypes.Count > 0
            ? await _db.InvolvementReadModels
                .Where(i => i.JurisdictionId == name.JurisdictionId && i.IndexType == MasterIndexTypes.Name && i.IndexEntryId == name.Id)
                .WhereVisibleTo(access, _db)
                .CountAsync(cancellationToken)
            : null;
        // Owners of property on reports are report involvements too, and the merge moves them (D11).
        // The agency filter keeps the count to the reviewer's agency, like the others.
        // Not counted without property read, nor on a report type the reviewer cannot read: a count of a
        // record type the user cannot read is not shown.
        // A deleted report's owners only for those who may see that type's deleted records (D30), as the merge counts them
        // (NameMergeLinkView).
        if (involvements is not null && access.CanReadProperty)
        {
            var readable = access.ReadableReportTypes;
            var deletedIncidents = access.CanSeeDeletedIncidents;
            var deletedArrests = access.CanSeeDeletedArrests;
            var deletedCitations = access.CanSeeDeletedCitations;
            involvements += await _db.PropertyInvolvements
                .Where(p => p.OwnerNameId == name.Id && readable.Contains(p.OwnerType))
                .Where(p => (p.OwnerType != InvolvementOwnerTypes.Incident || deletedIncidents
                             || _db.IncidentReadModels.Any(i => i.Id == p.OwnerId && !i.IsDeleted))
                            && (p.OwnerType != InvolvementOwnerTypes.Arrest || deletedArrests
                                || _db.ArrestReadModels.Any(a => a.Id == p.OwnerId))
                            && (p.OwnerType != InvolvementOwnerTypes.Citation || deletedCitations
                                || _db.CitationReadModels.Any(c => c.Id == p.OwnerId)))
                // An owner of property on a restricted report goes with the report (D17), as the people on it do, and so does
                // one on a report outside the reviewer's read scope (roadmap 1.3, PR 5).
                .WhereRestrictionsAllow(access, p => p.OwnerId)
                .WhereInReadScope(access, p => p.OwnerType, p => p.OwnerId)
                .CountAsync(cancellationToken);
        }
        // The driver and owner a report records for a vehicle (roadmap 1.9, D12), as the property owners: with the vehicle
        // read, on readable report types the reviewer may see. One count per moved link, as the merge counts them.
        if (involvements is not null && access.CanReadVehicles)
        {
            var readable = access.ReadableReportTypes;
            var deletedIncidents = access.CanSeeDeletedIncidents;
            var deletedArrests = access.CanSeeDeletedArrests;
            var onVisibleReports = _db.VehicleInvolvements
                .Where(v => readable.Contains(v.OwnerType))
                .Where(v => (v.OwnerType != InvolvementOwnerTypes.Incident || deletedIncidents
                             || _db.IncidentReadModels.Any(i => i.Id == v.OwnerId && !i.IsDeleted))
                            && (v.OwnerType != InvolvementOwnerTypes.Arrest || deletedArrests
                                || _db.ArrestReadModels.Any(a => a.Id == v.OwnerId)))
                .WhereRestrictionsAllow(access, v => v.OwnerId)
                .WhereInReadScope(access, v => v.OwnerType, v => v.OwnerId);
            involvements += await onVisibleReports.CountAsync(v => v.DriverNameId == name.Id, cancellationToken)
                + await onVisibleReports.CountAsync(v => v.OwnerNameId == name.Id, cancellationToken);
        }
        int? nibrsSegments = access.CanReadIncidents
            ? await _db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .WhereVisibleTo(access)
                .Where(i => i.Victims.Any(v => v.NameId == name.Id) || i.Offenders.Any(o => o.NameId == name.Id))
                .SumAsync(i => i.Victims.Count(v => v.NameId == name.Id) + i.Offenders.Count(o => o.NameId == name.Id), cancellationToken)
            : null;
        // The photographs and the rows of detail the name's page shows the reviewer (3.3 D18; an organization's contact rows: D14, D19), as
        // the merge's result counts them. The merge moves the others too.
        var photographs = await _db.MugshotLinks.Where(l => l.OwnerType == MugshotOwnerTypes.Name && l.OwnerId == name.Id)
            .Select(l => l.MugshotId).ToListAsync(cancellationToken);
        var photos = photographs.Count - (await SealedMugshots.HiddenAsync(_db, photographs, cancellationToken)).Count;
        var detailRows = await NameMergeLinkView.VisibleDetailRowsAsync(
            _db, NameProfileItemKinds.All.SelectMany(name.ProfileItems).Where(i => !i.IsRemoved).ToList(), cancellationToken);
        int? protectionOrders = access.CanReadProtectionOrders
            ? await _db.ProtectionOrders.WhereVisibleTo(access).CountAsync(o => o.Parties.Any(p => p.NameId == name.Id), cancellationToken)
            : null;
        int? warrants = access.CanReadWarrants
            ? await _db.Warrants.WhereVisibleTo(access).CountAsync(w => w.SubjectNameId == name.Id, cancellationToken)
            : null;
        // Deleted contacts too, for a reviewer who may see them: the merge moves their lines (roadmap 1.17, D23).
        int? fieldContacts = access.CanReadFieldContacts
            ? await _db.FieldContacts.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(access)
                .CountAsync(c => c.Persons.Any(p => p.NameId == name.Id), cancellationToken)
            : null;
        // Not for a reviewer whom those requests do not tell who they are to: the count would.
        int? evidenceReturns = EvidenceRecipients.RequestsTo(_db, _currentUser, name.Id) is { } returns
            && !await EvidenceRecipients.IsUnseenAsync(_db, _currentUser, name.JurisdictionId, name.Id, cancellationToken)
                ? await returns.CountAsync(cancellationToken) : null;

        // The reviewer's agency's files only (the agency filter), as the name's attachments list shows them (roadmap 1.8, D35):
        // a protected victim's name's files the list leaves out for this reviewer are not counted either (D12 b).
        var files = await _db.Attachments.AsNoTracking()
            .Where(a => a.OwnerType == AttachmentOwnerTypes.Name && a.OwnerId == name.Id)
            .ToListAsync(cancellationToken);
        var withholding = files.Count == 0
            ? AttachmentWithholding.None
            : await AttachmentWithholding.ForOwnersAsync(_db, _currentUser, [(AttachmentOwnerTypes.Name, name.Id)], cancellationToken);
        var attachments = files.Count(a => !withholding.LeavesOut(a));

        return new NameMergeSideDto(
            name.Id, name.RecordNumber, name.NameType, DisplayName(name), name.DateOfBirth,
            arrests, citations, filings, involvements, nibrsSegments, photos, detailRows, protectionOrders, warrants, attachments, fieldContacts, evidenceReturns);
    }

    private async Task<IReadOnlyList<NameMergeFieldDto>> FieldsAsync(Name first, Name second, CancellationToken cancellationToken)
    {
        var differing = NameMergeFields.For(first.NameType)
            .Where(f => first.NameType == second.NameType || (!f.PersonOnly && !f.OrganizationOnly))
            .Select(f => (Field: f, First: first.MergeValue(f.Key), Second: second.MergeValue(f.Key)))
            .Where(x => !string.Equals(x.First, x.Second, StringComparison.Ordinal))
            .ToList();

        var picklistIds = differing.Where(x => x.Field.ValueKind == NameMergeFieldKinds.Picklist)
            .SelectMany(x => new[] { x.First, x.Second })
            .Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null)
            .OfType<Guid>()
            .Distinct()
            .ToList();
        var labels = await _db.PicklistItems
            .AsNoTracking()
            .Where(p => picklistIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);

        var locationIds = differing.Where(x => x.Field.ValueKind == NameMergeFieldKinds.Location)
            .SelectMany(x => new[] { x.First, x.Second })
            .Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null)
            .OfType<Guid>()
            .Distinct()
            .ToList();
        var locations = await _db.LocationReadModels
            .AsNoTracking()
            .Where(l => locationIds.Contains(l.Id))
            .ToListAsync(cancellationToken);
        var words = await ScreenPseudonyms.ForPlacesAsync(_db, _currentUser, locations, cancellationToken);
        var addresses = locations.ToDictionary(l => l.Id, l => LocationAddressText.Format(l, words) ?? $"#{l.RecordNumber}");

        return differing.Select(x => new NameMergeFieldDto(
                x.Field.Key,
                x.Field.Label,
                Display(x.Field, x.First, labels, addresses),
                Display(x.Field, x.Second, labels, addresses),
                // A flag always has a value: "No" is a choice, not a blank, so the survivor keeps
                // its own unless the reviewer picks the other (an identified person is never
                // preset to "unidentified" by a John Doe record).
                string.IsNullOrEmpty(x.First),
                string.IsNullOrEmpty(x.Second)))
            .ToList();
    }

    private static string? Display(
        NameMergeField field, string? value, IReadOnlyDictionary<Guid, string> labels, IReadOnlyDictionary<Guid, string> addresses)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        switch (field.ValueKind)
        {
            case NameMergeFieldKinds.Picklist:
                return Guid.TryParse(value, out var itemId) && labels.TryGetValue(itemId, out var label) ? label : "(retired value)";
            case NameMergeFieldKinds.Location:
                return Guid.TryParse(value, out var locationId) && addresses.TryGetValue(locationId, out var address) ? address : "(address)";
            case NameMergeFieldKinds.Date:
                return DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)
                    : value;
            case NameMergeFieldKinds.Flag:
                return value == "true" ? "Yes" : "No";
            case NameMergeFieldKinds.OrganizationType:
                return OrganizationTypes.Label(value);
            case NameMergeFieldKinds.Protected:
                var digits = new string(value.Where(char.IsDigit).ToArray());
                return digits.Length >= 4 ? $"•••-••-{digits[^4..]}" : "•••-••-••••";
            case NameMergeFieldKinds.Number when field.Key == NameMergeFields.HeightInches && int.TryParse(value, out var inches):
                return $"{inches / 12}' {inches % 12}\"";
            default:
                return value;
        }
    }

    private async Task<(Guid? CandidateId, int? Score, IReadOnlyList<MatchEvidenceDto> Evidence)> EvidenceAsync(
        Guid jurisdictionId, Guid firstId, Guid secondId, CancellationToken cancellationToken)
    {
        if (firstId == secondId)
            return (null, null, []);

        var (low, high) = NameDuplicateCandidate.Order(firstId, secondId);
        var pair = await _db.NameDuplicateCandidates
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.JurisdictionId == jurisdictionId && c.FirstNameId == low && c.SecondNameId == high, cancellationToken);
        var onQueue = pair is not null && pair.Status != NameDuplicateStatuses.Merged;
        // What the queue holds was matched on every detail of the two: where one is closed to the reviewer (3.3 D18), they are told what
        // they see, and of the pair only where it is on their queue.
        var asSeen = !onQueue || (await ClosedNameDetails.NamesAsync(_db, jurisdictionId, [firstId, secondId], cancellationToken)).Count > 0;
        if (!asSeen)
            return (pair!.Id, pair.Score, NameMergeLoading.Evidence(pair.EvidenceCodes).Select(MatchEvidenceDto.From).ToList());

        var result = await new NameMatchFinder(_db).ScorePairAsync(jurisdictionId, firstId, secondId, cancellationToken);
        return result is null
            ? (null, null, [])
            : (onQueue && ScanNameDuplicatesHandler.Qualifies(result) ? pair!.Id : null,
                result.Score, result.Evidence.Select(MatchEvidenceDto.From).ToList());
    }

    private static string DisplayName(Name name) =>
        name.NameType == NameTypes.Person
            ? string.Join(" ", new[] { $"{name.LastOrBusinessName},", name.FirstName, name.MiddleName }.Where(p => !string.IsNullOrWhiteSpace(p))).TrimEnd(',')
            : name.LastOrBusinessName;
}
