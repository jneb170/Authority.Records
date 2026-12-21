using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Arrestees;

/// <summary>
/// What an arrest or citation suggests for its NIBRS arrestee fields (roadmap 1.2, "Prefill"): DE 43
/// from the arrest type through <see cref="NibrsArrestTypeMap"/>, DE 45 when the linked charges come
/// to exactly one reportable code, and DE 47 to 50 from the person as arrested or cited.
/// </summary>
/// <param name="ArrestOffenseCandidates">Every reportable code the charges map to, for the screen to offer.</param>
public sealed record NibrsArresteeSource(
    string? TypeOfArrest,
    string? ArrestOffenseCode,
    IReadOnlyList<string> ArrestOffenseCandidates,
    string? Age,
    string? Sex,
    string? Race,
    string? Ethnicity)
{
    public static NibrsArresteeSource None { get; } = new(null, null, [], null, null, null, null);
}

/// <summary>Reads <see cref="NibrsArresteeSource"/> and fills arrestee fields from it.</summary>
public static class NibrsArresteeSources
{
    /// <summary>
    /// The arrest's suggestions as the record stands in this context: its name snapshot (tracked
    /// changes included) or else its linked name, its arrest type and its charges. For a caller who
    /// may not read names (roadmap 1.3) nothing comes from the name index: the snapshot's age, sex and
    /// race (the arrest's own record of the person, which it shows such a caller) but not its ethnicity
    /// (see <see cref="DescriptorsAsync"/>), and no descriptor at all without a snapshot. So no save copies name data for them, and the refill
    /// still keeps a followed age in step with the arrest date.
    /// <paramref name="chargeIds"/> overrides the stored charge links when a save is changing them.
    /// </summary>
    public static async Task<NibrsArresteeSource> ForArrestAsync(
        IApplicationDbContext db, Arrest arrest, AgencyNibrsSettings settings, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? chargeIds = null)
    {
        var snapshot = db.ArrestNameSnapshots.Local.FirstOrDefault(s => s.ArrestId == arrest.Id)
                       ?? await db.ArrestNameSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.ArrestId == arrest.Id, cancellationToken);
        chargeIds ??= await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id).Select(l => l.ChargeId).ToListAsync(cancellationToken);

        string? type = null;
        if (arrest.ArrestTypeId is { } typeId)
        {
            var value = await db.PicklistItems.AsNoTracking().Where(p => p.Id == typeId).Select(p => p.Value).FirstOrDefaultAsync(cancellationToken);
            type = settings.ArrestTypeMap.CodeFor(value);
        }

        var date = NibrsArresteeLoader.LocalDate(arrest, settings);
        // No person linked: no descriptors, even from a snapshot left by an earlier person. Without name.read, nothing
        // from the name index (NameIndexed): the snapshot's own descriptors, which the arrest shows such a reader.
        var names = db.Access.CanReadNames;
        var person = arrest.NameId is null ? Nobody : snapshot is not null
            ? await DescriptorsAsync(db, names ? snapshot.SourceNameId ?? arrest.NameId : null, snapshot.NameType, snapshot.SexId, snapshot.RaceId, snapshot.DateOfBirth, date, cancellationToken)
            : names ? await NameDescriptorsAsync(db, arrest.NameId, date, cancellationToken) : Nobody;
        var codes = await ChargeCodesAsync(db, chargeIds, cancellationToken);

        return new NibrsArresteeSource(type, codes.Count == 1 ? codes[0] : null, codes, person.Age, person.Sex, person.Race, person.Ethnicity);
    }

    /// <summary>As <see cref="ForArrestAsync"/>, for a citation's defendant and charges. DE 43 is always S.</summary>
    public static async Task<NibrsArresteeSource> ForCitationAsync(
        IApplicationDbContext db, Citation citation, AgencyNibrsSettings settings, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? chargeIds = null)
    {
        var snapshot = db.CitationNameSnapshots.Local.FirstOrDefault(s => s.CitationId == citation.Id)
                       ?? await db.CitationNameSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.CitationId == citation.Id, cancellationToken);
        chargeIds ??= await db.CitationChargeLinks.AsNoTracking().Where(l => l.CitationId == citation.Id).Select(l => l.ChargeId).ToListAsync(cancellationToken);

        var date = NibrsArresteeLoader.LocalDate(citation, settings);
        var names = db.Access.CanReadNames;
        var person = citation.DefendantNameId is null ? Nobody : snapshot is not null
            ? await DescriptorsAsync(db, names ? snapshot.SourceNameId ?? citation.DefendantNameId : null, snapshot.NameType, snapshot.SexId, snapshot.RaceId, snapshot.DateOfBirth, date, cancellationToken)
            : names ? await NameDescriptorsAsync(db, citation.DefendantNameId, date, cancellationToken) : Nobody;
        var codes = await ChargeCodesAsync(db, chargeIds, cancellationToken);

        return new NibrsArresteeSource(null, codes.Count == 1 ? codes[0] : null, codes, person.Age, person.Sex, person.Race, person.Ethnicity);
    }

    /// <summary>
    /// The arrestee fields with blanks filled from <paramref name="now"/>. When
    /// <paramref name="previous"/> is given (the record's person, type or charges are changing in this
    /// save), a field that still holds the previous suggestion came from it and takes the new one,
    /// blank when there is none (another person's age does not apply). What the officer entered
    /// otherwise is kept.
    /// </summary>
    public static NibrsArresteeDetails Fill(NibrsArresteeDetails entered, NibrsArresteeSource now, NibrsArresteeSource? previous = null) =>
        entered with
        {
            TypeOfArrest = Fill(entered.TypeOfArrest, now.TypeOfArrest, previous?.TypeOfArrest),
            // A DE 45 that is still one of the charges' codes stays, even if it came from the old single code.
            ArrestOffenseCode = entered.ArrestOffenseCode is { } code && now.ArrestOffenseCandidates.Contains(code.Trim().ToUpperInvariant())
                ? entered.ArrestOffenseCode
                : Fill(entered.ArrestOffenseCode, now.ArrestOffenseCode, previous?.ArrestOffenseCode),
            Age = Fill(entered.Age, now.Age, previous?.Age),
            Sex = Fill(entered.Sex, now.Sex, previous?.Sex),
            Race = Fill(entered.Race, now.Race, previous?.Race),
            Ethnicity = Fill(entered.Ethnicity, now.Ethnicity, previous?.Ethnicity),
        };

    private static string? Fill(string? entered, string? now, string? previous)
    {
        if (string.IsNullOrWhiteSpace(entered))
            return now;
        if (previous is not null && string.Equals(entered.Trim(), previous, StringComparison.OrdinalIgnoreCase))
            return now;
        return entered;
    }

    private sealed record Person(string? Age, string? Sex, string? Race, string? Ethnicity);

    private static readonly Person Nobody = new(null, null, null, null);

    private static async Task<Person> NameDescriptorsAsync(IApplicationDbContext db, Guid? nameId, DateOnly onDate, CancellationToken cancellationToken)
    {
        if (nameId is not { } id)
            return Nobody;

        var name = await db.Names.AsNoTracking()
            .Where(n => n.Id == id)
            .Select(n => new { n.NameType, n.SexId, n.RaceId, n.DateOfBirth })
            .FirstOrDefaultAsync(cancellationToken);
        return name is null
            ? Nobody
            : await DescriptorsAsync(db, id, name.NameType, name.SexId, name.RaceId, name.DateOfBirth, onDate, cancellationToken);
    }

    /// <summary>
    /// The person's descriptors as NIBRS codes: age on the arrest date (no infant codes for an
    /// arrestee) and sex and race when they are valid NIBRS codes (stored as NCIC codes, the same
    /// letters). The ethnicity comes from the linked name, not the snapshot: the snapshot has held one only since the
    /// citation race-or-ethnicity PR, which left the NIBRS arrestee answers as they were
    /// (<c>Documents/specs/citation-race-or-ethnicity.md</c>, decision 3). Whether the suggestion should follow the
    /// snapshot's ethnicity, as it follows its race, is the owner's call.
    /// </summary>
    private static async Task<Person> DescriptorsAsync(
        IApplicationDbContext db, Guid? nameId, string nameType, Guid? sexId, Guid? raceId, DateTime? dateOfBirth, DateOnly onDate,
        CancellationToken cancellationToken)
    {
        if (nameType != NameTypes.Person)
            return Nobody;

        Guid? ethnicityId = nameId is { } id
            ? await db.Names.AsNoTracking().Where(n => n.Id == id).Select(n => n.EthnicityId).FirstOrDefaultAsync(cancellationToken)
            : null;

        var ids = new[] { sexId, raceId, ethnicityId }.OfType<Guid>().ToList();
        var values = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.PicklistItems.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Value, cancellationToken);

        string? Code(Guid? key, NibrsCodeList list) =>
            key is { } k && values.TryGetValue(k, out var value) && list.Contains(value) ? value : null;

        var age = dateOfBirth is { } dob
            ? NibrsAge.FromDateOfBirth(dob, onDate.ToDateTime(TimeOnly.MinValue), allowInfantCodes: false)?.Value
            : null;

        return new Person(age, Code(sexId, NibrsCodes.Sex), Code(raceId, NibrsCodes.Race), Code(ethnicityId, NibrsCodes.Ethnicity));
    }

    private static async Task<IReadOnlyList<string>> ChargeCodesAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken)
    {
        if (chargeIds.Count == 0)
            return [];

        var charges = await db.Charges.AsNoTracking()
            .Where(c => chargeIds.Contains(c.Id))
            .Select(c => new { c.NibrsMappingKind, c.NibrsCandidateCodes, c.UcrCode })
            .ToListAsync(cancellationToken);
        return NibrsArresteeLoader.ReportableCodes(charges.SelectMany(c => NibrsArresteeLoader.MappedCodes(c.NibrsMappingKind, c.NibrsCandidateCodes, c.UcrCode)));
    }
}

/// <summary>
/// Keeps an arrest's or citation's NIBRS arrestee fields in step when its page is saved (roadmap
/// 1.2, "Prefill"): captured before the save changes the person, the arrest type or the charges,
/// applied after, so blank fields take the record's suggestions and fields that still hold the old
/// suggestion take the new one. What the officer entered is kept. The change raises the record's
/// NIBRS event, so the audit trail shows it.
/// </summary>
/// <remarks>The suggestions hold nothing from the name index for a saving user who may not read names
/// (<see cref="NibrsArresteeSources.ForArrestAsync"/>), so a save never copies name data for them.
/// </remarks>
public sealed class NibrsArresteeRefill
{
    private readonly AgencyNibrsSettings _settings;
    private readonly NibrsArresteeSource _before;

    private NibrsArresteeRefill(AgencyNibrsSettings settings, NibrsArresteeSource before)
    {
        _settings = settings;
        _before = before;
    }

    public static async Task<NibrsArresteeRefill> CaptureAsync(IApplicationDbContext db, Arrest arrest, CancellationToken cancellationToken)
    {
        var settings = await AgencyNibrsSettings.GetAsync(db, arrest.AgencyId, cancellationToken);
        return new NibrsArresteeRefill(settings, await NibrsArresteeSources.ForArrestAsync(db, arrest, settings, cancellationToken));
    }

    public static async Task<NibrsArresteeRefill> CaptureAsync(IApplicationDbContext db, Citation citation, CancellationToken cancellationToken)
    {
        var settings = await AgencyNibrsSettings.GetAsync(db, citation.AgencyId, cancellationToken);
        return new NibrsArresteeRefill(settings, await NibrsArresteeSources.ForCitationAsync(db, citation, settings, cancellationToken));
    }

    /// <param name="chargeIdsToAdd">Charges this save links, not yet saved.</param>
    /// <param name="chargeIdsToRemove">Charges this save unlinks, not yet saved.</param>
    public async Task ApplyAsync(
        IApplicationDbContext db, Arrest arrest, IModificationContext context, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? chargeIdsToAdd = null, IReadOnlyCollection<Guid>? chargeIdsToRemove = null)
    {
        IReadOnlyCollection<Guid>? chargeIds = null;
        if (chargeIdsToAdd is { Count: > 0 } || chargeIdsToRemove is { Count: > 0 })
        {
            var stored = await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id).Select(l => l.ChargeId).ToListAsync(cancellationToken);
            chargeIds = stored.Except(chargeIdsToRemove ?? []).Union(chargeIdsToAdd ?? []).ToList();
        }

        var now = await NibrsArresteeSources.ForArrestAsync(db, arrest, _settings, cancellationToken, chargeIds);
        var current = arrest.NibrsArrestee;
        var filled = NibrsArresteeSources.Fill(current, now, _before);
        if (NibrsArresteeDetails.ChangedElements(current, filled).Count > 0)
            arrest.UpdateNibrsArrestee(filled, context);
    }

    /// <inheritdoc cref="ApplyAsync(IApplicationDbContext, Arrest, IModificationContext, CancellationToken, IReadOnlyCollection{Guid}?, IReadOnlyCollection{Guid}?)"/>
    public async Task ApplyAsync(
        IApplicationDbContext db, Citation citation, IModificationContext context, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? chargeIdsToAdd = null, IReadOnlyCollection<Guid>? chargeIdsToRemove = null)
    {
        IReadOnlyCollection<Guid>? chargeIds = null;
        if (chargeIdsToAdd is { Count: > 0 } || chargeIdsToRemove is { Count: > 0 })
        {
            var stored = await db.CitationChargeLinks.AsNoTracking().Where(l => l.CitationId == citation.Id).Select(l => l.ChargeId).ToListAsync(cancellationToken);
            chargeIds = stored.Except(chargeIdsToRemove ?? []).Union(chargeIdsToAdd ?? []).ToList();
        }

        var now = await NibrsArresteeSources.ForCitationAsync(db, citation, _settings, cancellationToken, chargeIds);
        var current = citation.NibrsArrestee;
        var filled = NibrsArresteeSources.Fill(current, now, _before);
        if (NibrsArresteeDetails.ChangedElements(current, filled).Count > 0)
            citation.UpdateNibrsArrestee(filled, context);
    }
}
