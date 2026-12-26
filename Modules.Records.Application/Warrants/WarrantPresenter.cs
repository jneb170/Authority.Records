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
    private readonly WarrantAgency _agency;
    private readonly IReadOnlySet<Guid> _serviceNeedsReview;
    private readonly bool _canReadLocations;
    private readonly bool _canReadNames;
    private readonly WarrantPseudonyms? _pseudonyms;

    private WarrantPresenter(
        IReadOnlyDictionary<Guid, (string Value, string Label)> picklist,
        IReadOnlyDictionary<Guid, ChargeSummary> charges,
        IReadOnlyDictionary<Guid, NameSummary> names,
        IReadOnlyDictionary<Guid, NameFacts> facts,
        WarrantLinks links,
        DateOnly today,
        WarrantAgency agency,
        IReadOnlySet<Guid> serviceNeedsReview,
        bool canReadLocations,
        bool canReadNames,
        WarrantPseudonyms? pseudonyms)
    {
        _pseudonyms = pseudonyms;
        _canReadLocations = canReadLocations;
        _canReadNames = canReadNames;
        _agency = agency;
        _serviceNeedsReview = serviceNeedsReview;
        _picklist = picklist;
        _charges = charges;
        _names = names;
        _facts = facts;
        _links = links;
        _today = today;
    }

    /// <param name="reader">
    /// Who reads them, for what a victim's pseudonym hides from them (<see cref="WarrantPseudonyms"/>); null for rows of a list
    /// (<see cref="ToListItem"/>), which say nothing of where a warrant came from and nothing that was typed on it.
    /// </param>
    public static async Task<WarrantPresenter> LoadAsync(
        IApplicationDbContext db, WarrantAgency agency, IReadOnlyCollection<Warrant> warrants, DateTime nowUtc,
        ICurrentUserContext? reader, CancellationToken cancellationToken, bool withLinks = true)
    {
        var picklistIds = warrants.Select(w => w.TypeId)
            .Concat(warrants.SelectMany(w => w.ServiceAttempts.Select(a => a.ResultId)))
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
        // The warrant names its subject to every reader of warrants who reads names, a subject whose name record is hidden
        // from the reader (only a juvenile subject, roadmap 1.3 D15) as any other, so the warrant does not tell whose record
        // is hidden; the name record itself stays not found.
        var names = nameIds.Count == 0
            ? new Dictionary<Guid, NameSummary>()
            : await db.NameReadModels.AsNoTracking()
                .ReadAsNamedOnOrder(db.Access)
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
        var needsReview = await ServiceNeedsReviewAsync(db, warrants, cancellationToken);
        return new WarrantPresenter(picklist, charges, names, facts, links, agency.Today(nowUtc), agency, needsReview,
            db.Access.CanReadLocations, db.Access.CanReadNames,
            reader is null ? null : await WarrantPseudonyms.LoadAsync(db, reader, warrants, cancellationToken));
    }

    private WarrantPseudonyms Pseudonyms =>
        _pseudonyms ?? throw new InvalidOperationException("Only a list row can be shown of a warrant that was loaded without who reads it.");

    /// <summary>
    /// D15: the warrants served by an arrest whose arrestee is no longer the subject (an unmerge moved one of them). Read to
    /// decide (#284): the arrestee's identity is never shown, only that the service needs review.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> ServiceNeedsReviewAsync(
        IApplicationDbContext db, IReadOnlyCollection<Warrant> warrants, CancellationToken cancellationToken)
    {
        var served = warrants
            .Select(w => (Warrant: w, ArrestId: w.StandingService()?.ArrestId))
            .Where(x => x.ArrestId is not null)
            .ToList();
        if (served.Count == 0)
            return new HashSet<Guid>();
        var arrestIds = served.Select(x => x.ArrestId!.Value).Distinct().ToList();
        var arrestees = await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId })
            .ToDictionaryAsync(a => a.Id, a => a.NameId, cancellationToken);

        // Both sides followed through merges to the person they now are.
        var nameIds = served.Select(x => x.Warrant.SubjectNameId)
            .Concat(arrestees.Values.Where(n => n is not null).Select(n => n!.Value)).Distinct().ToList();
        var survivorOf = nameIds.ToDictionary(id => id, id => id);
        for (var depth = 0; depth < 10; depth++)
        {
            var current = survivorOf.Values.Distinct().ToList();
            var merged = await db.Names.AsNoTracking().ReadToDecide(db.Access)
                .Where(n => current.Contains(n.Id) && n.MergedIntoNameId != null)
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToDictionaryAsync(n => n.Id, n => n.Into, cancellationToken);
            if (merged.Count == 0)
                break;
            foreach (var key in survivorOf.Keys.ToList())
                if (merged.TryGetValue(survivorOf[key], out var into))
                    survivorOf[key] = into;
        }

        return served
            .Where(x => !arrestees.TryGetValue(x.ArrestId!.Value, out var arrestee) || arrestee is null
                        || survivorOf[arrestee.Value] != survivorOf[x.Warrant.SubjectNameId])
            .Select(x => x.Warrant.Id)
            .ToHashSet();
    }

    /// <summary>
    /// The NCIC Wanted Person fields missing from a name record (D9), as the <c>ncic-cjis</c> digest names them; the
    /// CSA's manual governs (N7).
    /// </summary>
    private static IReadOnlyList<string> PackCheck(
        Guid? sex, Guid? race, int? height, int? weight, Guid? hair, Guid? eyes, DateTime? dateOfBirth,
        string? fbi, string? ssn, string? license)
    {
        var missing = new List<string>();
        if (sex is null) missing.Add("Sex");
        if (race is null) missing.Add("Race");
        if (height is null) missing.Add("Height");
        if (weight is null) missing.Add("Weight");
        if (hair is null) missing.Add("Hair color");
        if (eyes is null) missing.Add("Eye color");
        if (dateOfBirth is null && string.IsNullOrWhiteSpace(fbi) && string.IsNullOrWhiteSpace(ssn) && string.IsNullOrWhiteSpace(license))
            missing.Add("Date of birth or a numeric identifier");
        return missing;
    }

    public DateOnly Today => _today;

    public bool PastStatedExpiry(Warrant warrant) => warrant.IsActive() && warrant.ExpiresOn is { } expires && expires < _today;

    public bool SubjectDeceased(Warrant warrant) => _facts.TryGetValue(warrant.SubjectNameId, out var f) && f.Deceased;

    public DateOnly? ValidationDueOn(Warrant warrant) => warrant.ValidationDueOn(_agency.FirstValidationDays, _agency.ValidationMonths);

    public bool ServiceNeedsReview(Warrant warrant) => _serviceNeedsReview.Contains(warrant.Id);

    /// <summary>The codes of everything that needs a person's attention, the most urgent first (D5, D15, D18, D19, D31, D33, D34).</summary>
    public IReadOnlyList<string> AttentionOf(Warrant warrant)
    {
        var flags = new List<string>();
        if (warrant.FoundNoLongerValid()) flags.Add(WarrantAttention.FoundNoLongerValid);
        if (warrant.NotConfirmed()) flags.Add(WarrantAttention.NotConfirmed);
        if (warrant.StandingLateRecall() is not null) flags.Add(WarrantAttention.ServedAfterRecall);
        if (ServiceNeedsReview(warrant)) flags.Add(WarrantAttention.ServiceNeedsReview);
        if (warrant.IsActive() && SubjectDeceased(warrant)) flags.Add(WarrantAttention.SubjectDeceased);
        if (warrant.StandingLocate() is not null) flags.Add(WarrantAttention.Located);
        if (warrant.StateClearPending()) flags.Add(WarrantAttention.StateClearPending);
        if (PastStatedExpiry(warrant)) flags.Add(WarrantAttention.PastStatedExpiry);
        if (ValidationDueOn(warrant) is { } due && due < _today) flags.Add(WarrantAttention.ValidationOverdue);
        if (warrant.CheckPending()) flags.Add(WarrantAttention.CheckPending);
        if (warrant.IsSealed && warrant.WarrantStatus == WarrantStatus.Served) flags.Add(WarrantAttention.AskUnseal);
        return flags;
    }

    /// <summary>D19: the reminder after a warrant entered in the state file leaves the active file here.</summary>
    /// <summary>
    /// D19's reminder, naming the state's file only where the state profile knows it (TCIC in Texas), so an agency
    /// elsewhere is never told of a Texas system.
    /// </summary>
    public static string? StateClearReminder(Warrant warrant, StateProfile state)
    {
        if (!warrant.StateClearPending())
            return null;
        var files = state.WarrantStateSystem is { } system ? $"{system}/NCIC" : "the state file and NCIC";
        return warrant.WarrantStatus == WarrantStatus.Served
            ? $"Recorded as entered in {files}: clear it there now, and record the clear here."
            : $"Recorded as entered in {files}: cancel it there now, and record the cancel here.";
    }

    /// <summary>The status sentence: what the reader must know first, the most urgent first.</summary>
    public string SentenceFor(Warrant warrant)
    {
        static string Date(DateOnly d) => d.ToString("yyyy-MM-dd");
        var parts = new List<string>();
        if (warrant.IsActive())
        {
            if (warrant.FoundNoLongerValid())
                parts.Add($"Validation on {Date(warrant.LatestValidation()!.ValidatedOn)} found this warrant no longer valid: do not act on it; confirm with the court.");
            else if (warrant.NotConfirmed())
                parts.Add($"Not confirmed by the court on {Date(_agency.Today(warrant.LatestAnswer()!.ConfirmedAtUtc))}: do not act until resolved.");
            parts.Add("Active warrant.");
            if (warrant.StandingLocate() is { } locate)
                parts.Add($"Located: held by {locate.HoldingAgency} since {Date(locate.HeldSince)}; arrange pickup.");
            if (SubjectDeceased(warrant))
                parts.Add("The subject is recorded as deceased: recall or cancel this warrant.");
            if (PastStatedExpiry(warrant))
                parts.Add($"Past its stated expiry date of {Date(warrant.ExpiresOn!.Value)}: confirm with the court.");
            if (warrant.StateFileOwner == WarrantStateFileOwner.OtherAgency)
                parts.Add($"Entered by {warrant.OwnerAgencyName}: confirm with that agency.");
            if (warrant.CheckPending())
                parts.Add("Entry not yet checked against the warrant.");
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
            if (warrant.StandingLateRecall() is { } recall)
                parts.Add($"Served after a recall effective {Date(recall.EffectiveOn)}: review the arrest and release.");
            if (ServiceNeedsReview(warrant))
                parts.Add("Service needs review: the arrest names another person.");
            if (StateClearReminder(warrant, _agency.State) is { } reminder)
                parts.Add(reminder);
        }
        parts.Add("Per this agency's records: confirm before acting.");
        return string.Join(' ', parts);
    }

    public WarrantDto ToDto(Warrant warrant, IReadOnlyList<WarrantAdvisoryDto> advisories) => ToDto(warrant, Pseudonyms.For(warrant), advisories);

    private WarrantDto ToDto(Warrant warrant, WarrantPseudonyms.Shown shown, IReadOnlyList<WarrantAdvisoryDto> advisories) => new(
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
        warrant.Charges.OrderBy(c => c.Sequence).Select(c => ChargeOf(c, shown)).ToList(),
        BondOf(warrant, shown),
        CautionsOf(warrant),
        shown.Caution(warrant.CautionNote),
        warrant.Extradition,
        warrant.ExtraditionCode(),
        ExtraditionCodes.Describe(warrant.Extradition),
        shown.Text(warrant.ExtraditionLimits),
        warrant.StateFileOwner,
        warrant.OwnerAgencyName,
        warrant.OwnerAgencyOri,
        shown.Text(warrant.NotEnteredReason),
        shown.Text(warrant.PaperLocation),
        shown.Text(warrant.Notes),
        warrant.IncidentId is { } incidentId && _links.Incidents.TryGetValue(incidentId, out var incidentNumber) && !shown.Hides(InvolvementOwnerTypes.Incident, incidentId)
            ? new WarrantLinkedRecordDto(incidentId, incidentNumber) : null,
        warrant.CitationId is { } citationId && _links.Citations.TryGetValue(citationId, out var citationNumber)
            ? new WarrantLinkedRecordDto(citationId, citationNumber) : null,
        warrant.CaseId is { } caseId && _links.Cases.TryGetValue(caseId, out var caseIncidentNumber) && !shown.Hides(AttachmentOwnerTypes.Case, caseId)
            ? new WarrantLinkedRecordDto(caseId, caseIncidentNumber) : null,
        warrant.IsSealed,
        shown.Text(warrant.SealedReason),
        warrant.StateFileOwner == WarrantStateFileOwner.ThisAgency && _facts.TryGetValue(warrant.SubjectNameId, out var facts)
            ? facts.PackCheckMissing : [],
        advisories,
        warrant.IsLocked,
        warrant.LockedByUserId,
        warrant.CreatedAt,
        warrant.ContentVersion,
        AttentionOf(warrant),
        ValidationDueOn(warrant),
        HistoryOf(warrant, shown));

    private WarrantHistoryDto HistoryOf(Warrant w, WarrantPseudonyms.Shown shown) => new(
        w.Confirmations.OrderBy(c => c.ConfirmedAtUtc).Select(c => new WarrantConfirmationDto(
            c.Id, c.ConfirmedAtUtc, c.With, shown.Text(c.WithWhom), c.Outcome, shown.Text(c.Note), c.RecordedByUserId, c.RecordedAtUtc, WithdrawalOf(c, shown))).ToList(),
        w.ServiceAttempts.OrderBy(a => a.AttemptedAtUtc).Select(a => new WarrantAttemptDto(
            a.Id, a.AttemptedAtUtc, a.ResultId, Label(a.ResultId), a.ByUserId, a.ByText, shown.Place(a.AddressTried),
            // A link to a location only for a caller who may read locations (D14), as every warrant link.
            _canReadLocations ? a.LocationId : null, shown.Caution(a.Note),
            a.RecordedByUserId, a.RecordedAtUtc, WithdrawalOf(a, shown))).ToList(),
        w.Locates.OrderBy(l => l.RecordedAtUtc).Select(l => new WarrantLocateDto(
            l.Id, l.HoldingAgency, l.HeldSince, shown.Text(l.HoldingReference), shown.Text(l.Pickup), l.RecordedByUserId, l.RecordedAtUtc, WithdrawalOf(l, shown))).ToList(),
        w.Services.OrderBy(s => s.RecordedAtUtc).Select(s => new WarrantServiceDto(
            s.Id, s.Method, s.ServedAtUtc,
            s.ArrestId is { } arrestId && _links.Arrests.TryGetValue(arrestId, out var arrestNumber) ? new WarrantLinkedRecordDto(arrestId, arrestNumber) : null,
            s.ByUserId, s.ByText, shown.Place(s.Place), s.ConfirmationId, shown.Text(s.Note), s.RecordedByUserId, s.RecordedAtUtc, WithdrawalOf(s, shown))).ToList(),
        w.StatusEntries.OrderBy(s => s.RecordedAtUtc).Select(s => new WarrantStatusEntryDto(
            s.Id, s.Kind, s.EffectiveOn, s.LearnedOn, s.LearnedFrom, s.CancelReason,
            s.SupersededByWarrantId is { } laterId && _links.Warrants.TryGetValue(laterId, out var laterNumber) ? new WarrantLinkedRecordDto(laterId, laterNumber) : null,
            shown.Text(s.Note), s.IsLateRecall, s.RecordedByUserId, s.RecordedAtUtc, WithdrawalOf(s, shown))).ToList(),
        w.SecondPartyChecks.OrderBy(c => c.RecordedAtUtc).Select(c => new WarrantCheckDto(
            c.Id, c.RecordedByUserId, c.RecordedAtUtc, shown.Text(c.Note), c.SupersededAtUtc)).ToList(),
        w.Validations.OrderBy(v => v.ValidatedOn).ThenBy(v => v.RecordedAtUtc).Select(v => new WarrantValidationDto(
            v.Id, v.ValidatedOn, v.ContactKind, shown.Text(v.Contact), v.Outcome, shown.Text(v.Note), v.RecordedByUserId, v.RecordedAtUtc, WithdrawalOf(v, shown))).ToList(),
        w.StateFileEntries.OrderBy(e => e.On).ThenBy(e => e.RecordedAtUtc).Select(e => new WarrantStateFileEntryDto(
            e.Id, e.Kind, e.On, e.ByUserId, e.ByText, e.Number, shown.Text(e.Note), e.RecordedByUserId, e.RecordedAtUtc, WithdrawalOf(e, shown))).ToList(),
        w.SubjectRelinks.OrderBy(r => r.RecordedAtUtc).Select(r => new WarrantRelinkDto(
            r.Id, _canReadNames ? r.FromNameId : null, _canReadNames ? r.ToNameId : null, shown.Text(r.Reason) ?? string.Empty, r.RecordedByUserId, r.RecordedAtUtc)).ToList());

    private static WarrantWithdrawalDto? WithdrawalOf(WarrantHistoryEntry entry, WarrantPseudonyms.Shown shown) =>
        entry.WithdrawnAtUtc is { } at ? new(entry.WithdrawnByUserId!.Value, at, shown.Text(entry.WithdrawReason) ?? string.Empty) : null;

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
        warrant.IsSealed,
        AttentionOf(warrant),
        ValidationDueOn(warrant));

    public WarrantOnNameDto ToOnName(Warrant warrant) => ToOnName(warrant, Pseudonyms.For(warrant, isTold: false));

    private WarrantOnNameDto ToOnName(Warrant warrant, WarrantPseudonyms.Shown shown) => new(
        warrant.Id,
        warrant.RecordNumber,
        Restricted: false,
        // Only a holder of warrant.confidential reads a sealed warrant (WhereVisibleTo), so only they are told (D21).
        warrant.IsSealed,
        warrant.WarrantStatus,
        warrant.IsActive(),
        SentenceFor(warrant),
        Label(warrant.TypeId),
        warrant.WarrantNumber,
        warrant.IssuingCourtName,
        warrant.IssuedOn,
        CautionsOf(warrant),
        warrant.Charges.OrderBy(c => c.Sequence).Select(c => OffenseOf(c, shown)).ToList(),
        BondOf(warrant, shown),
        ExtraditionCodes.Describe(warrant.Extradition),
        warrant.Level);

    /// <summary>
    /// The sealed active warrants under <c>RestrictedNotice</c> (D21), and the active warrants on a name hidden from the reader
    /// by D15 that matches the person (roadmap 1.3, decision 6c): that at least one exists, nothing more, never how many and
    /// never which kind. <paramref name="warrantId"/> is one of them, for the audit trail only.
    /// </summary>
    public static WarrantOnNameDto Restricted(Guid warrantId) => new(
        null, null, Restricted: true, IsSealed: false, WarrantStatus.Active, IsActive: true,
        "Restricted warrant on file: do not release; contact the warrants unit. Per this agency's records: confirm before acting.",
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

    private WarrantChargeDto ChargeOf(WarrantCharge charge, WarrantPseudonyms.Shown shown)
    {
        ChargeSummary? summary = charge.ChargeId is { } id && _charges.TryGetValue(id, out var found) ? found : null;
        return new WarrantChargeDto(charge.Id, charge.Sequence, charge.ChargeId, summary?.Name, summary?.Statute, summary?.Level,
            shown.Text(charge.OffenseText), charge.Counts, charge.NcicOffenseCode, shown.Number(charge.OriginalCaseNumber));
    }

    private string OffenseOf(WarrantCharge charge, WarrantPseudonyms.Shown shown)
    {
        var text = shown.Text(charge.OffenseText)
            ?? (charge.ChargeId is { } id && _charges.TryGetValue(id, out var summary) ? summary.Name : "Charge");
        return charge.Counts > 1 ? $"{text} ({charge.Counts} counts)" : text;
    }

    private WarrantBondDto BondOf(Warrant warrant, WarrantPseudonyms.Shown shown) => new(
        warrant.BondKind, warrant.BondAmount, warrant.BondTypeId,
        warrant.BondTypeId is { } bondType ? Label(bondType) : null, shown.Caution(warrant.BondNote));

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
    IReadOnlyDictionary<Guid, long> Cases,
    IReadOnlyDictionary<Guid, long> Arrests,
    IReadOnlyDictionary<Guid, long> Warrants)
{
    public static readonly WarrantLinks Empty = new(new Dictionary<Guid, long>(), new Dictionary<Guid, long>(), new Dictionary<Guid, long>(),
        new Dictionary<Guid, long>(), new Dictionary<Guid, long>());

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

        var arrestIds = warrants.SelectMany(w => w.Services.Where(s => s.ArrestId is not null).Select(s => s.ArrestId!.Value)).Distinct().ToList();
        var arrests = arrestIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(a => arrestIds.Contains(a.Id))
                .Select(a => new { a.Id, a.RecordNumber })
                .ToDictionaryAsync(a => a.Id, a => a.RecordNumber, cancellationToken);

        var laterIds = warrants.SelectMany(w => w.StatusEntries.Where(s => s.SupersededByWarrantId is not null).Select(s => s.SupersededByWarrantId!.Value)).Distinct().ToList();
        var later = laterIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.Warrants.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(w => laterIds.Contains(w.Id))
                .Select(w => new { w.Id, w.RecordNumber })
                .ToDictionaryAsync(w => w.Id, w => w.RecordNumber, cancellationToken);

        return new WarrantLinks(incidents, citations, cases, arrests, later);
    }
}
