using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.SearchEntries;

/// <summary>
/// What the agency set for finding a charge, beside what its state supplies (post-MVP item 11,
/// <c>Documents/specs/charge-search.md</c>): every shorthand, the state's and its own, and the charges it moved up. Each
/// line says how many charges the pickers would find by it today, so one that finds none is seen here and stays silent in
/// the pickers. Nothing here is a record, and no count of use is given.
/// </summary>
[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.Reference)]
public sealed record GetChargeSearchListQuery : IRequest<ChargeSearchListDto>;

/// <param name="HasSuppliedList">The agency's state has a supplied list of shorthand (Texas).</param>
/// <param name="TakesStateCodes">A shorthand may name a charge by the state's code (the DPS offense code in Texas); elsewhere only a statute.</param>
/// <param name="Shorthands">Every shorthand, in the supplied order and then the agency's own by their words.</param>
/// <param name="MovedUp">The charges the agency moved up, first place first.</param>
public sealed record ChargeSearchListDto(
    bool HasSuppliedList,
    bool TakesStateCodes,
    IReadOnlyList<ChargeShorthandDto> Shorthands,
    IReadOnlyList<MovedUpChargeDto> MovedUp);

/// <param name="EntryId">The agency's line for these words; null for a supplied shorthand it left as it is.</param>
/// <param name="Finds">What the words find now, as typed ("22990011", "PC 30.04"); empty when switched off with no meaning of its own.</param>
/// <param name="Source"><see cref="ChargeShorthandSources"/>: supplied, a supplied one the agency changed, or the agency's own.</param>
/// <param name="SuppliedFinds">What the supplied shorthand of these words finds, where there is one.</param>
/// <param name="ChargesFound">How many charges the pickers find by it today, or would if a supplied one were on again; 0 for one that is on means it finds no charge.</param>
/// <param name="FirstFound">The first of them, as the pickers name it.</param>
public sealed record ChargeShorthandDto(
    Guid? EntryId,
    string Words,
    IReadOnlyList<string> Finds,
    bool IsEnabled,
    string Source,
    IReadOnlyList<string>? SuppliedFinds,
    int ChargesFound,
    string? FirstFound);

public static class ChargeShorthandSources
{
    public const string Supplied = "supplied";
    public const string Changed = "changed";
    public const string Own = "own";
}

/// <param name="Statute">"PC 30.04(d)", or null for a charge with none.</param>
/// <param name="StateCode">The state's code for the charge, where it has one.</param>
/// <param name="ChargeId">The catalog row the pickers offer for it today; null when none is: the charge is switched off, or no longer in the catalog.</param>
public sealed record MovedUpChargeDto(Guid EntryId, int Place, string OffenseName, string? Statute, string? StateCode, Guid? ChargeId);

public sealed class GetChargeSearchListHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetChargeSearchListQuery, ChargeSearchListDto>
{
    public async Task<ChargeSearchListDto> Handle(GetChargeSearchListQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;
        var profile = state.ChargeSearch;

        // What a picker offers with no offense date: the agency's own state's rows that are on and current.
        var catalog = await db.Charges.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.State == state.Code && c.IsActive && c.EffectiveTo == null)
            .Select(c => new CatalogRow(c.Id, c.OffenseName, c.StatuteCode, c.StatuteCitation, c.DpsOffenseCode))
            .ToListAsync(cancellationToken);
        var entries = await db.ChargeSearchEntries.AsNoTracking().Where(e => e.AgencyId == agencyId).ToListAsync(cancellationToken);
        var own = entries.Where(e => e.Kind == ChargeSearchEntryKind.Shorthand).ToDictionary(e => e.Key, StringComparer.Ordinal);

        var shorthands = new List<ChargeShorthandDto>();
        foreach (var supplied in profile.Shorthands)
        {
            var suppliedFinds = supplied.Finds.Select(f => f.ToString()).ToList();
            if (own.Remove(ChargeShorthand.Normalize(supplied.Words), out var line))
                shorthands.Add(Line(line, ChargeShorthandSources.Changed, suppliedFinds, supplied.Finds, catalog, profile));
            else
                shorthands.Add(Line(null, supplied.Words, supplied.Finds, true, ChargeShorthandSources.Supplied, suppliedFinds, catalog, profile));
        }
        shorthands.AddRange(own.Values
            .OrderBy(e => e.Words, StringComparer.OrdinalIgnoreCase)
            .Select(e => Line(e, ChargeShorthandSources.Own, null, null, catalog, profile)));

        var movedUp = entries
            .Where(e => e.Kind == ChargeSearchEntryKind.MovedUp)
            .OrderBy(e => e.Place)
            .ThenBy(e => e.Key, StringComparer.Ordinal)
            .Select(e => new MovedUpChargeDto(
                e.Id, e.Place, e.OffenseName, DTOs.ChargeLabels.AsStored(e.StatuteCode, e.StatuteCitation), e.StateCode,
                catalog.FirstOrDefault(c => c.Key == e.Key)?.Id))
            .ToList();

        return new ChargeSearchListDto(!profile.IsEmpty, state.HasDpsOffenseCodeList, shorthands, movedUp);
    }

    /// <summary>
    /// An agency's line. One that is only switched off finds nothing of its own (<see cref="ChargeShorthandDto.Finds"/> is
    /// empty, and removing it puts the supplied one back), and is counted by what the supplied shorthand finds, so whoever
    /// switches it back on knows what returns.
    /// </summary>
    private static ChargeShorthandDto Line(
        ChargeSearchEntry entry, string source, IReadOnlyList<string>? suppliedFinds, IReadOnlyList<ChargeTarget>? supplied,
        IReadOnlyList<CatalogRow> catalog, ChargeSearchProfile profile)
    {
        var finds = entry.FindList;
        return Line(entry.Id, entry.Words, finds, entry.IsEnabled, source, suppliedFinds, catalog, profile, finds.Count > 0 ? null : supplied);
    }

    private static ChargeShorthandDto Line(
        Guid? entryId, string words, IReadOnlyList<ChargeTarget> finds, bool isEnabled, string source, IReadOnlyList<string>? suppliedFinds,
        IReadOnlyList<CatalogRow> catalog, ChargeSearchProfile profile, IReadOnlyList<ChargeTarget>? countedBy = null)
    {
        var found = catalog
            .Select(c => (Row: c, Order: Order(countedBy ?? finds, c)))
            .Where(c => c.Order is not null)
            .OrderBy(c => c.Order)
            .ThenBy(c => c.Row.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => c.Row)
            .ToList();
        var first = found.FirstOrDefault();
        return new ChargeShorthandDto(
            entryId, words, finds.Select(f => f.ToString()).ToList(), isEnabled, source, suppliedFinds, found.Count,
            first is null ? null : first.StateCode is { Length: > 0 } code && profile.ReadableNames.TryGetValue(code, out var readable) ? readable : first.Name);
    }

    private static int? Order(IReadOnlyList<ChargeTarget> finds, CatalogRow row)
    {
        for (var i = 0; i < finds.Count; i++)
        {
            if (finds[i].Fit(row.StateCode, row.StatuteCode, row.StatuteCitation) is { } fit)
                return i * 2 + fit;
        }
        return null;
    }

    private sealed record CatalogRow(Guid Id, string Name, string? StatuteCode, string? StatuteCitation, string? StateCode)
    {
        public string Key { get; } = ChargeKey.Of(StateCode, StatuteCode, StatuteCitation, Name);
    }
}
