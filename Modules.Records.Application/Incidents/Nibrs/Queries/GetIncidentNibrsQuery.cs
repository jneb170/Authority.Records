using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Queries;

/// <summary>The incident's NIBRS offense, victim and offender segments, the problems the NIBRS check finds, and what the linked charges suggest.</summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentNibrsQuery(Guid IncidentId) : IRequest<IncidentNibrsDto>;

public sealed record IncidentNibrsDto(
    Guid IncidentId,
    IReadOnlyList<IncidentOffenseDto> Offenses,
    IReadOnlyList<IncidentVictimDto> Victims,
    IReadOnlyList<IncidentOffenderDto> Offenders,
    IReadOnlyList<NibrsFinding> Findings,
    IReadOnlyList<IncidentChargeNibrs> Charges,
    IncidentNibrsAdministrativeDto Administrative)
{
    public int ErrorCount => Findings.Count(f => f.Severity == NibrsFindingSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == NibrsFindingSeverity.Warning);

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
/// The incident's Administrative Segment as reported (roadmap 1.2): the agency's ORI (DE 1) and
/// state, cargo theft (DE 2A), and the exceptional clearance (DE 4, DE 5).
/// </summary>
/// <param name="Ori">The agency's ORI, or null when it is not set.</param>
/// <param name="ReportsCargoTheft">The agency reports DE 2A (setting <c>NibrsReportsCargoTheft</c>).</param>
/// <param name="UsesCargoTheft">An offense on the incident is one DE 2A applies to, and the agency reports it.</param>
/// <param name="ExceptionalClearance">A to E, or null for N = Not Applicable.</param>
public sealed record IncidentNibrsAdministrativeDto(
    string? Ori,
    string StateCode,
    bool ReportsCargoTheft,
    bool UsesCargoTheft,
    bool? CargoTheft,
    string? ExceptionalClearance,
    DateOnly? ExceptionalClearanceDate)
{
    public string? ExceptionalClearanceLabel =>
        ExceptionalClearance is null ? null : NibrsCodes.ClearedExceptionally.Describe(ExceptionalClearance);
}

public sealed record IncidentOffenseDto(Guid Id, string OffenseCode, string OffenseName, string CrimeAgainst, IncidentOffenseDetails Details);

/// <param name="NameDisplay">"LAST, FIRST" of the linked name, or null.</param>
public sealed record IncidentVictimDto(
    Guid Id,
    int SequenceNumber,
    string SequenceLabel,
    string? NameDisplay,
    long? NameRecordNumber,
    IncidentVictimDetails Details);

public sealed record IncidentOffenderDto(
    Guid Id,
    int SequenceNumber,
    string SequenceLabel,
    bool IsUnknown,
    string? NameDisplay,
    long? NameRecordNumber,
    IncidentOffenderDetails Details);

public sealed class GetIncidentNibrsValidator : AbstractValidator<GetIncidentNibrsQuery>
{
    public GetIncidentNibrsValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class GetIncidentNibrsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetIncidentNibrsQuery, IncidentNibrsDto>
{
    public async Task<IncidentNibrsDto> Handle(GetIncidentNibrsQuery request, CancellationToken cancellationToken)
    {
        var incident = await db.Incidents.AsNoTracking()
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

        (string? Display, long? Number) NameOf(Guid? id) =>
            id is { } key && names.TryGetValue(key, out var n)
                ? (string.IsNullOrWhiteSpace(n.FirstName) ? n.LastOrBusinessName : $"{n.LastOrBusinessName}, {n.FirstName}", n.RecordNumber)
                : (null, null);

        var offenses = incident.Offenses
            .Select(o => new IncidentOffenseDto(o.Id, o.OffenseCode, o.Offense.Name, o.Offense.CrimeAgainst, o.Details))
            .ToList();

        var victims = incident.Victims.Select(v =>
        {
            var (display, number) = NameOf(v.NameId);
            return new IncidentVictimDto(v.Id, v.SequenceNumber, v.SequenceLabel, display, number, v.Details);
        }).ToList();

        var offenders = incident.Offenders.Select(o =>
        {
            var (display, number) = NameOf(o.NameId);
            return new IncidentOffenderDto(o.Id, o.SequenceNumber, o.SequenceLabel, o.IsUnknown, display, number, o.Details);
        }).ToList();

        var charges = await IncidentNibrsCharges.LinkedAsync(db, incident.Id, cancellationToken);

        // A merged name: the person each linked name now is, for the same-person check.
        var survivors = new Dictionary<Guid, (Guid Id, long Number)>();
        foreach (var (id, n) in names.Where(x => x.Value.MergedIntoNameId is not null))
        {
            if (await ActiveNames.FindAsync(db, id, incident.JurisdictionId, cancellationToken) is { } survivor)
                survivors[id] = (survivor.Id, survivor.RecordNumber);
        }

        var context = await IncidentNibrsContext.BuildAsync(db, incident, cancellationToken);
        var findings = NibrsIncidentCheck.Run(incident, context).ToList();
        if (survivors.Count > 0)
        {
            long? NumberOf(Guid id) => names.TryGetValue(id, out var n) ? n.RecordNumber : null;
            findings.AddRange(SamePersonFindings("Victim", incident.Victims.Select(v => (v.Id, v.SequenceLabel, v.NameId)), survivors, NumberOf));
            findings.AddRange(SamePersonFindings("Offender", incident.Offenders.Select(o => (o.Id, o.SequenceLabel, o.NameId)), survivors, NumberOf));
        }

        var administrative = new IncidentNibrsAdministrativeDto(
            context.Ori,
            context.State.Code,
            context.ReportsCargoTheft,
            context.ReportsCargoTheft && NibrsOffenseFields.UsesCargoTheft(incident.Offenses.Select(o => o.OffenseCode)),
            incident.CargoTheft,
            incident.ExceptionalClearance,
            incident.ExceptionalClearanceDate);

        return new IncidentNibrsDto(incident.Id, offenses, victims, offenders, findings, charges, administrative);
    }

    /// <summary>
    /// Segments of one kind whose names are now the same person, because one of the names was
    /// merged into the other after both were linked. A name merge leaves such a segment on the
    /// retired name rather than list the survivor twice, so the incident would report one person as
    /// two victims (or offenders). This is an RMS check, not an FBI edit, so it has no error number.
    /// </summary>
    private static IEnumerable<NibrsFinding> SamePersonFindings(
        string segment,
        IEnumerable<(Guid Id, string Label, Guid? NameId)> items,
        IReadOnlyDictionary<Guid, (Guid Id, long Number)> survivors,
        Func<Guid, long?> numberOf)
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
                $"Linked to name No. {numberOf(item.NameId!.Value)}, which was merged into No. {survivor.Number}. "
                + $"{segment} {string.Join(", ", others)} is the same person, so this incident may report them twice. "
                + $"Remove one {kind}, or link it to the right person.");
        }
    }
}
