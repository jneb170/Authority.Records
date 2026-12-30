using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.EntryTypes;

/// <summary>Whether a type's charge is offered to an officer today, and if not, why.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EntryTypeChargeStatus>))]
public enum EntryTypeChargeStatus
{
    /// <summary>Active, of the agency's state and in effect today: the entry list has it.</summary>
    Offered,

    /// <summary>Switched off in the agency's catalog.</summary>
    SwitchedOff,

    /// <summary>Not in effect today.</summary>
    NotInEffect,

    /// <summary>It follows another state's law than the agency's state now.</summary>
    OtherState,

    /// <summary>Not in the agency's catalog: removed from it, or a default's offense code the catalog does not have (yet).</summary>
    NotInCatalog,
}

/// <summary>
/// One charge of a type as its administrators see it (roadmap 4.13, entry by type, E3 and E4): the catalog's row where there is
/// one, whether an officer is offered it today, and whether the state report would not take it for the type's pattern.
/// </summary>
/// <param name="Id">The charge in the agency's catalog; null where a default's offense code is not in the catalog.</param>
/// <param name="DpsOffenseCode">The state's offense code where the charge has one, or the default's code that was looked up.</param>
/// <param name="Name">The catalog's name of the offense; null where it is not in the catalog.</param>
/// <param name="OutsidePattern">
/// The charge's NIBRS codes are known and hold none of the pattern's (E3): chosen on the entry page, it fills in no offense.
/// </param>
public sealed record EntryTypeChargeDto(
    Guid? Id, string? DpsOffenseCode, string? Name, string? Statute, string? Level, EntryTypeChargeStatus Status, bool OutsidePattern);

/// <summary>
/// A type's charges read against the agency's catalog as it is now (E3, E4). A type that follows its state's usual charges names
/// offense codes, looked up here each time, so a Texas agency's defaults name their charges once its DPS list is loaded and no
/// code is looked up for another state's agency. A charge that is off, out of effect, of another state or gone from the catalog
/// is never an error: the administrators' list says so, and the entry list leaves it out.
/// </summary>
internal sealed class EntryTypeCharges
{
    private readonly StateProfile _state;
    private readonly DateOnly _today;
    private readonly DateOnly? _firstListDate;
    private readonly Dictionary<Guid, Charge> _byId;
    private readonly ILookup<string, Charge> _byCode;

    private EntryTypeCharges(StateProfile state, DateOnly today, DateOnly? firstListDate, IReadOnlyCollection<Charge> charges)
    {
        (_state, _today, _firstListDate) = (state, today, firstListDate);
        _byId = charges.ToDictionary(c => c.Id);
        _byCode = charges.Where(c => !string.IsNullOrEmpty(c.DpsOffenseCode)).ToLookup(c => c.DpsOffenseCode!, StringComparer.Ordinal);
    }

    public StateProfile State => _state;

    /// <summary>
    /// Reads what <paramref name="types"/> name from the catalog of <paramref name="agencyId"/>, in one query, and the charges
    /// of <paramref name="alsoIds"/> with them (the ones a save is about to choose).
    /// </summary>
    public static async Task<EntryTypeCharges> ReadAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<ReportEntryType> types, TimeProvider? clock, CancellationToken cancellationToken,
        IEnumerable<Guid>? alsoIds = null)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var state = settings.State;
        var today = Today(settings, clock);

        var ids = types.SelectMany(t => t.ChargeIdList).Concat(alsoIds ?? []).Distinct().ToList();
        var codes = types.Where(t => t.FollowsStateCharges).SelectMany(t => state.EntryTypeChargeCodes(t.Pattern)).Distinct().ToList();
        List<Charge> charges = [];
        if (ids.Count > 0 || codes.Count > 0)
        {
            // The agency's own catalog only (roadmap 1.3, D32). A row removed from it is not read, so it shows as not in the catalog.
            charges = await db.Charges.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && (ids.Contains(c.Id) || (c.DpsOffenseCode != null && codes.Contains(c.DpsOffenseCode))))
                .ToListAsync(cancellationToken);
        }
        var firstListDate = charges.Any(c => c.DpsListVersion is not null)
            ? await ChargeEffectivePeriods.FirstListDateAsync(db, agencyId, cancellationToken)
            : null;
        return new EntryTypeCharges(state, today, firstListDate, charges);
    }

    /// <summary>The agency's own calendar date now.</summary>
    public static DateOnly Today(AgencySettings settings, TimeProvider? clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId))));

    /// <summary>Every charge the type names, in its order, offered or not.</summary>
    public IReadOnlyList<EntryTypeChargeDto> Of(ReportEntryType type)
    {
        var pattern = EntryPatterns.Get(type.Pattern);
        if (!type.FollowsStateCharges)
            return [.. type.ChargeIdList.Select(id => OfId(id, pattern))];

        return [.. _state.EntryTypeChargeCodes(type.Pattern).Select(code =>
        {
            // The state's list keeps a superseded row of the same code beside the one in force: the one offered today is meant.
            var rows = _byCode[code].Where(c => c.IsOfferedIn(_state)).ToList();
            var charge = rows.FirstOrDefault(c => StatusOf(c) == EntryTypeChargeStatus.Offered)
                ?? rows.OrderByDescending(c => c.EffectiveFrom ?? DateOnly.MinValue).FirstOrDefault();
            return charge is null
                ? new EntryTypeChargeDto(null, code, null, null, null, EntryTypeChargeStatus.NotInCatalog, false)
                : Row(charge, pattern);
        })];
    }

    /// <summary>One charge by its id, as a type on <paramref name="pattern"/> would name it.</summary>
    public EntryTypeChargeDto OfId(Guid id, EntryPattern pattern) =>
        _byId.TryGetValue(id, out var charge)
            ? Row(charge, pattern)
            : new EntryTypeChargeDto(id, null, null, null, null, EntryTypeChargeStatus.NotInCatalog, false);

    /// <summary>The charges of the type an officer is offered today, in its order.</summary>
    public IReadOnlyList<EntryTypeChargeDto> OfferedOf(ReportEntryType type) =>
        [.. Of(type).Where(c => c.Status == EntryTypeChargeStatus.Offered && c.Id is not null).DistinctBy(c => c.Id)];

    /// <summary>
    /// The charge the type puts on a report by itself (E3), or null: the only one it names, while an officer is offered it. A type
    /// that names two or more puts none on, also where one of them is offered today: a theft by value whose other levels are
    /// switched off is still the officer's to choose.
    /// </summary>
    public EntryTypeChargeDto? PutOnBy(ReportEntryType type) =>
        Of(type) is [{ Status: EntryTypeChargeStatus.Offered, Id: not null } only] ? only : null;

    /// <summary>The NIBRS codes a charge of the catalog is known to stand for, none where they are not known.</summary>
    public IReadOnlyList<string> NibrsCodesOf(Guid chargeId) => _byId.TryGetValue(chargeId, out var charge) ? NibrsCodesOf(charge) : [];

    private static List<string> NibrsCodesOf(Charge charge) =>
        [.. charge.NibrsCandidates.Append(charge.UcrCode).Select(c => c?.Trim().ToUpperInvariant() ?? string.Empty).Where(c => c.Length > 0).Distinct()];

    private EntryTypeChargeDto Row(Charge charge, EntryPattern pattern) =>
        new(charge.Id, charge.DpsOffenseCode, charge.OffenseName, charge.StatuteCitation, charge.ChargeLevel, StatusOf(charge),
            IsOutside(charge, pattern));

    private EntryTypeChargeStatus StatusOf(Charge charge) =>
        !charge.IsActive ? EntryTypeChargeStatus.SwitchedOff
        : !charge.IsOfferedIn(_state) ? EntryTypeChargeStatus.OtherState
        : !ChargeEffectivePeriods.IsEffectiveOn(charge, _firstListDate, _today) ? EntryTypeChargeStatus.NotInEffect
        : EntryTypeChargeStatus.Offered;

    /// <summary>
    /// Whether the charge's NIBRS codes are known and hold none of the pattern's (E3). A pattern that files no offense has none to
    /// hold, and a charge whose codes are not known is not warned about: the page fills in the pattern's own code, never a charge's.
    /// </summary>
    public static bool IsOutside(Charge charge, EntryPattern pattern)
    {
        if (!pattern.FilesAnOffense)
            return false;
        var known = NibrsCodesOf(charge);
        return known.Count > 0 && !known.Any(c => pattern.OffenseCodes.Contains(c, StringComparer.Ordinal));
    }
}
