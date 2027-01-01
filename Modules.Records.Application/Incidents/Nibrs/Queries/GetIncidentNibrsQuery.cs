using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

using Modules.Records.Application.Common.Scopes;

using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Incidents.Nibrs.Queries;

/// <summary>
/// The incident's NIBRS report: its administrative, offense, victim, offender and arrestee
/// segments, the problems the NIBRS check finds, and what the linked charges suggest. Arrestee
/// details are shown only to a reader who may open the arrests and citations behind them. Its
/// report status (roadmap 1.2, section 5) is recomputed live with the current fingerprint, so a
/// missed event cannot show a wrong state here.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentNibrsQuery(Guid IncidentId) : IRequest<IncidentNibrsDto>
{
    /// <summary>
    /// As recorded, with no victim pseudonym honoured (roadmap 1.27): for the prints, exports and release copies, which
    /// substitute pseudonyms themselves and must read the same whoever runs them. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

public sealed record IncidentNibrsDto(
    Guid IncidentId,
    IReadOnlyList<IncidentOffenseDto> Offenses,
    IReadOnlyList<IncidentVictimDto> Victims,
    IReadOnlyList<IncidentOffenderDto> Offenders,
    IReadOnlyList<NibrsFinding> Findings,
    IReadOnlyList<IncidentChargeNibrs> Charges,
    IncidentNibrsAdministrativeDto Administrative,
    IReadOnlyList<IncidentArresteeDto> Arrestees,
    IncidentNibrsTexasDto? Texas = null,
    NibrsReportStatusDto? ReportStatus = null,
    IncidentNibrsPropertyDto? Property = null,
    IncidentFilledAnswersDto? FilledAnswers = null)
{
    public int ErrorCount => Findings.Count(f => f.Severity == NibrsFindingSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == NibrsFindingSeverity.Warning);

    /// <summary>
    /// The charges of <see cref="Charges"/> that nobody chose: the one the report's type put on, still the same link (roadmap 4.13,
    /// entry by type, E10). A change of type may take these off and no other. Said of a draft only, and apart from
    /// <see cref="FilledAnswers"/>, since a charge is no answer of the state report and is not checked with them.
    /// </summary>
    public IReadOnlyList<Guid> FilledChargeIds { get; init; } = [];

    /// <summary>Linked charges point to a Group A offense, but none is reported yet.</summary>
    public bool ChargesSuggestGroupA => Offenses.Count == 0 && Charges.Any(c => c.GroupACandidates.Count > 0);

    /// <summary>
    /// Codes of linked charges that map to one Group A offense not reported yet, as many as still fit
    /// under the limit of <see cref="IncidentOffense.MaxPerIncident"/> offenses (none once it is reached).
    /// </summary>
    public IReadOnlyList<string> UnreportedChargeCodes =>
        Charges.Select(c => c.SingleGroupACode).OfType<string>().Distinct()
            .Where(code => Offenses.All(o => o.OffenseCode != code))
            .Take(Math.Max(0, IncidentOffense.MaxPerIncident - Offenses.Count))
            .ToList();
}

/// <summary>
/// Which of the report's state answers the entry page filled in and nobody has chosen since (roadmap 4.13, entry by type, E13 and
/// E14), and who checked them. Every row is one, whether or not it still holds the value filled in: a reader never compares. It
/// names answers of this view and holds no value, so it tells a reader nothing the view does not. A charge the type put on the
/// report is no answer of the state report and is left out.
/// </summary>
/// <param name="CheckedOnUtc">When they were checked: by the submit for review, or by the open where the agency reviews no reports. Null while nobody has.</param>
/// <param name="CheckedBy">The name of whoever submitted or opened the report then; null while nobody has.</param>
/// <param name="CheckedAs">
/// <see cref="ByWhoEntered"/> only where that person is the one who started the report; else <see cref="BySubmitting"/> or
/// <see cref="ByOpening"/>, which claim no more than what they did (E14).
/// </param>
public sealed record IncidentFilledAnswersDto(
    IReadOnlyList<IncidentFilledAnswerDto> Answers,
    DateTime? CheckedOnUtc = null,
    string? CheckedBy = null,
    string? CheckedAs = null)
{
    public const string ByWhoEntered = "Checked";
    public const string BySubmitting = "Submitted";
    public const string ByOpening = "Opened";
}

/// <param name="Answer">The NIBRS data element's number ("7", "24", "2A"), or <c>offense</c> for the offense itself.</param>
/// <param name="EntryId">The offense, victim or offender of this view the answer is on; null for an answer of the whole report.</param>
/// <param name="Kind">FromType, FromEntries or Usual (E12, E16).</param>
public sealed record IncidentFilledAnswerDto(string Answer, Guid? EntryId, string Kind);

/// <summary>
/// The incident's Administrative Segment as reported (roadmap 1.2): the agency's ORI (DE 1) and
/// state, cargo theft (DE 2A), and the exceptional clearance (DE 4, DE 5).
/// </summary>
/// <param name="Ori">The agency's ORI, or null when it is not set.</param>
/// <param name="ReportsCargoTheft">The agency reports DE 2A (setting <c>NibrsReportsCargoTheft</c>).</param>
/// <param name="UsesCargoTheft">An offense on the incident is one DE 2A applies to, and the agency reports it.</param>
/// <param name="ExceptionalClearance">A to E, or null for N = Not Applicable.</param>
/// <param name="ClearedByArrest">The incident has a reported arrestee, which clears it (not stored: derived, as the FBI derives it).</param>
/// <param name="ClearanceSetRefusal">
/// For a holder of <c>incident.clear</c>, why the incident's case refuses setting the exceptional clearance directly (the
/// case is still open, or the reader is its investigator without self-approval), or null when it does not; null for
/// everyone else. Only the case's rules: the command also refuses a voided, archived or deleted incident (see the
/// incident's status), one another user holds the lock on, and a date on or after an arrest the incident reports.
/// </param>
/// <param name="ClearanceRemoveRefusal">The same for removing the exceptional clearance, while one is set.</param>
public sealed record IncidentNibrsAdministrativeDto(
    string? Ori,
    string StateCode,
    bool ReportsCargoTheft,
    bool UsesCargoTheft,
    bool? CargoTheft,
    string? ExceptionalClearance,
    DateOnly? ExceptionalClearanceDate,
    bool ClearedByArrest = false,
    string? ClearanceSetRefusal = null,
    string? ClearanceRemoveRefusal = null)
{
    public string? ExceptionalClearanceLabel =>
        ExceptionalClearance is null ? null : NibrsCodes.ClearedExceptionally.Describe(ExceptionalClearance);
}

/// <summary>
/// The Texas DPS addendum on the incident (roadmap 1.2), for an agency whose state has it; null
/// otherwise, even when Texas data is stored from before a change of state.
/// </summary>
/// <param name="FamilyViolence">Segment 8's indicator: derived, overridden, and why.</param>
/// <param name="SexualAssault">Segment 9's lines.</param>
/// <param name="OffersSexualAssault">The screen shows the Segment 9 editor: the incident has 11A to 11D, 370 or 64A, or already has a line.</param>
/// <param name="DrugSeizure">
/// Segment 8's drug seizure data as entered (roadmap 1.10N, D17): fields and gardens, labs and precursors, or null when none
/// is. The incident's own data, holding no item, so it follows <c>incident.read</c>; the drug overflow, which comes from the
/// report's seized drugs, is the property part's (<c>property.drugPriority.texasOverflow</c>).
/// </param>
public sealed record IncidentNibrsTexasDto(
    TexasFamilyViolenceIndicator FamilyViolence,
    IReadOnlyList<IncidentTexasSexOffenseDto> SexualAssault,
    bool OffersSexualAssault,
    TexasDrugSeizure? DrugSeizure = null);

public sealed record IncidentTexasSexOffenseDto(Guid Id, string Label, TexasSexOffenseLine Line);

public sealed record IncidentOffenseDto(Guid Id, string OffenseCode, string OffenseName, string CrimeAgainst, IncidentOffenseDetails Details)
{
    /// <summary>
    /// The officer's property answer (roadmap 1.10N, D8): 1 = None or 8 = Unknown, or null when not answered. Holds no item
    /// data, so it follows <c>incident.read</c> (D15). Set with <c>PUT .../nibrs/offenses/{offenseId}/property-loss</c>.
    /// </summary>
    public string? PropertyLoss { get; init; }

    /// <summary>
    /// The answer the incident reports for this offense without being asked (D9): 1 = None while every offense that uses
    /// property is attempted, none is answered and no item is reported; otherwise null. Derived from the report's property, so
    /// null as well for a reader without <c>property.read</c> (the view's <c>property</c> is then withheld).
    /// </summary>
    public string? PropertyLossDerived { get; init; }

    /// <summary>A 35A answered None: the drug types that were not seized (D10), in code order; none otherwise.</summary>
    public IReadOnlyList<string> DrugTypesNotSeized { get; init; } = [];

    /// <summary>
    /// The incident's version this offense was read with: send it back as <c>expectedVersion</c> with the offense's save, which is
    /// refused (409 <c>concurrency</c>) once the incident has moved on, as it does when an answer the entry page filled in follows a
    /// later entry (roadmap 4.13, entry by type, E13).
    /// </summary>
    public Guid IncidentVersion { get; init; }
}

/// <param name="NameDisplay">"LAST, FIRST" of the linked name, or null (also for a reader without <c>name.read</c>).</param>
public sealed record IncidentVictimDto(
    Guid Id,
    int SequenceNumber,
    string SequenceLabel,
    string? NameDisplay,
    long? NameRecordNumber,
    IncidentVictimDetails Details)
{
    /// <summary>
    /// The victim pseudonym in force for the linked person (roadmap 1.27): beside the name, or, for a caller who may not see
    /// it, in its place (<see cref="NameDisplay"/> is the pseudonym and <see cref="NameRecordNumber"/> null).
    /// </summary>
    public string? Pseudonym { get; init; }

    /// <summary>
    /// The incident's version this victim was read with (roadmap 1.27 follow-up): send it back as <c>expectedVersion</c> with
    /// the victim's save, which is refused (409 <c>concurrency</c>) once the incident has moved on, as it does when a victim's
    /// pseudonym is withdrawn (<see cref="Release.Pseudonyms.IncidentEntryVersions"/>).
    /// </summary>
    public Guid? IncidentVersion { get; init; }
}

public sealed record IncidentOffenderDto(
    Guid Id,
    int SequenceNumber,
    string SequenceLabel,
    bool IsUnknown,
    string? NameDisplay,
    long? NameRecordNumber,
    IncidentOffenderDetails Details)
{
    /// <summary>As <see cref="IncidentVictimDto.Pseudonym"/>.</summary>
    public string? Pseudonym { get; init; }

    /// <summary>As <see cref="IncidentVictimDto.IncidentVersion"/>, for the offender's save.</summary>
    public Guid? IncidentVersion { get; init; }
}

public sealed class GetIncidentNibrsValidator : AbstractValidator<GetIncidentNibrsQuery>
{
    public GetIncidentNibrsValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class GetIncidentNibrsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext reader, IUserLookupService users)
    : IRequestHandler<GetIncidentNibrsQuery, IncidentNibrsDto>
{
    public async Task<IncidentNibrsDto> Handle(GetIncidentNibrsQuery request, CancellationToken cancellationToken)
    {
        var incident = await db.Incidents.AsNoTracking()
                           .WhereVisibleTo(db.Access)
                           .FirstOrDefaultAsync(i => i.Id == request.IncidentId && i.JurisdictionId == tenant.GetJurisdictionId(), cancellationToken)
                       ?? throw new InvalidOperationException("Incident not found.");

        var nameIds = incident.Victims.Select(v => v.NameId)
            .Concat(incident.Offenders.Select(o => o.NameId))
            .OfType<Guid>().Distinct().ToList();

        var names = nameIds.Count == 0
            ? []
            : await db.Names.AsNoTracking()
                .Where(n => nameIds.Contains(n.Id))
                .Select(n => new { n.Id, n.RecordNumber, n.LastOrBusinessName, n.FirstName, n.MergedIntoNameId })
                .ToDictionaryAsync(n => n.Id, cancellationToken);

        // The linked person's name and record number are master name index data: a reader without name.read sees the
        // segment's own descriptors but not who it is, as the arrest views decide (ArrestDtoMapper).
        var canReadNames = db.Access.CanReadNames;
        (string? Display, long? Number) NameOf(Guid? id) =>
            canReadNames && id is { } key && names.TryGetValue(key, out var n)
                ? (string.IsNullOrWhiteSpace(n.FirstName) ? n.LastOrBusinessName : $"{n.LastOrBusinessName}, {n.FirstName}", n.RecordNumber)
                : (null, null);

        var offenses = incident.Offenses
            .Select(o => new IncidentOffenseDto(o.Id, o.OffenseCode, o.Offense.Name, o.Offense.CrimeAgainst, o.Details) { IncidentVersion = incident.ContentVersion })
            .ToList();

        // Victim pseudonyms (roadmap 1.27): a segment linked to a victim with one shows the pseudonym, with no record number
        // or name id, to a caller who may not see the name; saving it with no name id keeps the link (the save commands).
        // Each victim and offender carries the incident's version as read above, before the pseudonyms in force are read
        // here, so a save from this view after a withdrawal is refused as stale (IncidentEntryVersions).
        var screen = request.AsRecorded
            ? ScreenSubstitution.Nothing
            : (await ScreenPseudonyms.LoadAsync(db, reader, [incident.Id], cancellationToken, asking: nameIds.Cast<Guid?>())).For(incident.Id);
        (string? Display, long? Number, string? Pseudonym) Screened(Guid? nameId)
        {
            var (display, number) = NameOf(nameId);
            if (nameId is null || screen.Person(nameId) is not { } shown)
                return (display, number, null);
            return shown.Hide ? (shown.NameCell, null, shown.PseudonymShown) : (display, number, shown.PseudonymShown);
        }

        var victims = incident.Victims.Select(v =>
        {
            var (display, number, pseudonym) = Screened(v.NameId);
            var hidden = pseudonym is not null && !screen.SeesTrueName;
            return new IncidentVictimDto(v.Id, v.SequenceNumber, v.SequenceLabel, display, number, hidden ? v.Details with { NameId = null } : v.Details)
            {
                Pseudonym = pseudonym,
                IncidentVersion = incident.ContentVersion,
            };
        }).ToList();

        var offenders = incident.Offenders.Select(o =>
        {
            var (display, number, pseudonym) = Screened(o.NameId);
            var hidden = pseudonym is not null && !screen.SeesTrueName;
            return new IncidentOffenderDto(o.Id, o.SequenceNumber, o.SequenceLabel, o.IsUnknown, display, number, hidden ? o.Details with { NameId = null } : o.Details)
            {
                Pseudonym = pseudonym,
                IncidentVersion = incident.ContentVersion,
            };
        }).ToList();

        var charges = await IncidentNibrsCharges.LinkedAsync(db, incident.Id, cancellationToken);

        // A merged name: the person each linked name now is, for the same-person check.
        var survivors = new Dictionary<Guid, (Guid Id, long Number)>();
        foreach (var (id, n) in names.Where(x => x.Value.MergedIntoNameId is not null))
        {
            if (await ActiveNames.FindAsync(db, id, incident.JurisdictionId, cancellationToken) is { } survivor)
                survivors[id] = (survivor.Id, survivor.RecordNumber);
        }

        var (context, arrests, _) = await IncidentNibrsContext.BuildWithArrestsAsync(db, incident, cancellationToken);

        // Roadmap 1.10N (D15): the offenses' property answers hold no item data and follow incident.read; the property part,
        // and the None derived from it, need property.read, as the report's property does.
        var canReadProperty = db.Access.CanReadProperty;
        offenses = incident.Offenses.Zip(offenses, (offense, dto) => dto with
        {
            PropertyLoss = offense.PropertyLoss,
            PropertyLossDerived = IncidentNibrsPropertyView.DerivedLoss(incident, offense, context, canReadProperty),
            DrugTypesNotSeized = offense.DrugTypesNotSeizedCodes,
        }).ToList();
        var property = IncidentNibrsPropertyView.For(incident, context, canReadProperty);
        var findings = IncidentNibrsPropertyView.Reduce(
            NibrsArresteeViews.Redact(NibrsIncidentCheck.Run(incident, context), context.ArresteeList, arrests.WaitingOn(incident.Id), reader),
            canReadProperty).ToList();

        // RMS-008 (specification section 2A): a charge linked before the incident's date moved
        // outside its period keeps its link, and the view says so. Only a known occurrence date counts.
        if (await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, cancellationToken) is { } occurred)
        {
            var date = DateOnly.FromDateTime(occurred);
            foreach (var charge in charges.Where(c => !c.IsEffectiveOn(date)))
            {
                findings.Add(new NibrsFinding("RMS-008", NibrsRules.Get("RMS-008").Severity, "Offense", null, charge.OffenseName,
                    $"\"{charge.OffenseName}\" was not in effect on {date:yyyy-MM-dd}, the date of the incident ({Period(charge)}). "
                    + "Link the charge in effect on that date, or correct the date."));
            }
        }
        if (survivors.Count > 0)
        {
            long? NumberOf(Guid id) => names.TryGetValue(id, out var n) ? n.RecordNumber : null;
            // A victim with a pseudonym the reader may not see (roadmap 1.27): no record number, which would open the name.
            bool Hidden(Guid nameId) => !screen.SeesTrueName && screen.Matches(nameId);
            findings.AddRange(SamePersonFindings("Victim", incident.Victims.Select(v => (v.Id, v.SequenceLabel, v.NameId)), survivors, NumberOf, canReadNames, Hidden,
                incident.Victims.Where(v => NibrsCodes.OrganizationVictimTypes.Contains(v.VictimType)).Select(v => v.Id).ToHashSet()));
            findings.AddRange(SamePersonFindings("Offender", incident.Offenders.Select(o => (o.Id, o.SequenceLabel, o.NameId)), survivors, NumberOf, canReadNames, Hidden,
                new HashSet<Guid>()));
        }

        var administrative = new IncidentNibrsAdministrativeDto(
            context.Ori,
            context.State.Code,
            context.ReportsCargoTheft,
            context.ReportsCargoTheft && NibrsOffenseFields.UsesCargoTheft(incident.Offenses.Select(o => o.OffenseCode)),
            incident.CargoTheft,
            incident.ExceptionalClearance,
            incident.ExceptionalClearanceDate,
            ClearedByArrest: offenses.Count > 0 && context.ArresteeList.Count > 0);
        // Told only to a holder of incident.clear whose scope covers the incident (roadmap 1.3, PR 5), who would hear the same
        // refusal from the command.
        if (await RecordScopeCheck.HoldsForAsync(db, reader, Permissions.IncidentClear, RecordTarget.Incident(incident.Id), cancellationToken))
        {
            var userId = tenant.GetUserId();
            var set = await CaseClearance.CheckDirectChangeAsync(db, incident, userId, removing: false, cancellationToken);
            var remove = incident.ExceptionalClearance is null
                ? null
                : await CaseClearance.CheckDirectChangeAsync(db, incident, userId, removing: true, cancellationToken);
            administrative = administrative with
            {
                ClearanceSetRefusal = set.Refusal?.Message,
                ClearanceRemoveRefusal = remove?.Refusal?.Message,
            };
        }

        IncidentNibrsTexasDto? texas = null;
        if (context.State.HasTexasNibrsAddendum)
        {
            var lines = incident.TexasSexOffenses.Select(l => new IncidentTexasSexOffenseDto(l.Id, l.Label, l.Line)).ToList();
            var offers = lines.Count > 0 || incident.Offenses.Any(o => o.OffenseCode is "11A" or "11B" or "11C" or "11D" or "370" or "64A");
            texas = new IncidentNibrsTexasDto(TexasFamilyViolence.Evaluate(incident), lines, offers, incident.TexasDrugSeizure);
        }

        // The report status, recomputed live against the full context (the report is the agency's). Its fingerprint
        // hashes every segment, the arrestees' DE 47 to 52 included, so a reader could test guesses of data they may not
        // see against it: it, and a change summary naming the Arrestee segment, go only to a reader who holds
        // nibrs.report and may open every arrestee. Everyone else gets the status.
        var state = await db.NibrsReportStates.AsNoTracking()
            .FirstOrDefaultAsync(s => s.JurisdictionId == incident.JurisdictionId && s.AgencyId == incident.AgencyId
                                      && s.SourceKind == NibrsReportSourceKind.Incident
                                      && s.SourceId == incident.Id && s.ReportType == NibrsReportType.GroupAIncident, cancellationToken);
        // nibrs.report at a scope that covers the incident (roadmap 1.3, PR 5): the fingerprint is for whoever records acceptance.
        // It hashes the property's values and drugs too (roadmap 1.10N), so a report that draws on property entries gives it
        // only to a reader of property (NibrsReportCommandSupport.OpensProperty, which acceptance also asks).
        var holdsReport = await RecordScopeCheck.HoldsForAsync(db, reader, Permissions.NibrsReport,
            RecordTarget.NibrsSource(NibrsReportSourceKind.Incident, incident.Id), cancellationToken);
        var full = holdsReport && context.ArresteeList.All(a => NibrsArresteeViews.CanOpen(a.Apprehension, reader));
        var reportStatus = NibrsReportStatusDto.From(NibrsReportSourceKind.Incident, incident.Id, NibrsReportType.GroupAIncident,
            NibrsReportSources.Assess(incident, context), state,
            // An incident's not-reported reasons are its own (voided, a draft, no Group A offense). Which segment changed says
            // nothing of the property's values, so only the fingerprint asks for property.read.
            new NibrsReportDisclosure(Fingerprint: full && NibrsReportCommandSupport.OpensProperty(context, db.Access), ReasonDetail: true,
                Arrestees: full));
        // The last submission that carried it (roadmap 1.15): for the reader nibrs.report's scope reaches it for, as the
        // submission's items are (not for a release copy or a print, which read the segments as recorded and no status), with the state's results reduced as those items reduce them (by the arrests and citations
        // the item was written from, and property.read).
        if (holdsReport && !request.AsRecorded)
        {
            reportStatus = reportStatus with
            {
                LastSubmission = await NibrsLastSubmissions.ForAsync(db, incident.JurisdictionId, NibrsReportSourceKind.Incident,
                    incident.Id, NibrsReportType.GroupAIncident, cancellationToken),
            };
        }

        // Not on a print, an export or a release copy: they say what the report holds, not how it was entered.
        var filled = request.AsRecorded ? null : await FilledAnswersAsync(incident, cancellationToken);

        return new IncidentNibrsDto(incident.Id, offenses, victims, offenders, findings, charges, administrative,
            NibrsArresteeViews.ForIncident(context.ArresteeList, reader), texas, reportStatus, property, filled)
        {
            FilledChargeIds = request.AsRecorded
                ? []
                : [.. (await FilledChargeIdsAsync(incident, cancellationToken)).Where(id => charges.Any(c => c.ChargeId == id))],
        };
    }

    private async Task<IReadOnlyList<Guid>> FilledChargeIdsAsync(Incident incident, CancellationToken cancellationToken)
    {
        if (incident.Status != RecordStatus.Draft || incident.FilledAnswers.All(a => a.Answer != IncidentFilledAnswer.Charge))
            return [];
        var links = await db.IncidentChargeLinks.AsNoTracking()
            .Where(l => l.IncidentId == incident.Id).Select(l => new { l.Id, l.ChargeId }).ToListAsync(cancellationToken);
        return [.. links.Where(l => incident.IsUntouchedChargeOfType(l.Id, l.ChargeId)).Select(l => l.ChargeId).Order()];
    }

    private async Task<IncidentFilledAnswersDto?> FilledAnswersAsync(Incident incident, CancellationToken cancellationToken)
    {
        var answers = incident.FilledAnswers
            .Where(a => a.Answer != IncidentFilledAnswer.Charge)
            .OrderBy(a => a.FilledOnUtc).ThenBy(a => a.Answer, StringComparer.Ordinal).ThenBy(a => a.EntryId)
            .Select(a => new IncidentFilledAnswerDto(a.Answer, a.EntryId == incident.Id ? null : a.EntryId, a.Kind.ToString()))
            .ToList();
        if (answers.Count == 0)
            return null;
        if (incident.StateAnswersCheckedOnUtc is not { } on || incident.StateAnswersCheckedByUserId is not { } by)
            return new IncidentFilledAnswersDto(answers);

        // A name only, of a user in the jurisdiction: never the e-mail address a user without a name falls back to.
        var named = await users.GetNamesInJurisdictionAsync([by], incident.JurisdictionId, cancellationToken);
        return new IncidentFilledAnswersDto(answers, on, named.GetValueOrDefault(by, "Unknown user"),
            incident.CreatedBy == by ? IncidentFilledAnswersDto.ByWhoEntered
            : incident.Reviews.Any(r => r.SubmittedByUserId == by) ? IncidentFilledAnswersDto.BySubmitting
            : IncidentFilledAnswersDto.ByOpening);
    }

    private static string Period(IncidentChargeNibrs charge) => (charge.EffectiveFrom, charge.EffectiveTo) switch
    {
        ({ } from, { } to) => $"in effect from {from:yyyy-MM-dd} to {to:yyyy-MM-dd}",
        ({ } from, null) => $"in effect from {from:yyyy-MM-dd}",
        (null, { } to) => $"in effect until {to:yyyy-MM-dd}",
        _ => "always in effect",
    };

    /// <summary>
    /// Segments of one kind whose names are now the same person, because one of the names was
    /// merged into the other after both were linked. A name merge leaves such a segment on the
    /// retired name rather than list the survivor twice, so the incident would report one person as
    /// two victims (or offenders). This is an RMS check, not an FBI edit, so it has no error number. An organization
    /// victim (roadmap 1.13, D17; <paramref name="organizations"/>, by segment id) is said as one.
    /// </summary>
    private static IEnumerable<NibrsFinding> SamePersonFindings(
        string segment,
        IEnumerable<(Guid Id, string Label, Guid? NameId)> items,
        IReadOnlyDictionary<Guid, (Guid Id, long Number)> survivors,
        Func<Guid, long?> numberOf,
        bool showNumbers,
        Func<Guid, bool> hidden,
        IReadOnlySet<Guid> organizations)
    {
        var linked = items.Where(i => i.NameId is not null).ToList();
        Guid Person(Guid nameId) => survivors.TryGetValue(nameId, out var s) ? s.Id : nameId;

        foreach (var item in linked.Where(i => survivors.ContainsKey(i.NameId!.Value)))
        {
            var survivor = survivors[item.NameId!.Value];
            var others = linked
                .Where(o => o.Id != item.Id && Person(o.NameId!.Value) == survivor.Id)
                .Select(o => o.Label)
                .ToList();
            if (others.Count == 0)
                continue;

            var kind = segment.ToLowerInvariant();
            yield return new NibrsFinding(
                string.Empty,
                NibrsFindingSeverity.Warning,
                segment,
                item.Id,
                $"{segment} {item.Label}",
                // The name records' numbers are name index data, as NameOf decides: not for a reader without name.read.
                (showNumbers && !hidden(item.NameId!.Value)
                    ? $"Linked to name No. {numberOf(item.NameId!.Value)}, which was merged into No. {survivor.Number}. "
                    : "Linked to a name that was merged into another. ")
                + (organizations.Contains(item.Id)
                    ? $"{segment} {string.Join(", ", others)} is the same organization, so this incident may report it twice. "
                      + $"Remove one {kind}, or link it to the right organization."
                    : $"{segment} {string.Join(", ", others)} is the same person, so this incident may report them twice. "
                      + $"Remove one {kind}, or link it to the right person."));
        }
    }
}
