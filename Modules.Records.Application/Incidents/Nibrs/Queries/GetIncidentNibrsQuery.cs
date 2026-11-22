using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Queries;

/// <summary>The incident's NIBRS offense, victim and offender segments, the problems the NIBRS check finds, and what the linked charges suggest.</summary>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetIncidentNibrsQuery(Guid IncidentId) : IRequest<IncidentNibrsDto>;

public sealed record IncidentNibrsDto(
    Guid IncidentId,
    IReadOnlyList<IncidentOffenseDto> Offenses,
    IReadOnlyList<IncidentVictimDto> Victims,
    IReadOnlyList<IncidentOffenderDto> Offenders,
    IReadOnlyList<NibrsFinding> Findings,
    IReadOnlyList<IncidentChargeNibrs> Charges)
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
                .Select(n => new { n.Id, n.RecordNumber, n.LastOrBusinessName, n.FirstName })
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

        return new IncidentNibrsDto(incident.Id, offenses, victims, offenders, NibrsIncidentCheck.Run(incident), charges);
    }
}
