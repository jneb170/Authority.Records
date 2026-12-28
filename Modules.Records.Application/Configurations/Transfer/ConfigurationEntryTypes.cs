using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>One of the agency's types, as an import compares it.</summary>
/// <param name="ChargeIds">The agency's charges for it; null while it follows its state's usual ones.</param>
/// <param name="Edition">The edition that was compared: the import changes that one or none.</param>
internal sealed record StoredEntryType(
    string Key, string Name, string Hint, string Group, string Pattern, string? Kind, IReadOnlyList<string> OpenParts,
    bool SentencesStartNarrative, bool IsActive, int SortOrder, IReadOnlyList<Guid>? ChargeIds, long Edition);

/// <summary>A row of the agency's charge catalog, as far as a file names a charge by it.</summary>
/// <param name="IsInEffect">In effect on the agency's date today (<see cref="ChargeEffectivePeriods"/>).</param>
internal sealed record CatalogCharge(
    Guid Id, string? DpsOffenseCode, string? StatuteCode, string? StatuteCitation, string Name, string State, bool IsActive, bool IsInEffect)
{
    /// <summary>What an officer of a state's agency is offered today, for a charge of that state (E3).</summary>
    public bool IsOffered => IsActive && IsInEffect;
}

/// <summary>A type the import adds or changes.</summary>
/// <param name="ChargeIds">The charges it has afterwards; null to follow its state's usual ones.</param>
internal sealed record EntryTypeChange(
    ImportRowKind Kind, string Key, EntryTypeContent Content, bool IsActive, int SortOrder, IReadOnlyList<Guid>? ChargeIds);

/// <summary>
/// The agency's "What happened?" list as the configuration file carries it (roadmap 4.13, entry by type, E6): a
/// section, matched by each type's key. A charge means nothing to another agency by its id, so the file names it by its state
/// offense code, else by its statute and name, and the import finds it again in its own agency's catalog, of its own state.
/// One it does not find, that an officer is not offered today, or that fits more than one is left off and said so; the type is
/// kept. A type the agency has that the file leaves out is left as it is: a type is never deleted, and an import switches none
/// off that the file does not name.
/// </summary>
internal sealed record ConfigurationEntryTypes(IReadOnlyList<StoredEntryType> Types, IReadOnlyList<CatalogCharge> Catalog)
{
    public static readonly ConfigurationEntryTypes None = new([], []);

    /// <summary>
    /// Reads the agency's types, and of its catalog the charges they name and those <paramref name="file"/> names (none for an
    /// export, which names only the agency's own).
    /// </summary>
    /// <param name="today">The agency's date now: which rows of the catalog are in effect.</param>
    public static async Task<ConfigurationEntryTypes> ReadAsync(
        IApplicationDbContext db, Guid agencyId, AgencyConfigurationDocument? file, DateOnly today, CancellationToken cancellationToken)
    {
        var types = (await db.ReportEntryTypes.AsNoTracking().Where(t => t.AgencyId == agencyId).ToListAsync(cancellationToken))
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => new StoredEntryType(
                t.Key, t.Name, t.Hint, t.Group, t.Pattern, t.Kind, t.OpenPartList, t.SentencesStartNarrative, t.IsActive, t.SortOrder,
                t.FollowsStateCharges ? null : t.ChargeIdList, t.Version))
            .ToList();

        var named = (file?.EntryTypes ?? []).Where(t => t?.Charges is not null).SelectMany(t => t.Charges!).Where(c => c is not null).ToList();
        var ids = types.SelectMany(t => t.ChargeIds ?? []).Distinct().ToList();
        var codes = named.Select(c => c.DpsOffenseCode?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        // By name where there is no code, and told apart by statute afterwards: a statute code alone would read a whole code of law.
        // A search that ignores case lower-cases both sides (PostgreSQL).
        var names = named.Where(c => string.IsNullOrWhiteSpace(c.DpsOffenseCode))
            .Select(c => c.Name?.Trim().ToLowerInvariant()).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        List<CatalogCharge> catalog = [];
        if (ids.Count + codes.Count + names.Count > 0)
        {
            // The agency's own catalog only (roadmap 1.3, D32).
            var rows = await db.Charges.AsNoTracking()
                .Where(c => c.AgencyId == agencyId
                    && (ids.Contains(c.Id)
                        || (c.DpsOffenseCode != null && codes.Contains(c.DpsOffenseCode))
                        || names.Contains(c.OffenseName.ToLower())))
                .OrderBy(c => c.Id)
                .ToListAsync(cancellationToken);
            var firstListDate = rows.Any(c => c.DpsListVersion is not null)
                ? await ChargeEffectivePeriods.FirstListDateAsync(db, agencyId, cancellationToken)
                : null;
            catalog = [.. rows.Select(c => new CatalogCharge(
                c.Id, c.DpsOffenseCode, c.StatuteCode, c.StatuteCitation, c.OffenseName, c.State, c.IsActive,
                ChargeEffectivePeriods.IsEffectiveOn(c, firstListDate, today)))];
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
                    ? new ExportedEntryTypeCharge(null, string.IsNullOrWhiteSpace(c.StatuteCode) ? null : c.StatuteCode, c.Name,
                        string.IsNullOrWhiteSpace(c.StatuteCitation) ? null : c.StatuteCitation)
                    : new ExportedEntryTypeCharge(c.DpsOffenseCode, null, c.Name))
                .ToList()))];

    /// <summary>What <see cref="ConfigurationTarget.Fingerprint"/> hashes of the agency's list and of the catalog rows the plan read.</summary>
    public IEnumerable<object?[]> FingerprintParts()
    {
        foreach (var t in Types)
            yield return ["entry-type", t.Key, t.Name, t.Hint, t.Group, t.Pattern, t.Kind, string.Join(' ', t.OpenParts), t.SentencesStartNarrative,
                t.IsActive, t.SortOrder, t.ChargeIds is null ? null : string.Join(' ', t.ChargeIds)];
        foreach (var c in Catalog)
            yield return ["entry-charge", c.Id, c.DpsOffenseCode, c.StatuteCode, c.StatuteCitation, c.Name, c.State, c.IsActive, c.IsInEffect];
    }

    /// <summary>The same of a file's section.</summary>
    public static IEnumerable<object?[]> FingerprintParts(IReadOnlyList<ExportedEntryType>? file)
    {
        foreach (var t in (file ?? []).Where(t => t is not null).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            yield return ["entry-type", t.Key, t.Name, t.Hint, t.Group, t.Pattern, t.Kind, string.Join(' ', t.OpenParts ?? []), t.SentencesStartNarrative,
                t.IsActive, t.SortOrder, t.Charges?.Count];
            foreach (var c in t.Charges ?? [])
                yield return ["entry-charge", c?.DpsOffenseCode, c?.StatuteCode, c?.StatuteCitation, c?.Name];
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
            var current = stored is null ? null : Summary(stored.Name, stored.Pattern, stored.IsActive, stored.SortOrder, stored.ChargeIds);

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
            var left = new LeftOff([], [], []);
            IReadOnlyList<Guid>? chargeIds = incoming.Charges is null
                ? (EntryTypeDefaults.IsDefaultKey(incoming.Key) ? null : [])
                : Found(incoming.Charges, state, stored?.ChargeIds ?? [], left);
            var value = Summary(content.Name, content.Pattern, incoming.IsActive, incoming.SortOrder, chargeIds);
            // A charge deleted from the catalog is named by no file, the agency's own included, and leaves the type with the import.
            if (chargeIds is not null)
                left = left with { Gone = (stored?.ChargeIds ?? []).Count(id => Catalog.All(c => c.Id != id)) };
            var reason = left.InWords();

            var same = stored is not null
                && stored.Name == content.Name && stored.Hint == content.Hint && stored.Group == content.Group && stored.Kind == content.Kind
                && string.Join(' ', stored.OpenParts) == content.OpenParts && stored.SentencesStartNarrative == content.SentencesStartNarrative
                && stored.IsActive == incoming.IsActive && stored.SortOrder == incoming.SortOrder
                && (stored.ChargeIds is null ? chargeIds is null : chargeIds is not null && stored.ChargeIds.SequenceEqual(chargeIds));
            var kind = stored is null ? ImportRowKind.Add : same ? ImportRowKind.Unchanged : ImportRowKind.Change;
            // What the summary has no room for is said where it differs, so nobody approves a change the row does not show.
            foreach (var (was, now) in Differences(stored, content))
                (current, value) = (current is null ? null : current + was, value + now);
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
    /// The agency's charges a file's charges name, in the file's order: each by state offense code where the file gives one, else
    /// by statute and name, else by name alone. Only charges that follow the law of <paramref name="state"/>, so no other
    /// state's charge is put on a type. One the type has already is kept, offered today or not, as a save of the type keeps it: so
    /// an agency's own file changes nothing, but for a charge deleted from its catalog, which no file can name. Any other must be one an officer is offered today, as for a save (E3): the state's
    /// list keeps rows it replaced, and one loaded ahead has rows not in effect yet. A name that fits several names none of them: a
    /// type with one charge puts it on reports by itself, so the import never guesses which.
    /// </summary>
    /// <param name="held">The charges the type has now, in its order.</param>
    /// <param name="left">Told each charge left off, by why.</param>
    private List<Guid> Found(IReadOnlyList<ExportedEntryTypeCharge> charges, StateProfile state, IReadOnlyList<Guid> held, LeftOff left)
    {
        var here = Catalog.Where(c => string.Equals(c.State, state.Code, StringComparison.Ordinal) || held.Contains(c.Id)).OrderBy(c => c.Id).ToList();
        var (ids, codes) = (new List<Guid>(), new HashSet<string>(StringComparer.Ordinal));
        foreach (var charge in charges)
        {
            var (code, statute, citation, name) = (charge.DpsOffenseCode?.Trim(), charge.StatuteCode?.Trim(), charge.StatuteCitation?.Trim(), charge.Name?.Trim());
            var fitting = here.Where(c => !string.IsNullOrEmpty(code)
                ? string.Equals(c.DpsOffenseCode, code, StringComparison.Ordinal)
                : string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(statute) || string.Equals(c.StatuteCode, statute, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrEmpty(citation) || string.Equals(c.StatuteCitation, citation, StringComparison.OrdinalIgnoreCase))).ToList();
            // Those not taken yet: a name can be two charges' (they differ in their NIBRS code), each named once in the file.
            var free = fitting.Where(c => !ids.Contains(c.Id)).ToList();
            if (held.Where(id => free.Exists(c => c.Id == id)).Take(1).ToList() is [var own])
            {
                ids.Add(own);
                codes.Add(code ?? string.Empty);
                continue;
            }
            // Named again: a code is one charge, however many rows of it the catalog has.
            if (!string.IsNullOrEmpty(code) ? !codes.Add(code) : free.Count == 0 && fitting.Count > 0)
                continue;

            var offered = free.Where(c => c.IsOffered).ToList();
            if (offered.Count == 1)
            {
                ids.Add(offered[0].Id);
                continue;
            }
            var by = !string.IsNullOrEmpty(code) ? $"offense code {code}"
                : !string.IsNullOrEmpty(statute) ? $"statute {statute}{(string.IsNullOrEmpty(citation) ? "" : $" {citation}")}"
                : "name";
            (offered.Count > 1 ? left.Unclear : free.Count > 0 ? left.NotOffered : left.Missing)
                .Add(string.IsNullOrEmpty(name) ? by : $"{name} ({by})");
        }
        return ids;
    }

    /// <summary>The charges of a type an import leaves off, by why.</summary>
    /// <param name="Gone">How many the type has that are deleted from the catalog, and have no name left to say.</param>
    private sealed record LeftOff(List<string> Missing, List<string> NotOffered, List<string> Unclear, int Gone = 0)
    {
        public string? InWords()
        {
            var reasons = new List<string>();
            if (Missing.Count > 0)
                reasons.Add($"Not found in this agency's charges, so left off the type: {string.Join("; ", Missing)}.");
            if (NotOffered.Count > 0)
                reasons.Add($"Switched off or not in effect today in this agency's charges, so left off the type: {string.Join("; ", NotOffered)}.");
            if (Unclear.Count > 0)
                reasons.Add($"More than one of this agency's charges fits, so left off the type: {string.Join("; ", Unclear)}. Choose the charge on the type.");
            if (Gone > 0)
                reasons.Add($"No longer in this agency's charges, so taken off the type: {Gone} {(Gone == 1 ? "charge" : "charges")}.");
            return reasons.Count == 0 ? null : string.Join(' ', reasons);
        }
    }

    private string Summary(string name, string pattern, bool isActive, int sortOrder, IReadOnlyList<Guid>? charges) =>
        $"{name} ({pattern}, {(isActive ? "on" : "off")}, place {sortOrder + 1}, {Summary(charges)})";

    /// <summary>
    /// Each charge by name and code, and that it is not offered today where it is not: which charge a type names is what an import
    /// must show, not how many, and two rows of one code differ only in that.
    /// </summary>
    private string Summary(IReadOnlyList<Guid>? charges)
    {
        if (charges is null)
            return "its state's usual charges";
        if (charges.Count == 0)
            return "no charges";
        return $"{charges.Count} {(charges.Count == 1 ? "charge" : "charges")}: {string.Join("; ", charges.Select(Named))}";

        string Named(Guid id)
        {
            if (Catalog.FirstOrDefault(c => c.Id == id) is not { } charge)
                return "a charge no longer in the catalog";
            var by = string.IsNullOrWhiteSpace(charge.DpsOffenseCode) ? $"{charge.StatuteCode} {charge.StatuteCitation}".Trim() : charge.DpsOffenseCode;
            string?[] about = [by.Length == 0 ? null : by, charge.IsActive ? null : "switched off", charge.IsInEffect ? null : "not in effect today"];
            var known = string.Join(", ", about.Where(a => a is not null));
            return known.Length == 0 ? charge.Name : $"{charge.Name} ({known})";
        }
    }

    /// <summary>What else of a type the file would change, or a new type says, in words for each side.</summary>
    private static IEnumerable<(string Was, string Now)> Differences(StoredEntryType? stored, EntryTypeContent content)
    {
        var parts = EntryTypeContent.WordsOf(content.OpenParts);
        if (stored is null ? content.Hint.Length > 0 : stored.Hint != content.Hint)
            yield return (Hint(stored?.Hint), Hint(content.Hint));
        if (stored is null || stored.Group != content.Group)
            yield return ($", group: {stored?.Group}", $", group: {content.Group}");
        if (stored?.Kind != content.Kind)
            yield return (Kind(stored?.Kind), Kind(content.Kind));
        if (stored is null ? parts.Count > 0 : !stored.OpenParts.SequenceEqual(parts, StringComparer.Ordinal))
            yield return (Parts(stored?.OpenParts), Parts(parts));
        if (stored is null ? !content.SentencesStartNarrative : stored.SentencesStartNarrative != content.SentencesStartNarrative)
            yield return (Sentences(stored?.SentencesStartNarrative == true), Sentences(content.SentencesStartNarrative));

        static string Hint(string? hint) => string.IsNullOrEmpty(hint) ? ", no hint" : $", hint: \"{hint}\"";
        static string Kind(string? kind) => kind is null ? ", the officer is asked the kind" : $", kind: {kind}";
        static string Parts(IReadOnlyList<string>? open) => open is not { Count: > 0 } ? ", no part starts open" : $", starts open: {string.Join(", ", open)}";
        static string Sentences(bool on) => on ? ", the narrative starts from sentences" : ", the narrative starts empty";
    }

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
            // The save's own version check knows only what this read saw: what was compared is what may be changed.
            if (type is null || type.Version != Types.First(t => t.Key == change.Key).Edition)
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
