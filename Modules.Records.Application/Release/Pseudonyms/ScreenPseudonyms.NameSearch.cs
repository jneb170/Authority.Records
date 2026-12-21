using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Pseudonyms;

internal sealed partial class ScreenPseudonyms
{
    /// <summary>
    /// How many merges are followed from a victim's name to its surviving record, as <see cref="PrintPseudonyms"/> follows
    /// them; a longer chain is a data fault and stops there.
    /// </summary>
    private const int MaxMerges = 10;

    /// <summary>
    /// The name records that stand for a victim with a pseudonym in force on one of the agency's incidents (roadmap 1.14,
    /// D12), where its screens show pseudonyms: each pseudonym's own name and its involvement's current name (re-pointed by
    /// a relink or an unmerge), each followed through merges to its surviving record, as <see cref="PrintPseudonyms"/> takes
    /// them. Null when the screens show true names. Read to decide: the pseudonyms, their involvements and the names' merge
    /// links only, whatever the caller can read, as ids (one statement, and one more for each link of a merge chain); no
    /// incident, copy or arrest is loaded. The name searches take it through <see cref="ForNameSearchAsync"/>; 1.8's
    /// attachments take the same set (its specification's D12).
    /// </summary>
    /// <param name="settings">The agency's settings when the caller has read them already.</param>
    /// <exception cref="InvalidOperationException">With no active agency: the protections cannot be read.</exception>
    public static async Task<ProtectedNames?> ProtectedNamesAsync(
        IApplicationDbContext db, CancellationToken cancellationToken, AgencySettings? settings = null)
    {
        settings ??= await AgencySettings.ReadAsync(db, db.Access.AgencyId, cancellationToken);
        return settings.Effective(ConfigurationKeys.PseudonymOnScreens) == PseudonymScreens.On
            ? await VictimNamesAsync(db, InForce(db), cancellationToken)
            : null;
    }

    /// <summary>
    /// What a name search shows this caller (roadmap 1.14, D12, D13, A1): every lookup of the name index by what the caller
    /// typed (the search box's persons and organizations, the Names search, the Names list and its export and pickers, the
    /// jurisdiction's names) takes it, so no two answer differently. A caller without <see cref="Permissions.RecordsPseudonym"/>
    /// at any scope has every protected name left out; a holder has left out only the names of victims one of whose
    /// protecting incidents their grant does not cover, as <see cref="LoadAsync"/> decides an incident
    /// (<see cref="RecordScopeCheck.HoldsForAsync"/>), and the rows shown to them are recorded (<see cref="NameSearchScreen.ShownAsync"/>).
    /// With no active agency the protections cannot be read, so no name is let through.
    /// </summary>
    /// <param name="settings">The agency's settings when the caller has read them already.</param>
    public static async Task<NameSearchScreen> ForNameSearchAsync(
        IApplicationDbContext db, ICurrentUserContext user, CancellationToken cancellationToken, AgencySettings? settings = null)
    {
        var access = db.Access;
        if (access.AgencyId == Guid.Empty)
            return NameSearchScreen.NoName;
        if (await ProtectedNamesAsync(db, cancellationToken, settings) is not { } protectedNames)
            return NameSearchScreen.Nothing;

        if (!user.HasPermission(Permissions.RecordsPseudonym) || access.ScopeFor(Permissions.RecordsPseudonym) is not { } scope)
            return new NameSearchScreen(db, user, protectedNames, null);
        // Agency scope covers every incident without reading it, as the decision incident by incident does.
        if (scope == PermissionScope.Agency || SystemAccess.IsActive)
            return new NameSearchScreen(db, user, null, protectedNames);

        // The incidents the grant covers, read as RecordScopeCheck reads one (through the query filters, a deleted one only
        // for a reader of deleted incidents): one the caller cannot see is not covered, and its victims stay left out.
        var deleted = access.CanSeeDeletedIncidents;
        var covered = db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => !i.IsDeleted || deleted)
            .WhereInScope(access, scope, i => i.Id, i => i.OwningUnitId)
            .Select(i => i.Id);
        var uncovered = await VictimNamesAsync(db, InForce(db).Where(p => !covered.Contains(p.OwnerId)), cancellationToken);
        return new NameSearchScreen(db, user, uncovered, protectedNames);
    }

    /// <summary>
    /// For each name among <paramref name="nameIds"/>, the agency's pseudonyms in force that make it a protected name, as
    /// <see cref="ProtectedNamesAsync"/> takes them read backwards: those whose own name, or whose involvement's current name,
    /// is the name or one merged into it (at any link of the chain). Each with the incident it is recorded on. Read to decide,
    /// as ids only. Roadmap 1.8, D12 b: a protected name's files are withheld from a user whose <c>records.pseudonym</c> does not
    /// cover those incidents.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<(Guid PseudonymId, Guid IncidentId)>>> PseudonymsProtectingAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        // Each name merged, at any link, into one of these: the requested records it stands for now. A set, since two requested
        // names can be links of one chain (one merged into the other), and a pseudonym on the earlier protects both.
        var rootsOf = nameIds.Distinct().ToDictionary(id => id, id => new HashSet<Guid> { id });
        var frontier = rootsOf.Keys.ToList();
        // A requested name found again below another is walked a second time, so its own chain takes the later root too.
        for (var hops = 0; frontier.Count > 0 && hops < 2 * MaxMerges; hops++)
        {
            var batch = frontier;
            var merged = await db.Names.AsNoTracking().ReadToDecide(access)
                .Where(n => n.MergedIntoNameId != null && batch.Contains(n.MergedIntoNameId.Value))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToListAsync(cancellationToken);
            frontier = [];
            foreach (var name in merged)
            {
                if (!rootsOf.TryGetValue(name.Id, out var roots))
                    rootsOf[name.Id] = roots = [];
                var before = roots.Count;
                roots.UnionWith(rootsOf[name.Into]);
                if (roots.Count > before)
                    frontier.Add(name.Id);
            }
        }

        var names = rootsOf.Keys.ToList();
        var pseudonyms = InForce(db);
        var involvements = db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident);
        var found = await pseudonyms.Where(p => names.Contains(p.NameId))
            .Select(p => new { p.Id, p.OwnerId, p.NameId })
            .Concat(from p in pseudonyms
                    join i in involvements on p.InvolvementId equals i.Id
                    where names.Contains(i.NameId)
                    select new { p.Id, p.OwnerId, i.NameId })
            .ToListAsync(cancellationToken);

        return found
            .SelectMany(p => rootsOf[p.NameId].Select(root => (Root: root, p.Id, p.OwnerId)))
            .GroupBy(p => p.Root)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<(Guid PseudonymId, Guid IncidentId)>)g.Select(p => (p.Id, p.OwnerId)).Distinct().ToList());
    }

    /// <summary>The agency's pseudonyms in force on incidents, read to decide.</summary>
    private static IQueryable<VictimPseudonym> InForce(IApplicationDbContext db) =>
        db.VictimPseudonyms.AsNoTracking().ReadToDecide(db.Access)
            .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.WithdrawnAtUtc == null);

    /// <summary>
    /// The names <paramref name="pseudonyms"/> stand for: their own and their involvements', and the records those were merged
    /// into, followed to the end of each chain (a merge does not re-point a name merged earlier, so a chain of two merges is
    /// two links). Read as ids, not left as a subquery of the search: PostgreSQL costs a subquery under the search's join once
    /// a name, so a common surname's plan crossed the JIT threshold and took seconds to compile (1.14 PR 3b).
    /// </summary>
    private static async Task<ProtectedNames> VictimNamesAsync(
        IApplicationDbContext db, IQueryable<VictimPseudonym> pseudonyms, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var involvements = db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident);
        var recorded = await pseudonyms.Select(p => p.NameId)
            .Concat(from p in pseudonyms join i in involvements on p.InvolvementId equals i.Id select i.NameId)
            .Distinct().ToListAsync(cancellationToken);

        var names = new HashSet<Guid>(recorded);
        var batch = recorded;
        for (var hops = 0; batch.Count > 0 && hops < MaxMerges; hops++)
        {
            var links = batch;
            batch = (await db.Names.AsNoTracking().ReadToDecide(access)
                    .Where(n => n.MergedIntoNameId != null && links.Contains(n.Id))
                    .Select(n => n.MergedIntoNameId!.Value)
                    .Distinct().ToListAsync(cancellationToken))
                .Where(names.Add).ToList();
        }
        return new ProtectedNames(names);
    }

    /// <summary>
    /// For the names among <paramref name="nameIds"/> that stand for a victim with a pseudonym in force, how the screens show
    /// them to this caller (<see cref="ScreenSubstitution.Person"/>, which records each shown with the true name); null for
    /// the others.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, ScreenSubstitution.Shown>> PeopleAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var screens = await ForPeopleAsync(db, user, nameIds, cancellationToken);
        var shown = new Dictionary<Guid, ScreenSubstitution.Shown>();
        foreach (var id in nameIds)
        {
            var protecting = screens.IncidentsProtecting(id);
            // In a fixed order, so a victim with pseudonyms on several incidents is shown with the same one each time.
            if (protecting.Count > 0 && screens.For(protecting.Order().Cast<Guid?>()).Person(id) is { } person)
                shown[id] = person;
        }
        return shown;
    }
}

/// <summary>
/// The names that stand for victims with a pseudonym in force (<see cref="ScreenPseudonyms.ProtectedNamesAsync"/>): those the
/// pseudonyms and their involvements name, and the records those were merged into, at every link of the chain.
/// </summary>
internal sealed record ProtectedNames(IReadOnlySet<Guid> Ids)
{
    /// <summary><paramref name="names"/> without these: by record id, whatever reading matched them.</summary>
    public IQueryable<NameReadModel> LeftOut(IQueryable<NameReadModel> names)
    {
        if (Ids.Count == 0)
            return names;
        var ids = Ids.ToArray();
        return names.Where(n => !ids.Contains(n.Id));
    }

    /// <summary>Which of <paramref name="ids"/> are these.</summary>
    public IReadOnlyList<Guid> Among(IEnumerable<Guid> ids) => ids.Distinct().Where(Ids.Contains).ToList();
}

/// <summary>
/// What a lookup of the name index by what the caller typed shows them (roadmap 1.14, D12, D13, A1;
/// <see cref="ScreenPseudonyms.ForNameSearchAsync"/>). The lookup applies <see cref="Findable"/> to its query before ranking,
/// counting and paging, so its counts and pages stay honest, and passes the rows it returns to <see cref="ShownAsync"/>.
/// </summary>
internal sealed class NameSearchScreen
{
    /// <summary>The agency's screens show true names: nothing is left out, nothing recorded.</summary>
    public static readonly NameSearchScreen Nothing = new(null, null, null, null);

    /// <summary>No name at all: the caller works in no agency, whose pseudonyms decide (A1, A10).</summary>
    public static readonly NameSearchScreen NoName = new(null, null, null, null, listsNoName: true);

    private readonly IApplicationDbContext? _db;
    private readonly ICurrentUserContext? _user;
    private readonly ProtectedNames? _leftOut;
    private readonly ProtectedNames? _shownToHolder;

    /// <param name="leftOut">The names left out of every result for this caller.</param>
    /// <param name="shownToHolder">For a holder of <see cref="Permissions.RecordsPseudonym"/>: every protected name, so a row shown is recorded.</param>
    internal NameSearchScreen(
        IApplicationDbContext? db, ICurrentUserContext? user, ProtectedNames? leftOut, ProtectedNames? shownToHolder, bool listsNoName = false)
    {
        _db = db;
        _user = user;
        _leftOut = leftOut;
        _shownToHolder = shownToHolder;
        ListsNoName = listsNoName;
    }

    /// <summary>True when no name may be listed (the caller works in no agency).</summary>
    public bool ListsNoName { get; }

    /// <summary><paramref name="names"/> as this caller may find them: by record id, whatever reading would match.</summary>
    public IQueryable<NameReadModel> Findable(IQueryable<NameReadModel> names)
    {
        if (ListsNoName)
            return names.Where(_ => false);
        return _leftOut is null ? names : _leftOut.LeftOut(names);
    }

    /// <summary>
    /// The rows a response shows (all of them came through <see cref="Findable"/>): for a holder, each that stands for a victim
    /// with a pseudonym in force is shown with the true name, so it is named on the request's audit row (D13,
    /// <see cref="AuditScope.RecordProtectedShown"/>) and the request's typed text is kept there only as its token (D16,
    /// <see cref="AuditScope.WithholdTypedCriteria"/>). Returns how the screens show each such row, by name id.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A row <see cref="Findable"/> let through that the screens would hide from this caller: the two decisions differ, so the
    /// search fails rather than show it.
    /// </exception>
    public async Task<IReadOnlyDictionary<Guid, ScreenSubstitution.Shown>> ShownAsync(
        IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        if (_shownToHolder is null || _db is null || _user is null || nameIds.Count == 0)
            return new Dictionary<Guid, ScreenSubstitution.Shown>();
        var protectedIds = _shownToHolder.Among(nameIds);
        if (protectedIds.Count == 0)
            return new Dictionary<Guid, ScreenSubstitution.Shown>();

        var shown = await ScreenPseudonyms.PeopleAsync(_db, _user, protectedIds, cancellationToken);
        if (shown.Values.Any(s => s.Hide))
            // Only a change between the two reads of one request (a pseudonym recorded, a grant narrowed) can reach this; the
            // message names nothing, so a refused search tells the caller no more than an empty one.
            throw new InvalidOperationException("The search could not be completed. Try it again.");
        if (shown.Count > 0)
            AuditScope.Current?.WithholdTypedCriteria();
        return shown;
    }
}
