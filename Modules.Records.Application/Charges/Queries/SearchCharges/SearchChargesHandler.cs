using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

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
    private readonly ChargeUseCache _uses;
    private readonly TimeProvider _clock;

    /// <param name="uses">
    /// The application's one cache of each agency's use of its charges. Left out, the handler works the use out for itself,
    /// as a test that builds one handler per search does.
    /// </param>
    public SearchChargesHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ChargeUseCache? uses = null, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _uses = uses ?? new ChargeUseCache();
        _clock = clock ?? TimeProvider.System;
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

        // The admin catalog needs the agency's settings only to leave other states' rows out; a picker also for the state's
        // list of shorthand and the agency's day.
        var settings = request.StatuteFirst || !request.IncludeOtherStates
            ? await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken)
            : null;
        if (!request.IncludeOtherStates)
        {
            // Only the agency's own state's rows can be linked (ChargeAvailability), so pickers offer only those.
            var state = settings!.State.Code;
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
        if (request.StatuteFirst)
            return await RankedAsync(query, term, agencyId, settings!, cancellationToken);

        // The admin catalog: its search and its order by name stay as they were.
        var statute = StatuteTerm().Match(term);
        if (statute.Success)
        {
            // "PC 30.02" or "HSC 481.121(b)": statute abbreviation plus the start of the section.
            var code = statute.Groups["code"].Value.ToUpperInvariant();
            // The section is literal text: "30._2" must not match "30.02". Both sides are lower-cased so the
            // match ignores case on PostgreSQL as it does on SQLite (production-operations, postgresql.md).
            var section = SearchText.StartsWith(LowerAscii(statute.Groups["section"].Value));
            var byStatute = query.Where(c => c.StatuteCode == code &&
                                             EF.Functions.Like(c.StatuteCitation!.ToLower(), section, SearchText.Escape));
            if (await byStatute.AnyAsync(cancellationToken))
                return await ByNameAsync(byStatute, MaxResults, cancellationToken);
        }

        foreach (var word in term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = SearchText.Contains(LowerAscii(word));
            query = query.Where(c =>
                EF.Functions.Like(c.OffenseName.ToLower(), pattern, SearchText.Escape) ||
                EF.Functions.Like(c.UcrCode.ToLower(), pattern, SearchText.Escape) ||
                EF.Functions.Like(c.ChargeLevel.ToLower(), pattern, SearchText.Escape) ||
                EF.Functions.Like(c.CrimeAgainst.ToLower(), pattern, SearchText.Escape) ||
                (c.StatuteCitation != null && EF.Functions.Like(c.StatuteCitation.ToLower(), pattern, SearchText.Escape)) ||
                (c.DpsOffenseCode != null && EF.Functions.Like(c.DpsOffenseCode.ToLower(), pattern, SearchText.Escape)) ||
                (c.NibrsCandidateCodes != null && EF.Functions.Like(c.NibrsCandidateCodes.ToLower(), pattern, SearchText.Escape)));
        }

        return await ByNameAsync(query, MaxResults, cancellationToken);
    }

    /// <summary>
    /// A picker's answer (post-MVP item 11): the rows the filters above left, read light and ranked in memory by
    /// <see cref="ChargeRanking"/> (an agency's catalog is under 3,000 rows), then the first <see cref="MaxResults"/> read
    /// whole. One read of the catalog whatever is typed, so no query per word; the agency's shorthand and the charges it
    /// moved up are one small read, and its use is worked out once a day (<see cref="ChargeUseCache"/>).
    /// </summary>
    private async Task<IReadOnlyList<ChargeDto>> RankedAsync(
        IQueryable<Charge> query, string term, Guid agencyId, AgencySettings settings, CancellationToken cancellationToken)
    {
        var rows = (await query
                .Select(c => new
                {
                    c.Id, c.OffenseName, c.StatuteCode, c.StatuteCitation, c.DpsOffenseCode, c.UcrCode, c.ChargeLevel, c.CrimeAgainst,
                    c.NibrsCandidateCodes,
                })
                .ToListAsync(cancellationToken))
            .Select(c => new ChargeRankRow(c.Id, c.OffenseName, c.StatuteCode, c.StatuteCitation, c.DpsOffenseCode,
                // Found by, never ordered by: ChargeRankRow.OtherText.
                string.Join('\n', c.UcrCode, c.ChargeLevel, c.CrimeAgainst, c.NibrsCandidateCodes)))
            .ToList();

        var profile = settings.State.ChargeSearch;
        var entries = await _dbContext.ChargeSearchEntries.AsNoTracking()
            .Where(e => e.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(_clock.GetUtcNow().UtcDateTime, zone));
        var uses = await _uses.GetAsync(agencyId, today,
            () => ChargeUse.StepsAsync(_dbContext, agencyId, today, zone, cancellationToken));

        // By place, and by key where two were moved up at the same moment and share one: as the Charges page lists them.
        var movedUp = entries
            .Where(e => e.Kind == ChargeSearchEntryKind.MovedUp)
            .OrderBy(e => e.Place)
            .ThenBy(e => e.Key, StringComparer.Ordinal)
            .Select((e, i) => (e.Key, Place: i + 1))
            .ToDictionary(e => e.Key, e => e.Place, StringComparer.Ordinal);

        var ranked = ChargeRanking.Rank(
            term, rows,
            new ChargeRankContext(
                profile,
                ChargeRankContext.InForce(profile, entries),
                movedUp,
                uses),
            MaxResults, NoStatuteReserve);

        var ids = ranked.Select(r => r.Id).ToList();
        var whole = await query.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        return ranked
            .Where(r => whole.ContainsKey(r.Id))
            .Select(r => whole[r.Id].ToDto() with
            {
                ReadableName = r.ReadableName,
                SuggestedForValue = r.SuggestedForValue,
                NotForValue = r.NotForValue,
                GradedByValue = r.GradedByValue,
            })
            .ToList();
    }

    private static async Task<List<ChargeDto>> ByNameAsync(
        IQueryable<Charge> query, int take, CancellationToken cancellationToken)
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

    [GeneratedRegex(@"^(?<code>[A-Za-z]{2,4})\s+(?<section>\d+[A-Za-z]?\.[\w().\-]*)$")]
    private static partial Regex StatuteTerm();
}
