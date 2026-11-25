using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations;

/// <summary>
/// The statute a citation's linked charges give, for a citation whose own section is blank: the Texas
/// citation prints it in the "Sec." blank, and the issue rule's <c>ViolationStatute</c> element counts it
/// (see <see cref="CitationIssueReadiness.FactsRows"/>).
/// <para>
/// A linked charge gives a statute when its catalog row has a section (<see cref="Charge.StatuteCitation"/>)
/// and is not one of the DPS list's generic Class C rows (statute <see cref="GenericStatuteCode"/>, section
/// "CLASS C"), which name no section. Which box it marks:
/// <list type="bullet">
/// <item><b>State Statute</b> when the row comes from the DPS offense code list, which lists only state
/// statutes, or is an agency-defined row whose statute code is one the DPS list uses (PC, TRC, HSC and so
/// on).</item>
/// <item>Neither, otherwise. The charge catalog has no attribute that says a row is a local ordinance
/// (agency-defined rows hold both ordinances and state offenses the DPS list leaves out), so a box is not
/// guessed. The section still prints; the officer's own box, if ticked, marks the form.</item>
/// </list>
/// </para>
/// </summary>
internal static class CitationChargeStatutes
{
    /// <summary>The DPS list's statute code on its generic Class C rows ("23999999 THEFT CLASS C" and so on).</summary>
    public const string GenericStatuteCode = "X";

    /// <summary>Catalog rows that give a statute and section.</summary>
    public static IQueryable<Charge> GivingStatute(IApplicationDbContext db) =>
        db.Charges.Where(ch => !string.IsNullOrWhiteSpace(ch.StatuteCitation) && ch.StatuteCode != GenericStatuteCode);

    /// <summary>Rows of <see cref="GivingStatute"/> known to cite a state statute.</summary>
    public static IQueryable<Charge> GivingStateStatute(IApplicationDbContext db)
    {
        var dpsStatuteCodes = db.Charges
            .Where(d => d.DpsListVersion != null && d.StatuteCode != null && d.StatuteCode != GenericStatuteCode)
            .Select(d => d.StatuteCode);
        return GivingStatute(db).Where(ch => ch.DpsListVersion != null || (ch.StatuteCode != null && dpsStatuteCodes.Contains(ch.StatuteCode)));
    }

    /// <summary>Ids of citations with a linked charge that gives a statute.</summary>
    public static IQueryable<Guid> CitationsWithChargeStatute(IApplicationDbContext db) =>
        from link in db.CitationChargeLinks
        join charge in GivingStatute(db) on link.ChargeId equals charge.Id
        select link.CitationId;

    /// <summary>Ids of citations with a linked charge that gives a state statute.</summary>
    public static IQueryable<Guid> CitationsWithChargeStateStatute(IApplicationDbContext db) =>
        from link in db.CitationChargeLinks
        join charge in GivingStateStatute(db) on link.ChargeId equals charge.Id
        select link.CitationId;

    /// <summary>
    /// The statute the citation's linked charges give, or null when none does. Several charges print
    /// together, in offense name order, separated by semicolons.
    /// </summary>
    public static async Task<CitationChargeStatuteDto?> LoadAsync(IApplicationDbContext db, Guid citationId, CancellationToken cancellationToken)
    {
        var stateIds = GivingStateStatute(db).Select(ch => ch.Id);
        var rows = await (
                from link in db.CitationChargeLinks.AsNoTracking()
                where link.CitationId == citationId
                join charge in GivingStatute(db).AsNoTracking() on link.ChargeId equals charge.Id
                orderby charge.OffenseName, charge.StatuteCitation
                select new { charge.StatuteCode, charge.StatuteCitation, IsState = stateIds.Contains(charge.Id) })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return null;

        var text = string.Join("; ", rows
            .Select(r => ChargeLabels.Statute(r.StatuteCode, r.StatuteCitation))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase));
        return new CitationChargeStatuteDto(text, IsStateStatute: rows.Any(r => r.IsState));
    }
}
