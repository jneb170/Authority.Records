using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Lookups;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Lookups;

/// <summary>What the log's rows are read for, which decides whom the victims' names are withheld from.</summary>
internal enum LookupLogUse
{
    /// <summary>A list on the screen: withheld from a reader without <c>records.pseudonym</c>.</summary>
    List,

    /// <summary>What was asked, opened: as <see cref="List"/>, and which victims' names a holder is shown goes on the audit row.</summary>
    Opening,

    /// <summary>A print or an export: withheld whoever makes it, as every paper and file of the product puts a pseudonym in the name's place.</summary>
    Copy,
}

/// <summary>What a lookup's row is judged by (<see cref="LookupProtectedNames"/>).</summary>
/// <param name="HoldsAsked">What was asked is still in it: a refused one never held it.</param>
internal sealed record LookupToJudge(Guid Id, string? RecordType, Guid? RecordId, bool HoldsAsked, IReadOnlyCollection<string> Tokens);

/// <summary>
/// A victim with a pseudonym in force and the lookup log (roadmap 1G.1, D32; Texas: Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1)): what was asked, the reason and
/// "run for" of a lookup are withheld from a reader without <c>records.pseudonym</c> in two cases. One: the lookup was run for a record that leads to a report with a pseudonym in force,
/// whoever or whatever was asked about, since a plate names nobody and still belongs to somebody. Two: what was asked is that victim's, by their name with their date of birth, by a number
/// on their name record, or by a vehicle the product already withholds for them (<see cref="VictimVehicles"/>). Worked out at each read, so a pseudonym recorded later withholds at once.
/// </summary>
/// <remarks>
/// What was asked is encrypted, so the second case is decided by the tokens beside it: the victims' own names and numbers are tokenized as a lookup's are and compared. A lookup whose
/// tokens cannot be compared (their key is gone, or there was none) is withheld (fails closed). Which records and people decide is read whatever the reader can see, and only the decision goes out.
/// </remarks>
internal sealed class LookupProtectedNames
{
    /// <summary>How many merges are followed; a longer chain is a data fault and stops there.</summary>
    private const int MaxMerges = 20;

    /// <summary>A pseudonym in force and the report it is on.</summary>
    internal sealed record Shield(Guid PseudonymId, Guid IncidentId);

    /// <param name="Hidden">Withheld from this reader.</param>
    /// <param name="Shields">The pseudonyms it comes under, for the audit trail of a holder who is shown it; empty where that could not be told.</param>
    internal sealed record Judgement(bool Hidden, IReadOnlyCollection<Shield> Shields)
    {
        public static readonly Judgement Free = new(false, []);
        public static readonly Judgement Undecided = new(true, []);
    }

    /// <summary>No pseudonym is in force, the agency's screens show true names, or the reader sees every one and nothing is recorded.</summary>
    private static readonly LookupProtectedNames None = new([], new HashSet<Guid>(), new Dictionary<string, HashSet<Shield>>(), new HashSet<string>(), []);

    private readonly ILookup<Guid, Shield> _onIncident;
    private readonly IReadOnlySet<Guid> _seenOn;
    private readonly IReadOnlyDictionary<string, HashSet<Shield>> _ofToken;
    private readonly IReadOnlySet<string> _keys;
    private readonly IReadOnlyList<(string Last, string First)> _names;

    private LookupProtectedNames(IReadOnlyCollection<Shield> shields, IReadOnlySet<Guid> seenOn, IReadOnlyDictionary<string, HashSet<Shield>> ofToken, IReadOnlySet<string> keys,
        IReadOnlyList<(string Last, string First)> names)
    {
        _onIncident = shields.ToLookup(s => s.IncidentId);
        (_seenOn, _ofToken, _keys, _names) = (seenOn, ofToken, keys, names);
    }

    public static async Task<LookupProtectedNames> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, IAuditIdentifierTokenLookup? tokenizer, LookupLogUse use, CancellationToken cancellationToken)
    {
        var access = db.Access;
        // The setting is of the screens: a copy never tells a victim's true name.
        if (use != LookupLogUse.Copy && !await PseudonymScreens.IsOnAsync(db, access.AgencyId, cancellationToken))
            return None;
        var pseudonyms = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
            .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.WithdrawnAtUtc == null)
            .Select(p => new { p.Id, p.OwnerId, p.NameId, p.InvolvementId }).ToListAsync(cancellationToken);
        if (pseudonyms.Count == 0)
            return None;

        var holder = use != LookupLogUse.Copy && user.HasPermission(Permissions.RecordsPseudonym);
        var seesAll = holder && access.ScopeFor(Permissions.RecordsPseudonym) == PermissionScope.Agency;
        if (seesAll && use != LookupLogUse.Opening)
            return None;
        var incidents = pseudonyms.Select(p => p.OwnerId).ToHashSet();
        var seenOn = seesAll ? incidents : new HashSet<Guid>();
        if (holder && !seesAll)
            // A grant the agency narrowed shows the names only on the reports it covers, as the screens decide it.
            foreach (var incident in incidents)
                if (await RecordScopeCheck.HoldsForAsync(db, user, Permissions.RecordsPseudonym, RecordTarget.Incident(incident), cancellationToken))
                    seenOn.Add(incident);

        var involvementIds = pseudonyms.Select(p => p.InvolvementId).ToList();
        var nameOnReport = await db.NameInvolvements.AsNoTracking().ReadToDecide(access).Where(i => involvementIds.Contains(i.Id))
            .Select(i => new { i.Id, i.NameId }).ToDictionaryAsync(i => i.Id, i => i.NameId, cancellationToken);
        var people = new People();
        foreach (var p in pseudonyms)
        {
            var shield = new Shield(p.Id, p.OwnerId);
            people.Add(p.NameId, shield);
            if (nameOnReport.TryGetValue(p.InvolvementId, out var now))
                people.Add(now, shield);
        }
        await people.FollowMergesAsync(db, cancellationToken);
        var known = await FactsAsync(db, people, cancellationToken);
        // A duplicate that nobody has merged names the victim as well as their own record does.
        var knownAs = known.GroupBy(k => people.PersonOf(k.NameId)).Select(g => new VictimVehicles.KnownAs(
            g.Key, g.SelectMany(k => k.Names).Distinct().ToList(), g.SelectMany(k => k.Births).Select(d => d.Date).ToHashSet())).ToList();
        foreach (var (duplicate, person) in await VictimVehicles.DuplicatesAsync(db, knownAs, cancellationToken))
            people.AddDuplicate(duplicate, person);
        known = await FactsAsync(db, people, cancellationToken);

        var tokens = new Dictionary<string, HashSet<Shield>>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (tokenizer is not null)
        {
            // Which keys can be compared at all: said by the tokens of any value.
            keys.UnionWith((await tokenizer.TokensForAsync(AuditIdentifier.SerialNumber, "0", cancellationToken)).Select(AuditIdentifierTokens.KeyTagOf).OfType<string>());
            async Task AddAsync(AuditIdentifier kind, string? value, Guid person)
            {
                if (string.IsNullOrWhiteSpace(value))
                    return;
                foreach (var token in await tokenizer.TokensForAsync(kind, value, cancellationToken))
                {
                    if (!tokens.TryGetValue(token, out var shields))
                        tokens[token] = shields = [];
                    shields.UnionWith(people.ShieldsOf(person));
                }
            }
            foreach (var k in known)
            {
                var person = people.PersonOf(k.NameId);
                // A surname of two parts is asked by either, as the name index finds it.
                foreach (var last in k.Names.Select(n => n.Last).OfType<string>().SelectMany(l => MatchNormalizer.NameForms(l).Append(l)).Distinct(StringComparer.OrdinalIgnoreCase))
                    foreach (var born in k.Births.Distinct())
                        await AddAsync(AuditIdentifier.SurnameAndBirthDate, LookupFields.SurnameAndBirthDate(last, DateOnly.FromDateTime(born)), person);
                await AddAsync(AuditIdentifier.SocialSecurityNumber, k.SocialSecurityNumber, person);
                await AddAsync(AuditIdentifier.DriversLicenseNumber, k.DriversLicenseNumber, person);
                await AddAsync(AuditIdentifier.FbiNumber, k.FbiNumber, person);
                // What kind each other number is, the agency's own list says: a lookup asks by four kinds, so it is each of them.
                foreach (var number in k.OtherNumbers)
                    foreach (var kind in new[] { AuditIdentifier.StateIdNumber, AuditIdentifier.FbiNumber, AuditIdentifier.DriversLicenseNumber, AuditIdentifier.SocialSecurityNumber })
                        await AddAsync(kind, number, person);
            }
            foreach (var (person, vehicles) in await VictimVehicles.OfAsync(db, people.All, cancellationToken))
            {
                foreach (var plate in vehicles.Plates)
                    await AddAsync(AuditIdentifier.PlateNumber, plate, person);
                foreach (var number in vehicles.Vins.Concat(vehicles.OwnerAppliedNumbers))
                    await AddAsync(AuditIdentifier.SerialNumber, number, person);
            }
        }
        // Whole names, for what somebody typed: those of victims whom this reader may not see.
        var hiddenNames = known.Where(k => people.ShieldsOf(people.PersonOf(k.NameId)).Any(s => !seenOn.Contains(s.IncidentId)))
            .SelectMany(k => k.Names).Select(n => (Last: Words(n.Last), First: Words(n.First))).Where(n => n.Last.Length > 0 && n.First.Length > 0).Distinct().ToList();
        return new LookupProtectedNames(pseudonyms.Select(p => new Shield(p.Id, p.OwnerId)).ToList(), seenOn, tokens, keys, hiddenNames);
    }

    /// <summary>How each of <paramref name="rows"/> stands to the victims' names, for this reader.</summary>
    public async Task<IReadOnlyDictionary<Guid, Judgement>> JudgeAsync(IApplicationDbContext db, IReadOnlyCollection<LookupToJudge> rows, CancellationToken cancellationToken)
    {
        if (_onIncident.Count == 0)
            return rows.ToDictionary(r => r.Id, _ => Judgement.Free);
        var asked = rows.Where(r => r.HoldsAsked).ToList();
        var incidentsOf = await IncidentsOfAsync(db, asked.Where(r => r.RecordId is not null).Select(r => (r.RecordType!, r.RecordId!.Value)).Distinct().ToList(), cancellationToken);
        return rows.ToDictionary(r => r.Id, r =>
        {
            if (!r.HoldsAsked)
                return Judgement.Free;
            var shields = new HashSet<Shield>();
            if (r is { RecordType: { } type, RecordId: { } id })
                shields.UnionWith(incidentsOf(type, id).SelectMany(i => _onIncident[i]));
            foreach (var token in r.Tokens)
                if (_ofToken.TryGetValue(token, out var ofVictim))
                    shields.UnionWith(ofVictim);
            // Every kind of lookup asks by an identifier, so one without a token, or with one no key here made, cannot be compared.
            var compared = r.Tokens.Count > 0 && r.Tokens.All(t => AuditIdentifierTokens.KeyTagOf(t) is { } key && _keys.Contains(key));
            if (!compared && _onIncident.Any(i => !_seenOn.Contains(i.Key)))
                return Judgement.Undecided with { Shields = shields };
            return shields.Count == 0 ? Judgement.Free : new Judgement(shields.Any(s => !_seenOn.Contains(s.IncidentId)), shields);
        });
    }

    /// <summary>Somebody typed a victim's whole name in it, whom this reader may not see.</summary>
    public bool Names(string? typed)
    {
        if (_names.Count == 0 || string.IsNullOrWhiteSpace(typed))
            return false;
        var words = $" {Words(typed)} ";
        return _names.Any(n => words.Contains($" {n.Last} ", StringComparison.Ordinal) && words.Contains($" {n.First} ", StringComparison.Ordinal));
    }

    /// <summary>Names on the request's audit row each pseudonym whose victim's name may have been shown to a holder (1.27).</summary>
    public static void RecordShown(Judgement judgement)
    {
        foreach (var id in judgement.Shields.Select(s => s.PseudonymId).Distinct())
            AuditScope.Current?.RecordProtectedShown(AuditSubject.ById(AuditSubjects.VictimPseudonym, id));
    }

    /// <summary>
    /// The incidents each record leads to: itself, an arrest's, a citation's, a case's and a contact's as the screens take them (<see cref="PrintPseudonyms.IncidentsOfLinksAsync"/>), and
    /// through what it is linked to, a warrant's, an evidence item's and a call's.
    /// </summary>
    /// <remarks>
    /// Behind a citation, one the reader cannot open does not count (the owner's rulings of 26 December 2026, <see cref="ScreenPseudonyms.ReportsHidingAVictimAsync"/>): the citation does not
    /// say that there is one, and a lookup withheld for it would. What was asked is still compared with that victim's.
    /// </remarks>
    private static async Task<Func<string, Guid, IReadOnlyList<Guid>>> IncidentsOfAsync(
        IApplicationDbContext db, IReadOnlyList<(string Type, Guid Id)> records, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var linksOf = await LookupReasonRecords.LinksAsync(db, records.Where(r => r.Type != FieldContact.RecordType).ToList(), cancellationToken);

        var contacts = await PrintPseudonyms.IncidentsOfContactsAsync(
            db, records.Where(r => r.Type == FieldContact.RecordType).Select(r => r.Id).ToList(), cancellationToken);
        var linked2 = await PrintPseudonyms.IncidentsOfLinksAsync(db, linksOf.Select(l => (l.LinkType, l.LinkId)).Distinct().ToList(), cancellationToken);
        var cited = linksOf.Where(l => l.LinkType == InvolvementOwnerTypes.Citation).SelectMany(l => linked2(l.LinkType, l.LinkId)).Distinct().ToList();
        var open = cited.Count == 0 ? [] : await db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(access)
            .Where(i => cited.Contains(i.Id)).Select(i => i.Id).ToHashSetAsync(cancellationToken);
        var found = linksOf.SelectMany(l => linked2(l.LinkType, l.LinkId).Where(i => l.LinkType != InvolvementOwnerTypes.Citation || open.Contains(i)).Select(i => (Record: (l.Type, l.Id), Incident: i)))
            .Concat(contacts.SelectMany(c => c.Value.Select(i => (Record: (Type: FieldContact.RecordType, Id: c.Key), Incident: i))))
            .ToLookup(l => l.Record, l => l.Incident);
        return (type, id) => found[(type, id)].Distinct().ToList();
    }

    /// <param name="Names">As the record says them now, its aliases, and as the reports copied them.</param>
    private sealed record Facts(Guid NameId, IReadOnlyList<(string? Last, string? First)> Names, IReadOnlyList<DateTime> Births, string? SocialSecurityNumber, string? DriversLicenseNumber,
        string? FbiNumber, IReadOnlyList<string> OtherNumbers);

    private static async Task<IReadOnlyList<Facts>> FactsAsync(IApplicationDbContext db, People people, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var ids = people.All.Keys.ToList();
        var copies = (await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && ids.Contains(i.NameId) && i.Snapshot != null)
                .Select(i => new { i.NameId, i.Snapshot!.LastOrBusinessName, i.Snapshot.FirstName, i.Snapshot.DateOfBirth }).ToListAsync(cancellationToken))
            .ToLookup(c => c.NameId);
        var records = db.Names.AsNoTracking().ReadToDecide(access).Where(n => ids.Contains(n.Id));
        var names = await records.Select(n => new { n.Id, n.LastOrBusinessName, n.FirstName, n.DateOfBirth, n.SocialSecurityNumber, n.DriversLicenseNumber, n.FbiNumber })
            .ToListAsync(cancellationToken);
        var aliases = (await records.SelectMany(n => n.Aliases, (n, a) => new { n.Id, a.LastOrBusinessName, a.FirstName }).ToListAsync(cancellationToken)).ToLookup(a => a.Id);
        var births = (await records.SelectMany(n => n.AdditionalDatesOfBirth, (n, d) => new { n.Id, d.DateOfBirth }).ToListAsync(cancellationToken)).ToLookup(d => d.Id, d => d.DateOfBirth);
        var numbers = (await records.SelectMany(n => n.Identifiers, (n, i) => new { n.Id, i.Value }).ToListAsync(cancellationToken)).ToLookup(i => i.Id, i => i.Value);
        return names.Select(n => new Facts(n.Id,
            [((string?)n.LastOrBusinessName, n.FirstName), .. aliases[n.Id].Select(a => ((string?)a.LastOrBusinessName, a.FirstName)),
                .. copies[n.Id].Select(c => ((string?)c.LastOrBusinessName, c.FirstName))],
            [.. births[n.Id], .. n.DateOfBirth is { } born ? new[] { born } : [], .. copies[n.Id].Select(c => c.DateOfBirth).OfType<DateTime>()],
            n.SocialSecurityNumber, n.DriversLicenseNumber, n.FbiNumber, numbers[n.Id].ToList())).ToList();
    }

    /// <summary>Its words in capitals, without accents, one space between them: how two writings of a name are compared.</summary>
    private static string Words(string? text)
    {
        var plain = new StringBuilder();
        foreach (var c in (text ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '’')
                continue;
            plain.Append(char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : ' ');
        }
        return string.Join(' ', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The name records that stand for the victims, each person's under one of them, with the pseudonyms that person has.</summary>
    private sealed class People
    {
        private readonly Dictionary<Guid, Guid> _personOf = [];
        private readonly Dictionary<Guid, HashSet<Shield>> _shields = [];

        public IReadOnlyDictionary<Guid, Guid> All => _personOf;
        public Guid PersonOf(Guid nameId) => _personOf[nameId];
        public IReadOnlySet<Shield> ShieldsOf(Guid person) => _shields[person];

        public void Add(Guid nameId, Shield shield)
        {
            if (_personOf.TryAdd(nameId, nameId))
                _shields[nameId] = [];
            _shields[_personOf[nameId]].Add(shield);
        }

        /// <summary>A record that says the same name as two victims is both of theirs.</summary>
        public void AddDuplicate(Guid nameId, Guid person)
        {
            // The person may have been joined with another since the duplicates were worked out.
            person = _personOf[person];
            if (_personOf.TryAdd(nameId, person) || _personOf[nameId] == person)
                return;
            Join(_personOf[nameId], person);
        }

        private void Join(Guid one, Guid other)
        {
            if (one == other)
                return;
            _shields[one].UnionWith(_shields[other]);
            _shields.Remove(other);
            foreach (var name in _personOf.Where(p => p.Value == other).Select(p => p.Key).ToList())
                _personOf[name] = one;
        }

        /// <summary>To the record a name was merged into, and back to every name merged into that.</summary>
        public async Task FollowMergesAsync(IApplicationDbContext db, CancellationToken cancellationToken)
        {
            var frontier = _personOf.Keys.ToList();
            for (var hops = 0; frontier.Count > 0 && hops < MaxMerges; hops++)
            {
                var batch = frontier;
                var links = await db.Names.AsNoTracking().ReadToDecide(db.Access)
                    .Where(n => n.MergedIntoNameId != null && (batch.Contains(n.Id) || batch.Contains(n.MergedIntoNameId.Value)))
                    .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToListAsync(cancellationToken);
                frontier = [];
                foreach (var link in links)
                    foreach (var (known, other) in new[] { (link.Id, link.Into), (link.Into, link.Id) })
                        if (_personOf.TryGetValue(known, out var person))
                        {
                            if (_personOf.TryAdd(other, person))
                                frontier.Add(other);
                            else
                                Join(person, _personOf[other]);
                        }
            }
        }
    }
}
