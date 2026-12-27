using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>One of the agency's types, as an import compares it.</summary>
/// <param name="ChargeIds">The agency's charges for it; null while it follows its state's usual ones.</param>
internal sealed record StoredEntryType(
    string Key, string Name, string Hint, string Group, string Pattern, string? Kind, IReadOnlyList<string> OpenParts,
    bool SentencesStartNarrative, bool IsActive, int SortOrder, IReadOnlyList<Guid>? ChargeIds);

/// <summary>A row of the agency's charge catalog, as far as a file names a charge by it.</summary>
internal sealed record CatalogCharge(
    Guid Id, string? DpsOffenseCode, string? StatuteCode, string Name, string State, bool IsActive, DateOnly? EffectiveFrom, DateOnly? EffectiveTo);

/// <summary>A type the import adds or changes.</summary>
/// <param name="ChargeIds">The charges it has afterwards; null to follow its state's usual ones.</param>
internal sealed record EntryTypeChange(
    ImportRowKind Kind, string Key, EntryTypeContent Content, bool IsActive, int SortOrder, IReadOnlyList<Guid>? ChargeIds);

/// <summary>
/// The agency's "What happened?" list as the configuration file carries it (roadmap 4.13, entry by type, E6): the fourth
/// section, matched by each type's key. A charge means nothing to another agency by its id, so the file names it by its state
/// offense code, else by statute code and name, and the import finds it again in its own agency's catalog, of its own state.
/// One it does not find is left off and said so; the type is kept. A type the agency has that the file leaves out is left as it
/// is: a type is never deleted, and an import switches none off that the file does not name.
/// </summary>
internal sealed record ConfigurationEntryTypes(IReadOnlyList<StoredEntryType> Types, IReadOnlyList<CatalogCharge> Catalog)
{
    public static readonly ConfigurationEntryTypes None = new([], []);

    /// <summary>
    /// Reads the agency's types, and of its catalog the charges they name and those <paramref name="file"/> names (none for an
    /// export, which names only the agency's own).
    /// </summary>
    public static async Task<ConfigurationEntryTypes> ReadAsync(
        IApplicationDbContext db, Guid agencyId, AgencyConfigurationDocument? file, CancellationToken cancellationToken)
    {
        var types = (await db.ReportEntryTypes.AsNoTracking().Where(t => t.AgencyId == agencyId).ToListAsync(cancellationToken))
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => new StoredEntryType(
                t.Key, t.Name, t.Hint, t.Group, t.Pattern, t.Kind, t.OpenPartList, t.SentencesStartNarrative, t.IsActive, t.SortOrder,
                t.FollowsStateCharges ? null : t.ChargeIdList))
            .ToList();

        var named = (file?.EntryTypes ?? []).Where(t => t?.Charges is not null).SelectMany(t => t.Charges!).Where(c => c is not null).ToList();
        var ids = types.SelectMany(t => t.ChargeIds ?? []).Distinct().ToList();
        var codes = named.Select(c => c.DpsOffenseCode?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        var statutes = named.Select(c => c.StatuteCode?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        // A search that ignores case lower-cases both sides (PostgreSQL).
        var names = named.Where(c => string.IsNullOrWhiteSpace(c.DpsOffenseCode) && string.IsNullOrWhiteSpace(c.StatuteCode))
            .Select(c => c.Name?.Trim().ToLowerInvariant()).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        List<CatalogCharge> catalog = [];
        if (ids.Count + codes.Count + statutes.Count + names.Count > 0)
        {
            // The agency's own catalog only (roadmap 1.3, D32).
            catalog = await db.Charges.AsNoTracking()
                .Where(c => c.AgencyId == agencyId
                    && (ids.Contains(c.Id)
                        || (c.DpsOffenseCode != null && codes.Contains(c.DpsOffenseCode))
                        || (c.StatuteCode != null && statutes.Contains(c.StatuteCode))
                        || names.Contains(c.OffenseName.ToLower())))
                .OrderBy(c => c.Id)
                .Select(c => new CatalogCharge(c.Id, c.DpsOffenseCode, c.StatuteCode, c.OffenseName, c.State, c.IsActive, c.EffectiveFrom, c.EffectiveTo))
                .ToListAsync(cancellationToken);
        }
        return new ConfigurationEntryTypes(types, catalog);
    }

    /// <summary>The section as an export writes it: every type, on or off, in the agency's order.</summary>
    public IReadOnlyList<ExportedEntryType> Exported() =>
        [.. Types.Select(t => new ExportedEntryType(
            t.Key, t.Name, t.Hint.Length == 0 ? null : t.Hint, t.Group, t.Pattern, t.Kind, t.OpenParts.Count == 0 ? null : t.OpenParts,
            t.SentencesStartNarrative, t.IsActive, t.SortOrder,
            // A charge gone from the catalog since is left out: there is nothing to name it by.
            t.ChargeIds?.Select(id => Catalog.FirstOrDefault(c => c.Id == id)).Where(c => c is not null)
                .Select(c => string.IsNullOrWhiteSpace(c!.DpsOffenseCode)
                    ? new ExportedEntryTypeCharge(null, string.IsNullOrWhiteSpace(c.StatuteCode) ? null : c.StatuteCode, c.Name)
                    : new ExportedEntryTypeCharge(c.DpsOffenseCode, null, c.Name))
                .ToList()))];

    /// <summary>What <see cref="ConfigurationTarget.Fingerprint"/> hashes of the agency's list and of the catalog rows the plan read.</summary>
    public IEnumerable<object?[]> FingerprintParts()
    {
        foreach (var t in Types)
            yield return ["entry-type", t.Key, t.Name, t.Hint, t.Group, t.Pattern, t.Kind, string.Join(' ', t.OpenParts), t.SentencesStartNarrative,
                t.IsActive, t.SortOrder, t.ChargeIds is null ? null : string.Join(' ', t.ChargeIds)];
        foreach (var c in Catalog)
            yield return ["entry-charge", c.Id, c.DpsOffenseCode, c.StatuteCode, c.Name, c.State, c.IsActive, c.EffectiveFrom, c.EffectiveTo];
    }

    /// <summary>The same of a file's section.</summary>
    public static IEnumerable<object?[]> FingerprintParts(IReadOnlyList<ExportedEntryType>? file)
    {
        foreach (var t in (file ?? []).Where(t => t is not null).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            yield return ["entry-type", t.Key, t.Name, t.Hint, t.Group, t.Pattern, t.Kind, string.Join(' ', t.OpenParts ?? []), t.SentencesStartNarrative,
                t.IsActive, t.SortOrder, t.Charges?.Count];
            foreach (var c in t.Charges ?? [])
                yield return ["entry-charge", c?.DpsOffenseCode, c?.StatuteCode, c?.Name];
        }
    }

    /// <summary>
    /// Compares the file's types with the agency's, a row each, and collects in <paramref name="changes"/> what the import
    /// applies. What a type may say is the domain's to judge (<see cref="EntryTypeContent.Of"/>): a kind or a part outside its
    /// pattern, or a pattern that is not one, refuses the row.
    /// </summary>
    /// <param name="state">The state the agency will be in: a charge is found among those that follow its law.</param>
    public IEnumerable<ImportRow> Plan(IReadOnlyList<ExportedEntryType> file, StateProfile state, List<EntryTypeChange> changes)
    {
        const string section = ConfigurationSections.EntryTypes;
        var rows = new List<ImportRow>();
        var after = Types.ToDictionary(t => t.Key, t => t.IsActive, StringComparer.Ordinal);

        foreach (var incoming in file.OrderBy(t => t.SortOrder).ThenBy(t => t.Key, StringComparer.Ordinal))
        {
            var stored = Types.FirstOrDefault(t => t.Key == incoming.Key);
            var current = stored is null ? null : Summary(stored.Name, stored.Pattern, stored.IsActive, stored.SortOrder, stored.ChargeIds?.Count);

            EntryTypeContent content;
            try
            {
                content = EntryTypeContent.Of(
                    incoming.Name, incoming.Hint, incoming.Group, incoming.Pattern, incoming.Kind, incoming.OpenParts, incoming.SentencesStartNarrative);
            }
            catch (DomainException refusal)
            {
                rows.Add(new ImportRow(section, incoming.Key, incoming.Name, ImportRowKind.Refused, current, null, refusal.Message));
                continue;
            }
            if (stored is not null && !string.Equals(stored.Pattern, content.Pattern, StringComparison.Ordinal))
            {
                rows.Add(new ImportRow(section, incoming.Key, incoming.Name, ImportRowKind.Refused, current, null,
                    $"This agency's type with the key \"{incoming.Key}\" is on the {stored.Pattern} pattern, and the file's on {content.Pattern}. "
                    + "A type's pattern can't be changed."));
                continue;
            }

            // No charges written: a default follows its state's usual ones, and a type an agency added names none.
            var missing = new List<string>();
            IReadOnlyList<Guid>? chargeIds = incoming.Charges is null
                ? (EntryTypeDefaults.IsDefaultKey(incoming.Key) ? null : [])
                : [.. incoming.Charges.Select(c => Find(c, state) ?? Missing(c, missing)).Where(id => id != Guid.Empty).Distinct()];
            var value = Summary(content.Name, content.Pattern, incoming.IsActive, incoming.SortOrder, chargeIds?.Count);
            var reason = missing.Count == 0
                ? null
                : $"Not found in this agency's charges, so left off the type: {string.Join("; ", missing)}.";

            var same = stored is not null
                && stored.Name == content.Name && stored.Hint == content.Hint && stored.Group == content.Group && stored.Kind == content.Kind
                && string.Join(' ', stored.OpenParts) == content.OpenParts && stored.SentencesStartNarrative == content.SentencesStartNarrative
                && stored.IsActive == incoming.IsActive && stored.SortOrder == incoming.SortOrder
                && (stored.ChargeIds is null ? chargeIds is null : chargeIds is not null && stored.ChargeIds.SequenceEqual(chargeIds));
            var kind = stored is null ? ImportRowKind.Add : same ? ImportRowKind.Unchanged : ImportRowKind.Change;
            rows.Add(new ImportRow(section, incoming.Key, content.Name, kind, current, value, reason));
            if (kind != ImportRowKind.Unchanged)
                changes.Add(new EntryTypeChange(kind, incoming.Key, content, incoming.IsActive, incoming.SortOrder, chargeIds));
            after[incoming.Key] = incoming.IsActive;
        }

        // The limits of the list (E2), as the agency would be left: over either, nothing of the section is taken.
        if (after.Count(t => t.Value) > ReportEntryTypes.MaxActive)
            rows.Add(new ImportRow(section, "*", null, ImportRowKind.Refused, null, null,
                $"The import would leave {after.Count(t => t.Value)} types on, with those the agency keeps. At most {ReportEntryTypes.MaxActive} can be on at once."));
        if (after.Count > ReportEntryTypes.MaxPerAgency)
            rows.Add(new ImportRow(section, "*", null, ImportRowKind.Refused, null, null,
                $"The import would leave the agency {after.Count} types. It keeps at most {ReportEntryTypes.MaxPerAgency}."));
        return rows;
    }

    /// <summary>
    /// The charge of the agency's catalog a file's charge names: by state offense code where the file gives one, else by statute
    /// code and name, else by name alone; among several rows, one that is on and still in force first. Only a charge that
    /// follows the law of <paramref name="state"/>, so no other state's charge is put on a type.
    /// </summary>
    private Guid? Find(ExportedEntryTypeCharge charge, StateProfile state)
    {
        var (code, statute, name) = (charge.DpsOffenseCode?.Trim(), charge.StatuteCode?.Trim(), charge.Name?.Trim());
        var here = Catalog.Where(c => string.Equals(c.State, state.Code, StringComparison.Ordinal));
        var found = !string.IsNullOrEmpty(code)
            ? here.Where(c => string.Equals(c.DpsOffenseCode, code, StringComparison.Ordinal))
            : !string.IsNullOrEmpty(statute)
                ? here.Where(c => string.Equals(c.StatuteCode, statute, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(name) || string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                : here.Where(c => !string.IsNullOrEmpty(name) && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        return found.OrderByDescending(c => c.IsActive).ThenByDescending(c => c.EffectiveTo is null)
            .ThenByDescending(c => c.EffectiveFrom ?? DateOnly.MinValue).ThenBy(c => c.Id)
            .Select(c => (Guid?)c.Id).FirstOrDefault();
    }

    private static Guid Missing(ExportedEntryTypeCharge charge, List<string> missing)
    {
        var by = !string.IsNullOrWhiteSpace(charge.DpsOffenseCode) ? $"offense code {charge.DpsOffenseCode.Trim()}"
            : !string.IsNullOrWhiteSpace(charge.StatuteCode) ? $"statute {charge.StatuteCode.Trim()}"
            : "name";
        missing.Add(string.IsNullOrWhiteSpace(charge.Name) ? by : $"{charge.Name.Trim()} ({by})");
        return Guid.Empty;
    }

    private static string Summary(string name, string pattern, bool isActive, int sortOrder, int? charges) =>
        $"{name} ({pattern}, {(isActive ? "on" : "off")}, place {sortOrder + 1}, "
        + $"{(charges is { } count ? $"{count} {(count == 1 ? "charge" : "charges")}" : "its state's usual charges")})";

    /// <summary>
    /// Applies the planned changes to <paramref name="db"/>; the caller saves with the rest of the import. A type added or
    /// changed since the plan was read makes the plan stale: <paramref name="stale"/> is thrown.
    /// </summary>
    public async Task ApplyAsync(
        IApplicationDbContext db, IReadOnlyList<EntryTypeChange> changes, Guid jurisdictionId, Guid agencyId, Func<Exception> stale,
        CancellationToken cancellationToken)
    {
        if (changes.Count == 0)
            return;
        var existing = await db.ReportEntryTypes.Where(t => t.AgencyId == agencyId).ToListAsync(cancellationToken);
        if (existing.Count != Types.Count)
            throw stale();

        ReportEntryType? firstMoved = null;
        var moved = 0;
        foreach (var change in changes)
        {
            var type = existing.FirstOrDefault(t => t.Key == change.Key);
            if (change.Kind == ImportRowKind.Add)
            {
                if (type is not null)
                    throw stale();
                db.ReportEntryTypes.Add(ReportEntryType.Create(
                    jurisdictionId, agencyId, change.Key, change.Content, change.SortOrder, change.ChargeIds, change.IsActive));
                continue;
            }
            if (type is null)
                throw stale();
            type.Update(change.Content, change.ChargeIds);
            type.SetActive(change.IsActive);
            if (type.MoveTo(change.SortOrder))
            {
                firstMoved ??= type;
                moved++;
            }
        }
        firstMoved?.NoteReordered(moved);
    }
}
