using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Nibrs;

/// <summary>A charge linked to the incident and the NIBRS offenses its statute can be reported as.</summary>
/// <param name="GroupACandidates">The Group A codes an agency like this one can report for the charge.</param>
/// <param name="MappingText">The Texas UCR Offense Code Table's wording, when the charge came from it.</param>
/// <param name="MappedCodeCount">How many NIBRS codes the mapping names, of any group.</param>
/// <param name="EffectiveFrom">When the charge took effect, from the state's list; null when always.</param>
/// <param name="EffectiveTo">When it stopped being in effect; null while it is.</param>
/// <param name="StartKnown">Whether <paramref name="EffectiveFrom"/> is when the offense took effect, not only when the first list the agency imported did (<see cref="ChargeEffectivePeriods"/>).</param>
public sealed record IncidentChargeNibrs(
    Guid ChargeId,
    string OffenseName,
    string? StatuteCitation,
    NibrsMappingKind? MappingKind,
    IReadOnlyList<NibrsOffense> GroupACandidates,
    string? MappingText,
    int MappedCodeCount,
    DateOnly? EffectiveFrom = null,
    DateOnly? EffectiveTo = null,
    bool StartKnown = true)
{
    public bool IsEffectiveOn(DateOnly date) => ChargeEffectivePeriods.IsEffectiveOn(EffectiveFrom, EffectiveTo, StartKnown, date);

    /// <summary>
    /// The one Group A code the charge is reported as, when the mapping leaves no choice: a plain
    /// "reportable" mapping (or a legacy charge's UCR code) to a single Group A offense.
    /// </summary>
    public string? SingleGroupACode =>
        MappingKind is null or NibrsMappingKind.Reportable && MappedCodeCount == 1 && GroupACandidates.Count == 1
            ? GroupACandidates[0].Code
            : null;
}

public static class IncidentNibrsCharges
{
    /// <summary>The incident's linked charges with their NIBRS candidates, in the order they were linked.</summary>
    public static async Task<IReadOnlyList<IncidentChargeNibrs>> LinkedAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        var rows = await (
                from link in db.IncidentChargeLinks.AsNoTracking()
                where link.IncidentId == incidentId
                join charge in db.Charges.AsNoTracking() on link.ChargeId equals charge.Id
                orderby link.LinkedAtUtc
                select new { charge.Id, charge.AgencyId, charge.OffenseName, charge.StatuteCitation, charge.NibrsMappingKind, charge.NibrsCandidateCodes, charge.UcrCode, charge.NibrsMappingText, charge.EffectiveFrom, charge.EffectiveTo, charge.DpsListVersion })
            .ToListAsync(cancellationToken);

        var firstListDates = new Dictionary<Guid, DateOnly?>();
        foreach (var agencyId in rows.Where(r => r.DpsListVersion is not null).Select(r => r.AgencyId).Distinct())
            firstListDates[agencyId] = await ChargeEffectivePeriods.FirstListDateAsync(db, agencyId, cancellationToken);

        return rows.Select(r =>
        {
            string[] codes = r.NibrsMappingKind is null
                ? string.IsNullOrEmpty(r.UcrCode) ? [] : [r.UcrCode]
                : string.IsNullOrEmpty(r.NibrsCandidateCodes) ? [] : r.NibrsCandidateCodes.Split(',');

            var candidates = codes
                .Select(NibrsOffenses.Find)
                .OfType<NibrsOffense>()
                .Where(o => o.Group == NibrsOffenseGroup.GroupA && !o.FederalOnly)
                .DistinctBy(o => o.Code)
                .ToList();

            var startKnown = ChargeEffectivePeriods.StartKnown(r.DpsListVersion, r.EffectiveFrom, firstListDates.GetValueOrDefault(r.AgencyId));
            return new IncidentChargeNibrs(r.Id, r.OffenseName, r.StatuteCitation, r.NibrsMappingKind, candidates, r.NibrsMappingText, codes.Length,
                r.EffectiveFrom, r.EffectiveTo, startKnown);
        }).ToList();
    }
}
