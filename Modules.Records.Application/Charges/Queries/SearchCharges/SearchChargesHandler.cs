using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Charges.Queries.SearchCharges;

public sealed partial class SearchChargesHandler : IRequestHandler<SearchChargesQuery, IReadOnlyList<ChargeDto>>
{
    public const int MaxResults = 100;

    /// <summary>
    /// For a picker, the places under <see cref="MaxResults"/> kept for rows that cite no statute when more rows that cite
    /// one match: enough for every such row a word like "theft" finds, while the rows with a statute keep the rest.
    /// </summary>
    public const int NoStatuteReserve = 20;

    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SearchChargesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<ChargeDto>> Handle(SearchChargesQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        // Charges are intentionally queried from the write model today.
        // They currently behave as reference/catalog data rather than read-model-driven workflow records.
        var catalog = _dbContext.Charges
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId);

        if (!request.IncludeOtherStates)
        {
            // Only the agency's own state's rows can be linked (ChargeAvailability), so pickers offer only those.
            var state = (await AgencyStateSettings.GetAsync(_dbContext, agencyId, cancellationToken)).State.Code;
            catalog = catalog.Where(c => c.State == state);
        }

        var query = catalog;

        if (!request.IncludeInactive)
            query = query.Where(c => c.IsActive);

        if (request.CitationEligibleOnly)
            query = query.Where(c => c.IsCitationEligible);

        if (request.EffectiveOn is { } requested)
        {
            // What the catalog knows of each period (specification 1.2, section 2A): before the first
            // state list loaded there is nothing better than that list, so an older offense date is
            // served from it; an agency-defined row's own statute dates still hold.
            var firstListDate = await ChargeEffectivePeriods.FirstListDateAsync(_dbContext, agencyId, cancellationToken);
            query = query.Where(ChargeEffectivePeriods.InEffectOn(requested, firstListDate));
        }
        else if (!request.IncludeHistorical)
            query = query.Where(c => c.EffectiveTo == null);

        var term = request.Term?.Trim() ?? string.Empty;
        var statute = StatuteTerm().Match(term);
        if (statute.Success)
        {
            // "PC 30.02" or "HSC 481.121(b)": statute abbreviation plus the start of the section.
            var code = statute.Groups["code"].Value.ToUpperInvariant();
            // The section is literal text: "30._2" must not match "30.02". Both sides are lower-cased so the
            // match ignores case on PostgreSQL as it does on SQLite (production-operations, postgresql.md).
            var section = $"{EscapeLike(LowerAscii(statute.Groups["section"].Value))}%";
            var byStatute = query.Where(c => c.StatuteCode == code &&
                                             EF.Functions.Like(c.StatuteCitation!.ToLower(), section, "\\"));
            if (await byStatute.AnyAsync(cancellationToken))
                return await ToListAsync(byStatute, request.StatuteFirst, cancellationToken);
        }

        foreach (var word in term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = $"%{EscapeLike(LowerAscii(word))}%";
            query = query.Where(c =>
                EF.Functions.Like(c.OffenseName.ToLower(), pattern, "\\") ||
                EF.Functions.Like(c.UcrCode.ToLower(), pattern, "\\") ||
                EF.Functions.Like(c.ChargeLevel.ToLower(), pattern, "\\") ||
                EF.Functions.Like(c.CrimeAgainst.ToLower(), pattern, "\\") ||
                (c.StatuteCitation != null && EF.Functions.Like(c.StatuteCitation.ToLower(), pattern, "\\")) ||
                (c.DpsOffenseCode != null && EF.Functions.Like(c.DpsOffenseCode.ToLower(), pattern, "\\")) ||
                (c.NibrsCandidateCodes != null && EF.Functions.Like(c.NibrsCandidateCodes.ToLower(), pattern, "\\")));
        }

        return await ToListAsync(query, request.StatuteFirst, cancellationToken);
    }

    private static async Task<IReadOnlyList<ChargeDto>> ToListAsync(
        IQueryable<Domain.Entities.Charge> query, bool statuteFirst, CancellationToken cancellationToken)
    {
        if (!statuteFirst)
            return await ByNameAsync(query, MaxResults, cancellationToken); // the admin catalog (SearchChargesQuery.StatuteFirst)

        // For a picker, the rows that cite a statute first, so "burglary" offers Burglary of Habitation (PC 30.02) above
        // the generic Burglary row a report would carry with no statute (ChargeStatutes), then the rows that cite none.
        // Those keep up to NoStatuteReserve places under the cap: "theft" matches more than MaxResults DPS rows with a
        // statute, and the rows without one include the only Class C theft codes (THEFT CLASS C, the seed's Theft Under
        // $100), which must stay reachable from the incident and arrest pickers.
        var cited = await ByNameAsync(query.Where(ChargeStatutes.Cited), MaxResults, cancellationToken);
        var notCited = await ByNameAsync(
            query.Where(ChargeStatutes.NotCited), MaxResults - Math.Min(cited.Count, MaxResults - NoStatuteReserve), cancellationToken);

        return cited.Take(MaxResults - notCited.Count).Concat(notCited).ToList();
    }

    private static async Task<List<ChargeDto>> ByNameAsync(
        IQueryable<Domain.Entities.Charge> query, int take, CancellationToken cancellationToken)
    {
        var charges = await query
            .OrderBy(c => c.OffenseName)
            .ThenBy(c => c.UcrCode)
            .ThenBy(c => c.DpsOffenseCode)
            .ThenByDescending(c => c.EffectiveFrom)
            .Take(take)
            .ToListAsync(cancellationToken);

        return charges.Select(c => c.ToDto()).ToList();
    }

    /// <summary>
    /// Lower-cases A to Z only, as SQLite's lower() does, so a term typed exactly as stored still matches a name
    /// with a letter such as Ñ (SQLite leaves it upper-case in lower(OffenseName)).
    /// </summary>
    private static string LowerAscii(string value) =>
        string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = source[i] is >= 'A' and <= 'Z' ? (char)(source[i] + 32) : source[i];
        });

    /// <summary>Literal search: "<$100" must not treat % or _ as wildcards.</summary>
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    [GeneratedRegex(@"^(?<code>[A-Za-z]{2,4})\s+(?<section>\d+[A-Za-z]?\.[\w().\-]*)$")]
    private static partial Regex StatuteTerm();
}
