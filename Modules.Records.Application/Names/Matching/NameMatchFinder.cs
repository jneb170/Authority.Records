using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Nicknames;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Names.Matching;

/// <summary>
/// Finds and scores the names that may be the same as a probe. It narrows the index with indexed
/// lookups on <see cref="NameMatchKeyReadModel"/> (and the name read model for an SSN), then
/// scores each candidate with <see cref="NameMatcher"/>, comparing aliases, additional dates of
/// birth and SIDs on both sides. Lookups run from the most specific to the broadest, so a common
/// surname cannot crowd out an exact identifier or name match before the candidate cap.
/// <para>
/// Used by "search before create" (<c>FindNameMatchesQuery</c>) and by the background duplicate
/// scan. It reads only and writes nothing.
/// </para>
/// </summary>
internal sealed class NameMatchFinder
{
    /// <summary>The most candidates scored for one probe.</summary>
    internal const int CandidateLimit = 500;

    private readonly IApplicationDbContext _db;
    private readonly bool _wholeIndex;
    private readonly bool _withoutSealedDetails;
    private readonly bool _asCustodian;
    private readonly DateOnly _today;

    /// <param name="db">The caller's context.</param>
    /// <param name="wholeIndex">
    /// Match the whole index, names hidden from the caller by D15 included: only for a search that reads to decide and
    /// counts what the caller may not open without showing it (a court order's candidates, D8 of the 3.3 specification; the
    /// warrant and order checks on a name, <see cref="HiddenNameMatches"/>).
    /// </param>
    /// <param name="withoutSealedDetails">
    /// With <paramref name="wholeIndex"/>: leave out what a name was given by a record whose seal is closed to the caller, which such a search does not
    /// count either (1.20 PR 7b-1a; 3.3 D25). A match on it would tell the caller of the seal.
    /// </param>
    /// <param name="asCustodian">
    /// With <paramref name="withoutSealedDetails"/>: leave out only what is closed to a custodian of records of the caller's agency too, which is what a record
    /// that another agency sealed gave.
    /// </param>
    /// <param name="today">
    /// The agency's date, which an organization's premises row must not have ended before to count (roadmap 1.13, D7). Left
    /// out (the jurisdiction's duplicate scan, which has no agency), the day before today in UTC, the earliest date any
    /// agency can be on: a row that ended on the agency's yesterday may then count for some hours, which only shows a
    /// candidate, never hides one.
    /// </param>
    public NameMatchFinder(IApplicationDbContext db, bool wholeIndex = false, DateOnly? today = null, bool withoutSealedDetails = false,
        bool asCustodian = false)
    {
        _db = db;
        _wholeIndex = wholeIndex;
        _withoutSealedDetails = withoutSealedDetails;
        _asCustodian = asCustodian;
        _today = today ?? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
    }

    /// <summary>Candidates with positive evidence, best first.</summary>
    public async Task<IReadOnlyList<ScoredCandidate>> FindAsync(
        Guid jurisdictionId,
        NameMatchProfile probe,
        Guid? excludeNameId,
        CancellationToken cancellationToken)
    {
        var nicknames = await NicknamesForAsync(jurisdictionId, probe, cancellationToken);

        var ids = await FindCandidateIdsAsync(jurisdictionId, probe, nicknames, cancellationToken);
        if (excludeNameId is { } excluded)
            ids.Remove(excluded);
        if (ids.Count == 0)
            return [];

        var candidates = await Names()
            .Where(n => n.JurisdictionId == jurisdictionId && ids.Contains(n.Id) && n.MergedIntoNameId == null)
            .ToListAsync(cancellationToken);

        var detail = await DetailKeysAsync(ids, cancellationToken);

        // A closed organization stays a match, listed after the open ones (roadmap 1.13, D5).
        return candidates
            .Select(c => new ScoredCandidate(c, NameMatcher.Compare(probe, ProfileOf(c, detail[c.Id]), nicknames)))
            .Where(x => x.Result.IsCandidate)
            .OrderBy(x => x.Candidate.NameType == NameTypes.Business && x.Candidate.ClosedOn is not null)
            .ThenByDescending(x => x.Result.Score)
            .ThenByDescending(x => x.Result.Strength)
            .ThenBy(x => x.Candidate.LastOrBusinessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Candidate.FirstName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Candidate.RecordNumber)
            .ToList();
    }

    /// <summary>
    /// How entries that are not in the index yet score against each other, by the same matcher: the new people of one request that
    /// saves a whole report (roadmap 4.13, entry by type, E21), which the index learns of only after the commit. Each pair once, by
    /// position, the later entry as the probe; the nicknames are read once for all of them, as <see cref="ScorePairsAsync"/> does.
    /// </summary>
    public async Task<IReadOnlyList<(int First, int Later, NameMatchResult Result)>> CompareEntriesAsync(
        Guid jurisdictionId, IReadOnlyList<NameMatchProfile> entries, CancellationToken cancellationToken)
    {
        var nicknames = await NicknamesForAllAsync(jurisdictionId, entries, cancellationToken);
        var results = new List<(int, int, NameMatchResult)>();
        for (var first = 0; first < entries.Count; first++)
            for (var later = first + 1; later < entries.Count; later++)
                results.Add((first, later, NameMatcher.Compare(entries[later], entries[first], UsesNicknames(entries[later]) ? nicknames : NicknameTable.Empty)));
        return results;
    }

    /// <summary>
    /// How two names in the index score against each other, the way the duplicate scan scores
    /// them; null when either is no longer in the index.
    /// </summary>
    public async Task<NameMatchResult?> ScorePairAsync(
        Guid jurisdictionId,
        Guid nameId,
        Guid otherNameId,
        CancellationToken cancellationToken)
    {
        var probe = await ProfileOfAsync(jurisdictionId, nameId, cancellationToken);
        var other = await ProfileOfAsync(jurisdictionId, otherNameId, cancellationToken);
        if (probe is null || other is null)
            return null;

        var nicknames = await NicknamesForAsync(jurisdictionId, probe, cancellationToken);
        return NameMatcher.Compare(probe, other, nicknames);
    }

    /// <summary>
    /// How each name of <paramref name="probeIds"/> scores against each of <paramref name="otherIds"/>, as the duplicate check
    /// on create scores an entry against the index (with the probe's nicknames). A name not in the index as this finder reads
    /// it, or retired by a merge (its survivor is matched), is left out, and no name is scored against itself.
    /// </summary>
    public async Task<IReadOnlyList<(Guid ProbeId, Guid OtherId, NameMatchResult Result)>> ScoreAsync(
        Guid jurisdictionId,
        IReadOnlyCollection<Guid> probeIds,
        IReadOnlyCollection<Guid> otherIds,
        CancellationToken cancellationToken)
    {
        if (probeIds.Count == 0 || otherIds.Count == 0)
            return [];
        return await ScorePairsAsync(jurisdictionId,
            probeIds.Distinct().SelectMany(probe => otherIds.Distinct().Select(other => (probe, other))).ToList(), cancellationToken);
    }

    /// <summary>
    /// How the first name of each of <paramref name="pairs"/> scores against the second, as <see cref="ScorePairAsync"/> would score it,
    /// read together. A pair with a name that is not in the index as this finder reads it, or is retired by a merge, is left out;
    /// <paramref name="withRetired"/> scores one that a merge retired too, by what its own record still says.
    /// </summary>
    public async Task<IReadOnlyList<(Guid ProbeId, Guid OtherId, NameMatchResult Result)>> ScorePairsAsync(
        Guid jurisdictionId, IReadOnlyCollection<(Guid ProbeId, Guid OtherId)> pairs, CancellationToken cancellationToken, bool withRetired = false)
    {
        var results = new List<(Guid, Guid, NameMatchResult)>();
        if (pairs.Count == 0)
            return results;
        var ids = pairs.SelectMany(p => new[] { p.ProbeId, p.OtherId }).Distinct().ToList();
        var names = await Names()
            .Where(n => n.JurisdictionId == jurisdictionId && ids.Contains(n.Id) && (withRetired || n.MergedIntoNameId == null))
            .ToListAsync(cancellationToken);
        var detail = await DetailKeysAsync(names.Select(n => n.Id).ToList(), cancellationToken);
        var profiles = names.ToDictionary(n => n.Id, n => ProfileOf(n, detail[n.Id]));
        var probes = pairs.Select(p => p.ProbeId).Distinct().Where(profiles.ContainsKey).Select(id => (Id: id, Profile: profiles[id])).ToList();

        var nicknames = await NicknamesForAllAsync(jurisdictionId, probes.ConvertAll(p => p.Profile), cancellationToken);

        foreach (var (probeId, otherId) in pairs)
            if (otherId != probeId && profiles.TryGetValue(probeId, out var probe) && profiles.TryGetValue(otherId, out var other))
                results.Add((probeId, otherId, NameMatcher.Compare(probe, other, UsesNicknames(probe) ? nicknames : NicknameTable.Empty)));
        return results;
    }

    /// <summary>
    /// One nickname table for every probe: it holds each pair touching a probe's first names or their roots, as each probe's own
    /// table would, so it answers each probe as its own does (NicknameTable.AreEquivalent asks only those roots).
    /// </summary>
    private async Task<NicknameTable> NicknamesForAllAsync(Guid jurisdictionId, IReadOnlyList<NameMatchProfile> probes, CancellationToken cancellationToken)
    {
        var withNicknames = probes.Where(UsesNicknames).ToList();
        return withNicknames.Count == 0
            ? NicknameTable.Empty
            : await NicknameLookup.LoadForAsync(_db, jurisdictionId,
                withNicknames.SelectMany(p => p.Aliases.Select(a => a.FirstName).Prepend(p.FirstName)), cancellationToken);
    }

    /// <summary>
    /// The name index as the caller may match against it (roadmap 1.3, D15): a name that is only a juvenile subject the
    /// reader may not see is no match for them, a duplicate being the smaller harm. In system mode (the duplicate scan, which
    /// keeps the jurisdiction's queue and has no user to ask for) the whole index.
    /// </summary>
    private IQueryable<NameReadModel> Names() =>
        SystemAccess.IsActive || _wholeIndex
            ? _db.NameReadModels.AsNoTracking()
            : _db.NameReadModels.AsNoTracking().WhereNameAllows(_db.Access, n => n.Id);

    /// <summary>Whether a probe's first name is compared by nickname: a person's who is identified.</summary>
    private static bool UsesNicknames(NameMatchProfile probe) => probe.NameType == NameTypes.Person && !probe.IsUnidentified;

    private async Task<NicknameTable> NicknamesForAsync(Guid jurisdictionId, NameMatchProfile probe, CancellationToken cancellationToken) =>
        UsesNicknames(probe)
            ? await NicknameLookup.LoadForAsync(
                _db, jurisdictionId, probe.Aliases.Select(a => a.FirstName).Prepend(probe.FirstName), cancellationToken)
            : NicknameTable.Empty;

    /// <summary>The profile of a name already in the index, for scanning it against the rest.</summary>
    public async Task<NameMatchProfile?> ProfileOfAsync(Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken)
    {
        var name = await Names()
            .FirstOrDefaultAsync(n => n.JurisdictionId == jurisdictionId && n.Id == nameId, cancellationToken);
        if (name is null || name.MergedIntoNameId is not null)
            return null; // a retired name is not matched; its survivor is

        var detail = await DetailKeysAsync([nameId], cancellationToken);
        return ProfileOf(name, detail[nameId]);
    }

    /// <summary>
    /// The alias, date of birth and SID keys of each name, from which its profile's aliases,
    /// additional dates of birth and SIDs are rebuilt. Keys hold normalised values, which is all
    /// the matcher compares.
    /// </summary>
    private async Task<ILookup<Guid, NameMatchKeyReadModel>> DetailKeysAsync(
        IReadOnlyCollection<Guid> nameIds,
        CancellationToken cancellationToken)
    {
        var keys = await _db.NameMatchKeyReadModels
            .AsNoTracking()
            .Where(k => nameIds.Contains(k.NameId) && k.KeySource != NameMatchKeyReadModel.PrimaryKeySource)
            .ToListAsync(cancellationToken);
        // Not those of a detail closed to the caller (roadmap 1.20; 3.3 D18): the evidence would say what a sealed report says.
        // A name found by such a key alone then has none, and is no candidate.
        if ((!_wholeIndex || _withoutSealedDetails) && keys.Count > 0)
        {
            var closed = await ClosedNameDetails.IdsAsync(
                _db, keys[0].JurisdictionId, nameIds, cancellationToken, bySealAlone: _wholeIndex, asCustodian: _asCustodian);
            if (closed.Count > 0)
                keys.RemoveAll(k => closed.Contains(k.SourceItemId));
        }
        return keys.ToLookup(k => k.NameId);
    }

    private NameMatchProfile ProfileOf(NameReadModel n, IEnumerable<NameMatchKeyReadModel> detail)
    {
        var keys = detail.ToList();
        var isOrganization = n.NameType == NameTypes.Business;
        return new NameMatchProfile
        {
            NameType = n.NameType,
            LastOrBusinessName = n.LastOrBusinessName,
            FirstName = n.FirstName,
            DateOfBirth = n.DateOfBirth,
            SexId = n.SexId,
            DriversLicenseNumber = n.DriversLicenseNumber,
            DriversLicenseStateId = n.DriversLicenseStateId,
            FbiNumber = n.FbiNumber,
            SocialSecurityNumber = n.SocialSecurityNumber,
            Phones = [n.PrimaryPhone, n.WorkPhone, n.OtherPhone],
            LocationIds = new[] { n.PrimaryLocationId, n.SecondaryLocationId }
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToList(),
            IsUnidentified = n.IsUnidentified,
            // One alias per surname form row: the matcher keeps the best pairing, so a compound
            // alias surname matches on either part as it does for the primary name.
            Aliases = keys
                .Where(k => k.KeySource == NameMatchKeyReadModel.AliasKeySource)
                .Select(k => new NameMatchAlias(k.LastNameKey, k.FirstNameKey, IsKey: true))
                .Distinct()
                .ToList(),
            AdditionalDatesOfBirth = keys
                .Where(k => k.KeySource == NameMatchKeyReadModel.AdditionalDateOfBirthKeySource && k.DateOfBirth.HasValue)
                .Select(k => k.DateOfBirth!.Value)
                .Distinct()
                .ToList(),
            StateIds = keys
                .Where(k => k.KeySource == NameMatchKeyReadModel.StateIdKeySource && k.StateIdKey != null)
                .Select(k => new NameMatchStateId(k.StateIdKey!, k.StateIdIssuerKey))
                .Distinct()
                .ToList(),
            // An organization's premises rows not ended (roadmap 1.13, D7, D10). Its primary and secondary location are the
            // read model's own (LocationIds, above), so their premises keys, whose source is the location itself, are left out
            // here: an edit that moves the primary location replaces LocationIds and must not keep the old one as a premises
            // row. An organization's identifiers, from their keys.
            PremisesLocationIds = isOrganization
                ? keys
                    .Where(k => k.KeySource == NameMatchKeyReadModel.PremisesKeySource && k.PremisesLocationId is { } location
                                && k.SourceItemId != location
                                && (k.PremisesToDate is null || k.PremisesToDate >= _today))
                    .Select(k => k.PremisesLocationId!.Value)
                    .Distinct()
                    .ToList()
                : [],
            OrganizationIdentifiers = isOrganization
                ? keys
                    .Where(k => k.KeySource == NameMatchKeyReadModel.OrganizationIdentifierKeySource && k.OrganizationIdentifierKey != null)
                    .Select(k => OrganizationIdentifierOf(k.OrganizationIdentifierKey!, k.OrganizationIdentifierIssuerKey))
                    .OfType<NameMatchOrganizationIdentifier>()
                    .Distinct()
                    .ToList()
                : []
        };
    }

    /// <summary>An organization identifier back from its key ("FEIN:123456789"); null for a key of another shape.</summary>
    private static NameMatchOrganizationIdentifier? OrganizationIdentifierOf(string key, string? issuer)
    {
        var colon = key.IndexOf(':');
        return colon <= 0 || colon == key.Length - 1
            ? null
            : new NameMatchOrganizationIdentifier(key[..colon], key[(colon + 1)..], issuer);
    }

    /// <summary>The keys a probe's organization identifiers are looked up by (D10).</summary>
    private static List<string> OrganizationIdentifierKeys(NameMatchProfile probe) =>
        probe.OrganizationIdentifiers
            .Select(i => NameMatchKeyReadModel.OrganizationIdentifierKeyOf(i.TypeCode, i.Number))
            .OfType<string>()
            .Distinct()
            .ToList();

    private async Task<HashSet<Guid>> FindCandidateIdsAsync(
        Guid jurisdictionId,
        NameMatchProfile probe,
        NicknameTable nicknames,
        CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();
        var isBusiness = probe.NameType == NameTypes.Business;

        var keys = _db.NameMatchKeyReadModels
            .AsNoTracking()
            .Where(k => k.JurisdictionId == jurisdictionId && k.NameType == probe.NameType);

        // 1. Identifiers, which count even for an unidentified name.
        var fbi = MatchNormalizer.Identifier(probe.FbiNumber);
        if (fbi.Length > 0)
            await AddAsync(ids, keys.Where(k => k.FbiNumberKey == fbi), cancellationToken);

        var dl = MatchNormalizer.Identifier(probe.DriversLicenseNumber);
        if (dl.Length > 0)
            await AddAsync(ids, keys.Where(k => k.DriversLicenseKey == dl), cancellationToken);

        var sids = probe.StateIds
            .Select(s => MatchNormalizer.Identifier(s.Number))
            .Where(s => s.Length > 0)
            .Distinct()
            .ToList();
        if (sids.Count > 0)
            await AddAsync(ids, keys.Where(k => sids.Contains(k.StateIdKey!)), cancellationToken);

        await AddSsnMatchesAsync(ids, probe, jurisdictionId, cancellationToken);

        // An organization's identifiers (roadmap 1.13, D9, D10): the same number counts whatever the names.
        var organizationIds = isBusiness ? OrganizationIdentifierKeys(probe) : [];
        if (organizationIds.Count > 0)
            await AddAsync(ids, keys.Where(k => organizationIds.Contains(k.OrganizationIdentifierKey!)), cancellationToken);

        // An unidentified name's name is a placeholder: it is matched on identifiers only, and
        // unidentified names are never found by name.
        if (probe.IsUnidentified)
            return ids;

        var named = keys.Where(k => !k.IsUnidentified);
        var variants = NameVariants(probe, isBusiness);
        List<DateTime?> dobs = isBusiness
            ? []
            : new[] { probe.DateOfBirth }.Concat(probe.AdditionalDatesOfBirth.Select(d => (DateTime?)d))
                .Where(d => d.HasValue)
                .Select(d => d!.Value.Date)
                .Distinct()
                .Select(d => (DateTime?)d)
                .ToList();

        // 2. The same name, or the same name with first and last swapped: the whole name, then
        //    its parts; within each, a matching date of birth first.
        foreach (var variant in variants)
        {
            foreach (var forms in variant.FormGroups)
            {
                var sameName = variant.First.Length > 0
                    ? named.Where(k => forms.Contains(k.LastNameKey) && k.FirstNameKey == variant.First
                                       || k.LastNameKey == variant.First && forms.Contains(k.FirstNameKey!))
                    : named.Where(k => forms.Contains(k.LastNameKey));

                if (dobs.Count > 0)
                    await AddAsync(ids, sameName.Where(k => dobs.Contains(k.DateOfBirth)), cancellationToken);
                await AddAsync(ids, sameName, cancellationToken);
            }
        }

        // 3. Nickname equivalents with a matching date of birth (the only way they count).
        if (!isBusiness && dobs.Count > 0)
        {
            foreach (var variant in variants.Where(v => v.First.Length > 0))
            {
                var equivalents = nicknames.EquivalentsOf(variant.First).Where(n => n != variant.First).ToList();
                if (equivalents.Count == 0)
                    continue;

                foreach (var forms in variant.FormGroups)
                {
                    await AddAsync(ids, named.Where(k => forms.Contains(k.LastNameKey)
                                                         && equivalents.Contains(k.FirstNameKey!)
                                                         && dobs.Contains(k.DateOfBirth)), cancellationToken);

                    // Alias rows carry only the primary date of birth, so an alias that is a
                    // nickname equivalent may match on another date of birth: the matcher checks it.
                    await AddAsync(ids, named.Where(k => k.KeySource == NameMatchKeyReadModel.AliasKeySource
                                                         && forms.Contains(k.LastNameKey)
                                                         && equivalents.Contains(k.FirstNameKey!)), cancellationToken);
                }
            }
        }

        // 4. Sound-alike names with a matching date of birth, then any sound-alike name. A person
        //    entered with no first name is matched on the exact last name only (NameMatcher), so
        //    sound-alike lookups would only spend the cap.
        foreach (var variant in variants.Where(v => isBusiness || v.First.Length > 0))
        {
            var firstSoundex = Soundex.Encode(variant.First);
            foreach (var forms in variant.FormGroups)
            {
                var soundexes = forms.Select(Soundex.Encode).Where(c => c.Length > 0).Distinct().ToList();
                if (soundexes.Count == 0)
                    continue;

                var soundAlike = variant.First.Length > 0
                    ? named.Where(k => soundexes.Contains(k.LastNameSoundex) && k.FirstNameSoundex == firstSoundex)
                    : named.Where(k => soundexes.Contains(k.LastNameSoundex));

                if (dobs.Count > 0)
                    await AddAsync(ids, soundAlike.Where(k => dobs.Contains(k.DateOfBirth)), cancellationToken);
                await AddAsync(ids, soundAlike, cancellationToken);
            }
        }

        return ids;
    }

    /// <summary>
    /// The probe's name, then its aliases. For each, the whole surname is looked up before its
    /// parts, so a common part ("LLC", "AUTO", or a common half of a hyphenated surname) cannot
    /// fill the cap ahead of the exact name. A business name is compared whole (NameMatcher), so
    /// its parts are not looked up: its joined forms are, the organization form and the one names
    /// had before (roadmap 1.13, D10, A6), so a name whose keys were written before either is found.
    /// A stored key (an alias of a profile read from the index) is looked up as it is.
    /// </summary>
    private static List<NameVariant> NameVariants(NameMatchProfile probe, bool isBusiness)
    {
        var variants = new List<NameVariant>();
        foreach (var (last, first, isKey) in probe.Aliases
                     .Select(a => (a.LastOrBusinessName, a.FirstName, a.IsKey))
                     .Prepend((probe.LastOrBusinessName, probe.FirstName, false)))
        {
            if (isBusiness)
            {
                var joined = isKey
                    ? new[] { (last ?? string.Empty).Trim() }.Where(f => f.Length > 0).ToList()
                    : NameMatchKeyReadModel.OrganizationJoinedForms(last).ToList();
                if (joined.Count > 0)
                    variants.Add(new NameVariant([joined], string.Empty));
                continue;
            }

            var forms = MatchNormalizer.NameForms(last);
            if (forms.Count == 0)
                continue;

            var groups = new List<List<string>> { forms.Take(1).ToList() };
            if (forms.Count > 1)
                groups.Add(forms.Skip(1).ToList());

            variants.Add(new NameVariant(groups, MatchNormalizer.Name(first)));
        }

        return variants;
    }

    private async Task AddSsnMatchesAsync(
        HashSet<Guid> ids,
        NameMatchProfile probe,
        Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        var digits = MatchNormalizer.Digits(probe.SocialSecurityNumber);
        if (digits.Length != 9 || ids.Count >= CandidateLimit)
            return;

        // Stored as entered by the name screens: normally XXX-XX-XXXX, possibly bare digits.
        var dashed = $"{digits[..3]}-{digits[3..5]}-{digits[5..]}";
        var matches = await Names()
            .Where(n => n.JurisdictionId == jurisdictionId
                        && n.NameType == probe.NameType
                        && (n.SocialSecurityNumber == dashed || n.SocialSecurityNumber == digits))
            .OrderBy(n => n.Id)
            .Select(n => n.Id)
            .Take(CandidateLimit - ids.Count)
            .ToListAsync(cancellationToken);

        ids.UnionWith(matches);
    }

    private static async Task AddAsync(
        HashSet<Guid> ids,
        IQueryable<NameMatchKeyReadModel> keys,
        CancellationToken cancellationToken)
    {
        var remaining = CandidateLimit - ids.Count;
        if (remaining <= 0)
            return;

        var found = await keys
            .Select(k => k.NameId)
            .Distinct()
            .OrderBy(id => id)
            .Take(remaining + ids.Count) // ids already held may come back again
            .ToListAsync(cancellationToken);

        foreach (var id in found)
        {
            if (ids.Count >= CandidateLimit)
                break;
            ids.Add(id);
        }
    }

    private sealed record NameVariant(IReadOnlyList<List<string>> FormGroups, string First);
}

/// <summary>A name from the index and how it scored against the probe.</summary>
internal sealed record ScoredCandidate(NameReadModel Candidate, NameMatchResult Result);
