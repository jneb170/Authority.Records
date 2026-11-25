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
            // Before the oldest DPS list loaded there is nothing better than that list, so an older
            // offense date is served from it rather than from agency rows alone.
            var oldest = await catalog
                .Where(c => c.EffectiveFrom != null)
                .MinAsync(c => c.EffectiveFrom, cancellationToken);
            var on = oldest is { } o && requested < o ? o : requested;

            query = query.Where(c => (c.EffectiveFrom == null || c.EffectiveFrom <= on) &&
                                     (c.EffectiveTo == null || c.EffectiveTo >= on));
        }
        else if (!request.IncludeHistorical)
            query = query.Where(c => c.EffectiveTo == null);

        var term = request.Term?.Trim() ?? string.Empty;
        var statute = StatuteTerm().Match(term);
        if (statute.Success)
        {
            // "PC 30.02" or "HSC 481.121(b)": statute abbreviation plus the start of the section.
            var code = statute.Groups["code"].Value.ToUpperInvariant();
            var section = $"{statute.Groups["section"].Value}%";
            var byStatute = query.Where(c => c.StatuteCode == code && EF.Functions.Like(c.StatuteCitation!, section));
            if (await byStatute.AnyAsync(cancellationToken))
                return await ToListAsync(byStatute, cancellationToken);
        }

        foreach (var word in term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = $"%{EscapeLike(word)}%";
            query = query.Where(c =>
                EF.Functions.Like(c.OffenseName, pattern, "\\") ||
                EF.Functions.Like(c.UcrCode, pattern, "\\") ||
                EF.Functions.Like(c.ChargeLevel, pattern, "\\") ||
                EF.Functions.Like(c.CrimeAgainst, pattern, "\\") ||
                (c.StatuteCitation != null && EF.Functions.Like(c.StatuteCitation, pattern, "\\")) ||
                (c.DpsOffenseCode != null && EF.Functions.Like(c.DpsOffenseCode, pattern, "\\")) ||
                (c.NibrsCandidateCodes != null && EF.Functions.Like(c.NibrsCandidateCodes, pattern, "\\")));
        }

        return await ToListAsync(query, cancellationToken);
    }

    private static async Task<IReadOnlyList<ChargeDto>> ToListAsync(IQueryable<Domain.Entities.Charge> query, CancellationToken cancellationToken)
    {
        var charges = await query
            .OrderBy(c => c.OffenseName)
            .ThenBy(c => c.UcrCode)
            .ThenBy(c => c.DpsOffenseCode)
            .ThenByDescending(c => c.EffectiveFrom)
            .Take(MaxResults)
            .ToListAsync(cancellationToken);

        return charges.Select(c => c.ToDto()).ToList();
    }

    /// <summary>Literal search: "<$100" must not treat % or _ as wildcards.</summary>
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    [GeneratedRegex(@"^(?<code>[A-Za-z]{2,4})\s+(?<section>\d+[A-Za-z]?\.[\w().\-]*)$")]
    private static partial Regex StatuteTerm();
}
