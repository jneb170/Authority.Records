using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>The values of <see cref="ConfigurationKeys.PseudonymOnScreens"/> (roadmap 1.27).</summary>
public static class PseudonymScreens
{
    public const string On = "On";
    public const string Off = "Off";

    /// <summary>The value in its stored form, any case; null when it is neither.</summary>
    public static string? Parse(string? value) => value?.Trim() switch
    {
        { } v when v.Equals(On, StringComparison.OrdinalIgnoreCase) => On,
        { } v when v.Equals(Off, StringComparison.OrdinalIgnoreCase) => Off,
        _ => null,
    };

    /// <summary>
    /// What the application uses: the stored value, unless it is unreadable or turns off what the state's law requires
    /// (<see cref="StateProfile.RequiresPseudonymOnInternalRecords"/>), when it is the default.
    /// </summary>
    public static string Resolve(string? stored, StateProfile state)
    {
        var parsed = Parse(stored);
        if (state.RequiresPseudonymOnInternalRecords)
            return On;
        return parsed ?? Off;
    }

    /// <summary>Why a change to text shown with a victim's details replaced is refused (roadmap 1.27).</summary>
    public const string TextWithheldMessage =
        "This text names a victim who has a pseudonym, so it is shown with their details replaced. Only a user who may see the victim's name can change it.";

    /// <summary>
    /// The code of that refusal of a location's text, of an address copied from one onto an arrest or a citation, of who a juvenile was released to, or of what was typed on a warrant,
    /// which the audit row keeps: only what hides something is refused so, and the log leaves the row out for a reader who may not know which do (<c>AuditLogNameRows.WithoutThoseOnlyAProtectedNameGets</c>).
    /// </summary>
    public const string TextWithheldCode = "pseudonym-text-withheld";

    /// <summary>
    /// Why a text is refused that still holds what a form opened earlier was shown in place of a victim's details, now that the record
    /// shows it whole: saving it would lose what it stands for. Or it was typed, which nothing tells from the first: hence the two ways out.
    /// </summary>
    public const string TextOutdatedMessage =
        $"This text holds {PseudonymText.Withheld} in place of something the record may now show. Load the record again, or take it out if you typed it.";

    /// <summary>As <see cref="TextOutdatedMessage"/>, for a pseudonym that has been withdrawn since the form was opened (<c>[A.B.]</c>).</summary>
    public const string PseudonymOutdatedMessage =
        "This text holds a pseudonym that was withdrawn, in place of a name the record now shows. Load the record again, or take it out if you typed it.";

    /// <summary>
    /// Why a change to the person a segment or entry is linked to is refused when that person is a victim the screen hid
    /// (roadmap 1.27): the same answer whoever is named, so a guess at the hidden person is never confirmed.
    /// </summary>
    public const string LinkWithheldMessage =
        "This person is a victim who has a pseudonym. Only a user who may see the victim's name can change who is linked here.";

    /// <summary>
    /// Why a change to a vehicle that leads back to a victim, shown to the caller without its record and plate, is refused (the
    /// owner's ruling of 23 December 2026): the same answer whichever plate or vehicle is sent.
    /// </summary>
    public const string VehicleWithheldMessage =
        "This vehicle leads back to a victim who has a pseudonym. Only a user who may see the victim's name can change its record or plate here.";

    /// <summary>The code of a refusal to take away the role that hides a victim's vehicle (<see cref="VehicleRoleHeldMessage"/>).</summary>
    public const string VehicleRoleHeldCode = "involvement.vehicle.pseudonym";

    public const string VehicleRoleHeldMessage =
        "This is listed as the vehicle of a victim who has a pseudonym. Only a user who may see the victim's name can change its role or take it off the report.";

    /// <summary>Whether the agency's internal screens show victim pseudonyms in place of the names.</summary>
    public static async Task<bool> IsOnAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.PseudonymOnScreens) == On;
}

/// <summary>
/// The victim pseudonyms an internal screen honours (roadmap 1.27; Texas: Code Crim. Proc. arts. 58.103(d)(1),
/// 58.153(c)(1), 58.253(c)(1)). Where the agency's screens show pseudonyms (<see cref="PseudonymScreens"/>), a query that
/// ties a person to an incident on which they have a pseudonym in force, in any role, shows the pseudonym in place of
/// their name, withholds their date of birth, address and phone, gives no id that leads to their name record, and has
/// their name replaced in free text, all as the internal prints do (<see cref="PrintPseudonyms"/>, which finds them). A
/// user holding <see cref="Permissions.RecordsPseudonym"/> (by default those assisting the investigation and the records
/// unit) sees the true name with the pseudonym beside it, and each pseudonym whose victim's true name a request showed
/// them is named on that request's audit row (<see cref="AuditScope.RecordProtectedShown"/>).
/// </summary>
/// <remarks>
/// Enforced in the queries, so the Blazor pages, the React screens and the HTTP API show the same. Unlike a print, a screen
/// keeps the incident's own location even where it is the victim's home: it is the scene, which those working the incident
/// need; another person's copy of the victim's address or phone is withheld as on the print. Read to decide, as the
/// prints are: what decides is never shown, only the pseudonym. The citation form and the prosecutor's filing packet keep
/// the true name (the owner's ruling of 6 December 2026): they do not use this.
/// </remarks>
internal sealed partial class ScreenPseudonyms
{
    /// <summary>Nothing to honour: the screens show true names, or no incident given has a pseudonym in force.</summary>
    public static readonly ScreenPseudonyms None = new(PrintPseudonyms.None, new HashSet<Guid>(), new HashSet<Guid>());

    private readonly PrintPseudonyms _pseudonyms;
    private readonly IReadOnlySet<Guid> _protecting;
    private readonly IReadOnlySet<Guid> _seenOn;

    /// <param name="protecting">The incidents read that have a pseudonym in force.</param>
    /// <param name="seenOn">Those on which the caller holds <see cref="Permissions.RecordsPseudonym"/> at a scope covering them.</param>
    private ScreenPseudonyms(PrintPseudonyms pseudonyms, IReadOnlySet<Guid> protecting, IReadOnlySet<Guid> seenOn)
    {
        _pseudonyms = pseudonyms;
        _protecting = protecting;
        _seenOn = seenOn;
    }

    /// <summary>No incident read has a pseudonym in force, or the agency's screens show true names.</summary>
    public bool IsEmpty => _pseudonyms.IsEmpty;

    /// <summary>The pseudonyms in force on <paramref name="incidentIds"/>, where the agency's screens show them.</summary>
    /// <param name="asking"><inheritdoc cref="PrintPseudonyms.LoadAsync" path="/param[@name='asking']"/></param>
    public static async Task<ScreenPseudonyms> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<Guid?> incidentIds, CancellationToken cancellationToken,
        IEnumerable<Guid?>? asking = null)
    {
        var ids = incidentIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return None;
        // Most records have none: one read decides that before the agency's setting is read.
        var protecting = (await db.VictimPseudonyms.AsNoTracking().ReadToDecide(db.Access)
                .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && ids.Contains(x.OwnerId) && x.WithdrawnAtUtc == null)
                .Select(x => x.OwnerId).Distinct().ToListAsync(cancellationToken))
            .ToHashSet();
        if (protecting.Count == 0 || !await PseudonymScreens.IsOnAsync(db, db.Access.AgencyId, cancellationToken))
            return None;
        var pseudonyms = await PrintPseudonyms.LoadAsync(db, protecting.Cast<Guid?>(), cancellationToken, asking);
        if (pseudonyms.IsEmpty)
            return None;
        // The permission at the scope a role holds it (own, assigned, unit, division or agency), incident by incident: a
        // grant the agency narrowed shows the true name only on the incidents it covers.
        var seenOn = new HashSet<Guid>();
        if (user.HasPermission(Permissions.RecordsPseudonym))
            foreach (var incident in protecting)
                if (await RecordScopeCheck.HoldsForAsync(db, user, Permissions.RecordsPseudonym, RecordTarget.Incident(incident), cancellationToken))
                    seenOn.Add(incident);
        return new ScreenPseudonyms(pseudonyms, protecting, seenOn);
    }

    /// <summary>
    /// What a screen about <paramref name="incidentIds"/> shows: every victim with a pseudonym on any of them. The caller
    /// sees the true names only when their permission covers every one of those incidents that has a pseudonym in force.
    /// </summary>
    public ScreenSubstitution For(IEnumerable<Guid?> incidentIds)
    {
        if (IsEmpty)
            return ScreenSubstitution.Nothing;
        var ids = incidentIds.OfType<Guid>().Distinct().ToList();
        return new ScreenSubstitution(_pseudonyms.For(ids.Cast<Guid?>()), ids.Where(_protecting.Contains).All(_seenOn.Contains));
    }

    /// <inheritdoc cref="For(IEnumerable{Guid?})"/>
    public ScreenSubstitution For(Guid? incidentId) => For([incidentId]);

    /// <summary>
    /// What a reader of a filing packet already sent is shown of the text of a record that is on <paramref name="incidentIds"/> besides the case's
    /// own incident (<see cref="PrintPseudonyms.ForOthersOn"/>): a pseudonym recorded on another of them since counts at once.
    /// </summary>
    public ScreenSubstitution ForOthersOn(
        IReadOnlyCollection<Guid?> incidentIds, Guid caseIncidentId, Guid defendantNameId, IReadOnlyCollection<Guid> onCaseIncident) => IsEmpty
        ? ScreenSubstitution.Nothing
        : new ScreenSubstitution(_pseudonyms.ForOthersOn(incidentIds, caseIncidentId, defendantNameId, onCaseIncident),
            incidentIds.OfType<Guid>().Where(id => id != caseIncidentId && _protecting.Contains(id)).All(_seenOn.Contains));

    /// <summary>
    /// The incidents on which the person <paramref name="nameId"/> names (resolved through merges) has a pseudonym in
    /// force, among those read.
    /// </summary>
    public IReadOnlySet<Guid> IncidentsProtecting(Guid nameId) => _pseudonyms.IncidentsProtecting(nameId);

    /// <summary>
    /// The incidents whose free text a search may not match or a list may not be ordered by for this caller (roadmap
    /// 1.27): those with a pseudonym in force, where the agency's screens show pseudonyms, less those on which the caller
    /// holds <see cref="Permissions.RecordsPseudonym"/> at a scope covering them (as <see cref="LoadAsync"/> decides). A
    /// true name typed into a search would otherwise find the report whose text the caller is shown with it replaced, and
    /// so tie the name to it; an order by that text would hint at it. A subquery, read to decide; null when nothing is
    /// hidden (the screens show true names, or the caller holds the permission agency-wide).
    /// </summary>
    public static async Task<IQueryable<Guid>?> IncidentsHidingTextAsync(
        IApplicationDbContext db, ICurrentUserContext user, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (!await PseudonymScreens.IsOnAsync(db, access.AgencyId, cancellationToken))
            return null;
        var protecting = db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
            .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.WithdrawnAtUtc == null)
            .Select(p => p.OwnerId);
        if (!user.HasPermission(Permissions.RecordsPseudonym) || access.ScopeFor(Permissions.RecordsPseudonym) is not { } scope)
            return protecting;
        if (scope == PermissionScope.Agency)
            return null;
        var covered = IncidentsCovered(db, access, scope);
        return protecting.Where(id => !covered.Contains(id));
    }

    /// <summary>
    /// Whether any victim's name is hidden from this caller, on whichever of the agency's incidents, one they cannot open included
    /// (<see cref="IncidentsHidingTextAsync"/>). For a request that must be answered alike whoever is named in it: it says nothing of which name, or
    /// which incident.
    /// </summary>
    public static async Task<bool> HidesAnyoneAsync(IApplicationDbContext db, ICurrentUserContext user, CancellationToken cancellationToken) =>
        await IncidentsHidingTextAsync(db, user, cancellationToken) is { } hiding && await hiding.AnyAsync(cancellationToken);

    /// <summary>
    /// The incidents a grant of <see cref="Permissions.RecordsPseudonym"/> at <paramref name="scope"/> covers, as
    /// <see cref="RecordScopeCheck"/> decides one: a deleted one only for a reader of deleted incidents. It says so itself, because
    /// a query that reads to decide switches the soft-delete filter off for all of it.
    /// </summary>
    private static IQueryable<Guid> IncidentsCovered(IApplicationDbContext db, RecordAccess access, PermissionScope scope)
    {
        var deleted = access.CanSeeDeletedIncidents;
        return db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => !i.IsDeleted || deleted)
            .WhereInScope(access, scope, i => i.Id, i => i.OwningUnitId)
            .Select(i => i.Id);
    }

    /// <summary>
    /// The incidents as a screen shows them (roadmap 1.27): each one's description, void reason and reopen reason with the
    /// details of a victim with a pseudonym in force on it replaced, unless the caller may see them (audited).
    /// </summary>
    /// <param name="forEdit">
    /// The incident's own page, which edits the description: a caller who sees the true name is also given the description
    /// as corrected (<see cref="IncidentDto.DescriptionWithPseudonym"/>).
    /// </param>
    public static async Task<IReadOnlyList<IncidentDto>> IncidentsAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<IncidentDto> incidents, CancellationToken cancellationToken,
        bool forEdit = false)
    {
        if (incidents.Count == 0)
            return incidents;
        var screens = await LoadAsync(db, user, incidents.Select(i => (Guid?)i.Id), cancellationToken);
        return screens.IsEmpty ? incidents : incidents.Select(i => i.Screened(screens.For(i.Id), forEdit)).ToList();
    }

    /// <inheritdoc cref="IncidentsAsync"/>
    public static async Task<IncidentDto?> IncidentAsync(
        IApplicationDbContext db, ICurrentUserContext user, IncidentDto? incident, CancellationToken cancellationToken, bool forEdit = false) =>
        incident is null ? null : (await IncidentsAsync(db, user, [incident], cancellationToken, forEdit))[0];

    /// <summary>
    /// Incident summaries as a screen shows them (roadmap 1.27). A case keeps its incident's description cut at
    /// <paramref name="maxLength"/>, and the cut can fall inside a victim's name, phone or date of birth, whose part is no
    /// longer found. So for a caller who may not see a victim's details, a summary cut short is screened from the incident's
    /// whole description, read as the caller reads the incident (it is shown, screened, so never read to decide), and cut
    /// after; one whose incident the caller cannot read has its cut word dropped instead (<see cref="ScreenSubstitution.Excerpt"/>).
    /// </summary>
    public static async Task<Func<Guid, string?, string?>> SummariesAsync(
        IApplicationDbContext db, ScreenPseudonyms screens, IEnumerable<(Guid IncidentId, string? Summary)> rows, int maxLength,
        CancellationToken cancellationToken)
    {
        var cut = screens.IsEmpty
            ? []
            : rows.Where(r => r.Summary is { } summary && summary.Length >= maxLength
                    && screens.For(r.IncidentId) is { IsNothing: false, SeesTrueName: false })
                .Select(r => r.IncidentId).Distinct().ToList();
        var whole = cut.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(i => cut.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.Description, cancellationToken);
        return (incidentId, summary) =>
        {
            var screen = screens.For(incidentId);
            if (whole.TryGetValue(incidentId, out var description) && screen.Text(description) is { } shown)
                return shown.Length > maxLength ? shown[..maxLength] : shown;
            return screen.Excerpt(summary, maxLength);
        };
    }

    /// <summary>
    /// The incidents whose pseudonyms a record's people and text are shown under: an incident itself, or the incidents an
    /// arrest or a field contact is linked to (a field contact's linked arrests' and citations' too), whatever the caller can see (the prints read
    /// them the same way). A citation's own screens keep
    /// the true name (the owner's ruling of 6 December 2026), so a citation gives none.
    /// </summary>
    public static async Task<IReadOnlyList<Guid?>> IncidentsOfAsync(
        IApplicationDbContext db, string? ownerType, Guid ownerId, CancellationToken cancellationToken) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => [ownerId],
        InvolvementOwnerTypes.Arrest => (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [ownerId], cancellationToken))[ownerId].Cast<Guid?>().ToList(),
        // Those a field contact is linked to, and those of the arrests and citations it is linked to (roadmap 1.17; FieldContactPseudonyms).
        FieldContact.RecordType => (await PrintPseudonyms.IncidentsOfContactsAsync(db, [ownerId], cancellationToken))[ownerId].Cast<Guid?>().ToList(),
        _ => [],
    };

    /// <summary>The incidents whose pseudonyms a narrative is shown under: those of every record it is written on.</summary>
    public static async Task<IReadOnlyList<Guid?>> IncidentsOfNarrativeAsync(
        IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken) =>
        (await IncidentsOfNarrativesAsync(db, [narrativeId], cancellationToken)).GetValueOrDefault(narrativeId, []);

    /// <summary>
    /// The person a name record stands for as the name print shows them (roadmap 1.27, the owner's ruling of 6 December
    /// 2026): null when they have no pseudonym in force on any incident; otherwise the pseudonym, and whether this caller
    /// may see the true name on every such incident (<see cref="ScreenSubstitution.Shown.Hide"/> false). The print shows
    /// no true name to anyone, so nothing is recorded. The record is matched with every name merged into it, and a record
    /// merged away is matched as the name it went into (classic retirement B10): a merge moves its links there, so a
    /// pseudonym recorded since names only the survivor, and the duplicate is the same person.
    /// </summary>
    public static async Task<ScreenSubstitution.Shown?> ForNameAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid nameId, CancellationToken cancellationToken)
    {
        var (person, protecting, screens) = await ProtectingAsync(db, user, nameId, cancellationToken);
        return protecting.Count == 0 ? null : screens.For(protecting.Cast<Guid?>()).PersonWithoutReveal(person);
    }

    /// <summary>
    /// The incidents that make <see cref="ForNameAsync"/> show the person by a pseudonym: what a print that names them loads its own substitution
    /// from, for the text beside the name.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> IncidentsProtectingNameAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid nameId, CancellationToken cancellationToken) =>
        (await ProtectingAsync(db, user, nameId, cancellationToken)).Incidents;

    private static async Task<(Guid Person, IReadOnlySet<Guid> Incidents, ScreenPseudonyms Screens)> ProtectingAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid nameId, CancellationToken cancellationToken)
    {
        var person = (await StandForAsync(db, [nameId], cancellationToken))[nameId];
        var screens = await ForPeopleAsync(db, user, [person], cancellationToken);
        return (person, screens.IncidentsProtecting(person), screens);
    }

    /// <summary>
    /// Those of the name records <paramref name="nameIds"/> that <see cref="ForNameAsync"/> shows this caller by a pseudonym and not by the true name. Nothing is shown, so
    /// nothing is recorded.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> HiddenAmongAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var people = await StandForAsync(db, nameIds, cancellationToken);
        var screens = await ForPeopleAsync(db, user, people.Values.Distinct().ToList(), cancellationToken);
        return people.Where(p => screens.IncidentsProtecting(p.Value) is { Count: > 0 } protecting
                && screens.For(protecting.Cast<Guid?>()).PersonWithoutReveal(p.Value) is { Hide: true })
            .Select(p => p.Key).ToHashSet();
    }

    /// <summary>The name each of these was merged into, at the end of the chain; itself where it was not merged.</summary>
    private static async Task<Dictionary<Guid, Guid>> StandForAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var people = nameIds.Distinct().ToDictionary(id => id, id => id);
        for (var hops = 0; hops < MaxMerges; hops++)
        {
            // Read to decide, whatever the caller may see: the survivor's visibility does not change who the record stands for.
            var from = people.Values.Distinct().ToList();
            var into = await db.Names.AsNoTracking().ReadToDecide(db.Access)
                .Where(n => from.Contains(n.Id) && n.MergedIntoNameId != null)
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToDictionaryAsync(n => n.Id, n => n.Into, cancellationToken);
            if (into.Count == 0)
                break;
            foreach (var (id, person) in people.ToList())
                if (into.TryGetValue(person, out var next))
                    people[id] = next;
        }
        return people;
    }

    /// <summary>
    /// The pseudonyms in force on every incident the people <paramref name="nameIds"/> name are on, each with every name
    /// merged into it (as the pseudonym's own name or as an involvement's), where the agency's screens show them: what
    /// decides each person as <see cref="ForNameAsync"/> decides one.
    /// </summary>
    private static async Task<ScreenPseudonyms> ForPeopleAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var names = new HashSet<Guid>(nameIds);
        var frontier = names.ToList();
        for (var round = 0; round < MaxMerges && frontier.Count > 0; round++)
        {
            var batch = frontier;
            frontier = (await db.Names.AsNoTracking().ReadToDecide(access)
                    .Where(n => n.MergedIntoNameId != null && batch.Contains(n.MergedIntoNameId.Value))
                    .Select(n => n.Id).ToListAsync(cancellationToken))
                .Where(names.Add).ToList();
        }
        var ids = names.ToList();
        var incidents = (await db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
                .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.WithdrawnAtUtc == null && ids.Contains(p.NameId))
                .Select(p => p.OwnerId).ToListAsync(cancellationToken))
            .Concat(await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && ids.Contains(i.NameId))
                .Select(i => i.OwnerId).ToListAsync(cancellationToken))
            .Distinct().Cast<Guid?>().ToList();
        return await LoadAsync(db, user, incidents, cancellationToken);
    }

    /// <summary>
    /// Narrative titles as a screen shows them (roadmap 1.27), by narrative id: each with the details of the victims with a
    /// pseudonym on any record it is on replaced, unless the caller may see them (audited).
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyDictionary<Guid, string> titles, CancellationToken cancellationToken)
    {
        if (titles.Count == 0)
            return titles;
        var incidentsOf = await IncidentsOfNarrativesAsync(db, titles.Keys.ToList(), cancellationToken);
        var screens = await LoadAsync(db, user, incidentsOf.Values.SelectMany(x => x), cancellationToken);
        return screens.IsEmpty
            ? titles
            : titles.ToDictionary(t => t.Key, t => screens.For(incidentsOf.GetValueOrDefault(t.Key, [])).Text(t.Value) ?? t.Value);
    }

    /// <summary><see cref="TitlesAsync"/> for one narrative, whose title a refusal quotes.</summary>
    public static async Task<string> TitleAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid narrativeId, string title, CancellationToken cancellationToken) =>
        (await TitlesAsync(db, user, new Dictionary<Guid, string> { [narrativeId] = title }, cancellationToken))[narrativeId];

    /// <summary>
    /// <see cref="IncidentsOfNarrativeAsync"/> for several narratives at once, so a list screens each by every record it
    /// is on, as its save does.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid?>>> IncidentsOfNarrativesAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> narrativeIds, CancellationToken cancellationToken)
    {
        var links = narrativeIds.Count == 0
            ? []
            : await db.NarrativeLinks.AsNoTracking()
                .Where(l => narrativeIds.Contains(l.NarrativeId))
                .Select(l => new { l.NarrativeId, l.OwnerType, l.OwnerId })
                .ToListAsync(cancellationToken);
        var byOwner = new Dictionary<(string, Guid), IReadOnlyList<Guid?>>();
        foreach (var owner in links.Select(l => (l.OwnerType, l.OwnerId)).Distinct())
            byOwner[owner] = await IncidentsOfAsync(db, owner.OwnerType, owner.OwnerId, cancellationToken);
        return narrativeIds.Distinct().ToDictionary(id => id, id => (IReadOnlyList<Guid?>)links.Where(l => l.NarrativeId == id)
            .SelectMany(l => byOwner[(l.OwnerType, l.OwnerId)]).Distinct().ToList());
    }

    /// <summary>
    /// The text to save in place of <paramref name="stored"/> when a user sends <paramref name="submitted"/> (roadmap
    /// 1.27). A screen shows a caller who may not see a victim's name the text with it replaced, so what they send back is
    /// that copy: unchanged, the stored text is kept; changed, it is refused, since saving it would put the replacements
    /// into the record and lose what they hid. So is a copy sent back once the text is no longer screened, because a vehicle in it
    /// is no longer tied to the victim. Anyone else's text is saved as sent.
    /// </summary>
    /// <param name="field">The request property named in the refusal, so the form shows it on the field.</param>
    public static async Task<string?> TextToSaveAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Guid?> incidentIds, string? stored, string? submitted,
        string field, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(stored))
            return submitted;
        return TextToSave((await LoadAsync(db, user, incidentIds, cancellationToken)).For(incidentIds), stored, submitted, field);
    }

    /// <summary><see cref="TextToSaveAsync"/> under a screen already loaded, for a record with several texts.</summary>
    /// <param name="refusal">Why a change is refused, where the record's readers may not be told of a pseudonym.</param>
    /// <param name="code"><see cref="PseudonymScreens.TextWithheldCode"/> where the audit log shows the record's own rows as they are.</param>
    /// <param name="shownAs">How the screen shows the text, where that is not <see cref="ScreenSubstitution.Text"/>.</param>
    public static string? TextToSave(
        ScreenSubstitution screen, string? stored, string? submitted, string field, string refusal = PseudonymScreens.TextWithheldMessage,
        string? code = null, Func<string, string?>? shownAs = null)
    {
        if (string.IsNullOrEmpty(stored) || screen.SeesTrueName)
            return submitted;
        var shown = shownAs is null ? screen.Text(stored) : shownAs(stored);
        if (string.Equals(shown, stored, StringComparison.Ordinal))
        {
            // Nothing is replaced now, but something was when the form was opened: what tied the vehicle to the victim (a driver, an
            // owner, a contact) has since been taken away, which moves no version of this record.
            if (WithheldIn(submitted) > WithheldIn(stored))
                throw Refused(PseudonymScreens.TextOutdatedMessage);
            return submitted;
        }
        // From here the caller was shown a copy: only that copy, sent back, is accepted (it keeps the stored text).
        // Anything else is refused alike, the stored text included, so a guess at it is never confirmed.
        if (IsSentBack(shown, submitted))
            return stored;
        throw Refused(refusal);

        FluentValidation.ValidationException Refused(string message) => new([new FluentValidation.Results.ValidationFailure(field, message) { ErrorCode = code }]);
    }

    /// <summary>How many times the text has <see cref="PseudonymText.Withheld"/> in it.</summary>
    internal static int WithheldIn(string? text) => (text ?? "").Split(PseudonymText.Withheld).Length - 1;

    /// <summary>Whether the text sent is the one shown, line endings and surrounding spaces aside, which a form can change.</summary>
    internal static bool IsSentBack(string? shown, string? submitted) => Plain(shown) == Plain(submitted);

    /// <summary>The text without what a form can change of it by itself.</summary>
    internal static string Plain(string? text) => (text ?? "").Replace("\r\n", "\n").Trim();

    /// <summary>
    /// Gives a new content version to the incident and to every narrative shown under its pseudonyms (on the incident, or on
    /// an arrest linked to it: <see cref="IncidentsOfNarrativesAsync"/>), tracked for the caller's save (roadmap 1.27 PR 3,
    /// the owner's ruling of 7 December 2026 on #569, question 3). A form loaded while a pseudonym was in force shows text
    /// screened by it, which <see cref="TextToSaveAsync"/> keeps as stored when it comes back unchanged; once the pseudonym
    /// is withdrawn nothing is screened, so that copy would replace the record's text. With the versions moved, a save from
    /// such a form is refused as stale (409 <c>concurrency</c>), and its user reloads the record as it now is. The saves with
    /// no version of their own (a NIBRS victim or offender segment, a person's, vehicle's or property item's entry on the
    /// report) carry the incident's, which this moves too (<see cref="IncidentEntryVersions"/>, the owner's ruling of
    /// 7 December 2026 on #579, question 1): without it such a form could send back the screened text, which would then be
    /// saved, or no name id for the hidden person, which would then unlink them (<see cref="HidesPersonAsync"/> no longer
    /// hides anyone). The field contacts linked to the incident, or to an arrest or a citation on it, are shown under its pseudonyms too and are
    /// moved for the same reason (roadmap 1.17 PR 4b), and so are the warrants that go with it, and the custody records of its arrests that name a juvenile's relatives. A save that sends no version is not checked; the incident's details command, which no screen sends,
    /// carries none.
    /// </summary>
    public static async Task MoveScreenedVersionsAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        var incident = await db.Incidents.FirstOrDefaultAsync(i => i.Id == incidentId, cancellationToken);
        incident?.MarkContentChanged();

        // The arrests linked to the incident, read to decide, so a narrative on one the caller cannot read is moved too.
        var access = db.Access;
        var arrests = (await db.Arrests.AsNoTracking().ReadToDecide(access)
                .Where(a => a.PrimaryIncidentId == incidentId).Select(a => a.Id).ToListAsync(cancellationToken))
            .Concat(await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => l.IncidentId == incidentId).Select(l => l.ArrestId).ToListAsync(cancellationToken))
            .Distinct()
            .ToList();
        var citations = await db.IncidentCitationLinks.AsNoTracking()
            .Where(l => l.IncidentId == incidentId).Select(l => l.CitationId).ToListAsync(cancellationToken);
        // The contacts linked to the incident, to one of them or to a citation on it. Whatever this caller can read, as the narratives
        // below: a form someone else loaded may be on a contact they cannot.
        foreach (var contact in await db.FieldContacts.ReadToDecide(access)
                     .Where(c => c.Links.Any(l => (l.RecordType == InvolvementOwnerTypes.Incident && l.RecordId == incidentId)
                         || (l.RecordType == InvolvementOwnerTypes.Arrest && arrests.Contains(l.RecordId))
                         || (l.RecordType == InvolvementOwnerTypes.Citation && citations.Contains(l.RecordId))))
                     .ToListAsync(cancellationToken))
            contact.MarkContentChanged();
        // So are the warrants that came from it, from its case or from a citation on it, or that an arrest on it served. No form sends back what was typed on a
        // protection order.
        var cases = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => c.IncidentId == incidentId).Select(c => c.Id).ToListAsync(cancellationToken);
        foreach (var warrant in await db.Warrants.ReadToDecide(access)
                     .Where(w => w.IncidentId == incidentId || (w.CaseId != null && cases.Contains(w.CaseId.Value))
                         || (w.CitationId != null && citations.Contains(w.CitationId.Value))
                         || w.Services.Any(s => s.ArrestId != null && arrests.Contains(s.ArrestId.Value)))
                     .ToListAsync(cancellationToken))
            warrant.MarkContentChanged();
        // A juvenile's custody record names their parent, who can be the victim (post-MVP item 6).
        await MoveCustodyVersionsAsync(db, arrests, cancellationToken);
        var narrativeIds = await db.NarrativeLinks.AsNoTracking()
            .Where(l => (l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId)
                        || (l.OwnerType == NarrativeOwnerTypes.Arrest && arrests.Contains(l.OwnerId)))
            .Select(l => l.NarrativeId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (narrativeIds.Count == 0)
            return;
        // Whatever this caller can read: a form someone else loaded may be on a narrative they cannot (the tenant filters
        // stay; a narrative carries no visibility filter of its own).
        var narratives = await db.Narratives
            .Where(n => narrativeIds.Contains(n.Id))
            .ToListAsync(cancellationToken);
        foreach (var narrative in narratives)
            narrative.MarkContentChanged();
    }

    /// <summary>
    /// Gives a new version to the custody records of <paramref name="arrestIds"/> that name a juvenile's relatives, tracked for the
    /// caller's save: what a form was shown replaced may be shown so no longer (a pseudonym withdrawn, or the arrest taken off the
    /// incident it is on), and the replacement would then be saved as the name.
    /// </summary>
    public static async Task MoveCustodyVersionsAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
    {
        foreach (var custody in await db.ArrestCustodies.Where(c => arrestIds.Contains(c.ArrestId)
                     && (c.ParentName != null || c.ParentNote != null || c.ReleasedToName != null)).ToListAsync(cancellationToken))
            custody.MarkContentChanged();
    }

    /// <summary>
    /// The person <paramref name="nameId"/> names is a victim with a pseudonym in force on <paramref name="incidentIds"/>
    /// whom the screens hide from this caller (roadmap 1.27): their row came to the caller with no name id, so a save that
    /// sends none back keeps the link rather than removing it.
    /// </summary>
    public static async Task<bool> HidesPersonAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Guid?> incidentIds, Guid nameId, CancellationToken cancellationToken)
    {
        var screen = (await LoadAsync(db, user, incidentIds, cancellationToken, asking: [nameId])).For(incidentIds);
        return !screen.SeesTrueName && screen.Matches(nameId);
    }

    /// <summary>
    /// The owner or driver a report's entry names after a save, where the screen may have hidden the one it names now (roadmap 1.27): with no id sent
    /// back they are kept, and any other is refused alike, the right one included, so a guess is never confirmed.
    /// </summary>
    /// <param name="linked">The one the entry names now.</param>
    /// <param name="cameWithheld">
    /// The caller was shown the entry without them. They are kept then even if nothing hides them any more: a correction of a duplicate's own name
    /// record can end that, and moves no version of the report that would refuse the save.
    /// </param>
    /// <param name="field">The property a refusal names.</param>
    public static async Task<Guid?> PersonToSaveAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Guid?> incidentIds, Guid? linked, Guid? submitted, bool cameWithheld,
        string field, CancellationToken cancellationToken)
    {
        if (linked is not { } person)
            return submitted;
        var hidden = await HidesPersonAsync(db, user, incidentIds, person, cancellationToken);
        if (submitted is null)
            return hidden || cameWithheld ? person : null;
        return hidden ? throw new ValidationException([new ValidationFailure(field, PseudonymScreens.LinkWithheldMessage)]) : submitted;
    }

}

/// <summary>What one screen shows in place of a pseudonym victim (<see cref="ScreenPseudonyms.For(IEnumerable{Guid?})"/>).</summary>
internal sealed class ScreenSubstitution
{
    public static readonly ScreenSubstitution Nothing = new(PseudonymSubstitution.Nothing, seesTrueName: true);

    private readonly PseudonymSubstitution _substitution;

    internal ScreenSubstitution(PseudonymSubstitution substitution, bool seesTrueName)
    {
        _substitution = substitution;
        SeesTrueName = seesTrueName;
    }

    /// <summary>The caller holds <see cref="Permissions.RecordsPseudonym"/>: true names are shown, and audited.</summary>
    public bool SeesTrueName { get; }

    /// <summary>No victim with a pseudonym here: nothing to replace or audit.</summary>
    public bool IsNothing => _substitution.IsNothing;

    /// <summary>One of the pseudonyms is on an incident the caller can open, so it may be said that there is one.</summary>
    public bool ShowsPseudonym => _substitution.ShowsPseudonym;

    /// <summary>
    /// The person a row names is a pseudonym victim here (by name record, resolved through merges, or by a full name, the row's or
    /// one the record is known by, whose date of birth does not show someone else): their pseudonym, and whether the row must hide
    /// them. Somebody who is not on the reports the screen was loaded for is known only where it was loaded to be asked about them
    /// (<see cref="PseudonymSubstitution.VictimOf"/>). A row shown
    /// to a user who sees the true name is recorded on the request's audit row. Null when they are not one.
    /// </summary>
    public Shown? Person(Guid? nameId, string? printedName = null, DateTime? dateOfBirth = null)
    {
        if (_substitution.VictimOf(nameId, printedName, dateOfBirth) is not { } victim)
            return null;
        return Told(victim, isTold: true);
    }

    /// <summary>
    /// The victim as the row shows them, recorded for a user who sees the true name. That user is told of nobody who only can be one
    /// (<see cref="PrintPseudonyms.Victim.IsPerhaps"/>): the name is there, and a pseudonym beside it would say whose it is.
    /// </summary>
    private Shown? Told(PrintPseudonyms.Victim victim, bool isTold)
    {
        if (SeesTrueName && isTold)
            Record(victim);
        return SeesTrueName && victim.IsPerhaps ? null : ShownAs(victim);
    }

    /// <summary>
    /// As <see cref="Person"/>, for what the page of the name record <paramref name="nameId"/> tells of these reports
    /// (<see cref="PseudonymSubstitution.VictimListedAs"/>).
    /// </summary>
    /// <param name="isTold">False where nothing is told yet, so that nothing is recorded.</param>
    public Shown? Listed(Guid nameId, bool isTold = true)
    {
        if (_substitution.VictimListedAs(nameId) is not { } victim)
            return null;
        return Told(victim, isTold);
    }

    /// <summary>
    /// The text as the screen shows it: the victims' names, phones, street lines and dates of birth replaced, or, for a
    /// user who sees the true name, as written, recorded on the audit row when it holds one of them. Null stays null.
    /// </summary>
    public string? Text(string? text)
    {
        if (text is null || _substitution.IsNothing)
            return text;
        var replaced = _substitution.Text(text);
        if (!SeesTrueName)
            return replaced;
        if (!string.Equals(replaced, text, StringComparison.Ordinal))
            RecordShownIn(text);
        return text;
    }

    /// <summary>
    /// The same, with the victims' addresses left as they are (<see cref="PseudonymSubstitution.KeepingStreets"/>): for what tells an officer where
    /// somebody wanted may be.
    /// </summary>
    public ScreenSubstitution KeepingStreets => IsNothing ? this : new(_substitution.KeepingStreets(), SeesTrueName);

    /// <summary>
    /// As <see cref="Text"/>, for text cut short at <paramref name="maxLength"/> when it was stored (a case's incident
    /// summary) whose whole text cannot be read (<see cref="ScreenPseudonyms.SummariesAsync"/> screens the whole text
    /// first): for a caller who may not see the true name, a word cut through at the end is dropped first, since part of
    /// a name is not found.
    /// </summary>
    public string? Excerpt(string? text, int maxLength)
    {
        if (text is null || IsNothing || SeesTrueName || text.Length < maxLength)
            return Text(text);
        var cut = text.LastIndexOfAny([' ', '\n', '\r', '\t']);
        return Text((cut > 0 ? text[..cut] : string.Empty) + "\u2026");
    }

    /// <summary>
    /// The text cut to <paramref name="maxLength"/> to be stored (a task made from a longer note): between words, and never inside a
    /// victim's name, phone, street line or date of birth, whoever stores it, since part of one is not found, and so not replaced,
    /// where the text is shown. A word with none of these in it that is most of the text is cut through instead of left out.
    /// Nothing is recorded.
    /// </summary>
    public string CutToStore(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;
        var masked = _substitution.Masked(text)!;
        var cut = maxLength - 1;
        while (cut > 0 && !(char.IsWhiteSpace(masked[cut]) && !IsInsideDetail(cut)))
            cut--;
        if (cut < maxLength / 2 && !masked[cut..maxLength].Contains(PseudonymText.MaskCharacter))
            cut = char.IsHighSurrogate(text[maxLength - 2]) ? maxLength - 2 : maxLength - 1;
        return text[..cut].TrimEnd() + "\u2026";

        // Line breaks inside a victim's detail are not masked, so what stands on both sides of the white space is looked at.
        bool IsInsideDetail(int at)
        {
            var (before, after) = (at, at);
            while (before >= 0 && char.IsWhiteSpace(masked[before]))
                before--;
            while (after < masked.Length && char.IsWhiteSpace(masked[after]))
                after++;
            return before >= 0 && after < masked.Length && masked[before] == PseudonymText.MaskCharacter && masked[after] == PseudonymText.MaskCharacter;
        }
    }

    /// <summary>
    /// As <see cref="Text"/>, but what it replaces is masked character for character (<see cref="PseudonymText.Mask"/>), so
    /// every offset into the text stays an offset into the record's own (the release workbench's spans). A user who sees the
    /// true name gets the text as written, recorded as <see cref="Text"/> records it.
    /// </summary>
    public string? Masked(string? text)
    {
        if (text is null || _substitution.IsNothing)
            return text;
        var masked = _substitution.Masked(text);
        if (!SeesTrueName)
            return masked;
        if (!string.Equals(masked, text, StringComparison.Ordinal))
            RecordShownIn(text);
        return text;
    }

    /// <summary>
    /// For a user who sees the true name, the text with the victims' names replaced by the pseudonym and their phones, street
    /// lines and dates of birth withheld: what a holder of <see cref="Permissions.RecordsPseudonym"/> saves to correct text
    /// that names a victim (roadmap 1.27, the correction of free text). A word of the victim's name that someone else on the
    /// record carries too (a shared surname) stays as written, and so does a name the victim had before (<see
    /// cref="PseudonymSubstitution.Corrected"/>), since it may be theirs: the screens still withhold it from a
    /// user who may not see the victim's name, and the holder decides it. Null when nothing would change, and always for
    /// anyone else. Nothing is recorded: it reveals nothing.
    /// </summary>
    public string? Corrected(string? text)
    {
        if (text is null || _substitution.IsNothing || !SeesTrueName)
            return null;
        var replaced = _substitution.Corrected(text);
        return string.Equals(replaced, text, StringComparison.Ordinal) ? null : replaced;
    }

    /// <summary>
    /// An id or file name another system gave (<see cref="PseudonymCodes"/>) holds a victim's details here, and the caller may not see
    /// them: it is withheld whole, since what is left of it would find nothing. Recorded when they may.
    /// </summary>
    public bool HidesCode(string? code) =>
        code is not null && Withholds(_substitution.Victims.Where(v => PseudonymCodes.Holds(code, v.Terms)).ToList());

    /// <summary>
    /// As <see cref="Text"/>, for text that may quote such an id. Each of <paramref name="hiddenCodes"/>, the ids the same screen
    /// withholds, is withheld in it however it is written, and so is any other word of it that <see cref="PseudonymCodes.Substitute"/>
    /// takes for one.
    /// </summary>
    /// <param name="calledAfter"><inheritdoc cref="PseudonymSubstitution.TextWithCodes" path="/param[@name='calledAfter']"/></param>
    public string? TextWithCodes(string? text, IEnumerable<string> hiddenCodes, string? calledAfter = null)
    {
        if (text is null || _substitution.IsNothing)
            return text;
        if (!SeesTrueName)
        {
            foreach (var code in hiddenCodes.OrderByDescending(c => c.Length))
                text = text.Replace(code, PseudonymText.Withheld, StringComparison.OrdinalIgnoreCase);
            return _substitution.TextWithCodes(text, calledAfter);
        }
        foreach (var victim in _substitution.Victims)
        {
            var terms = PseudonymSubstitution.TermsBeside(victim.Terms, victim.AllNames.ToHashSet(), calledAfter);
            if (!string.Equals(PseudonymText.Substitute(PseudonymCodes.Substitute(text, terms), terms, victim.Kept), text, StringComparison.Ordinal))
                Record(victim);
        }
        return text;
    }

    /// <summary>
    /// Something that can tell of any victim here without a word of theirs to find, a file, was shown: each is recorded, for a user who sees the
    /// true names, as <c>AttachmentWithholding.RecordShown</c> does.
    /// </summary>
    public void RecordAllShown()
    {
        if (!SeesTrueName)
            return;
        foreach (var victim in _substitution.Victims)
            Record(victim);
    }

    /// <summary>Records each victim whose own details <paramref name="text"/> holds: only they were shown.</summary>
    private void RecordShownIn(string text)
    {
        foreach (var victim in _substitution.Victims)
            if (!string.Equals(PseudonymText.Substitute(text, victim.Terms, victim.Kept), text, StringComparison.Ordinal))
                Record(victim);
    }

    /// <summary>As <see cref="Person"/> of the record alone; nothing is recorded on the audit row.</summary>
    public bool Matches(Guid nameId) => _substitution.VictimOf(nameId) is not null;

    /// <summary>The text holds a victim's details here, whoever asks: <see cref="Text"/> would replace some of it for one who may not see them. Nothing is recorded.</summary>
    public bool MatchesText(string? text) => text is not null && !string.Equals(_substitution.Text(text), text, StringComparison.Ordinal);

    /// <summary>As <see cref="Person"/>, for an output that shows no true name whoever reads it: nothing is recorded.</summary>
    public Shown? PersonWithoutReveal(Guid? nameId, string? printedName = null, DateTime? dateOfBirth = null) =>
        _substitution.VictimOf(nameId, printedName, dateOfBirth) is { } victim ? ShownAs(victim) : null;

    private Shown ShownAs(PrintPseudonyms.Victim victim) => new(victim.Pseudonym, Hide: !SeesTrueName, victim.NameCell, victim.ShowsPseudonym);

    /// <summary>The address is a victim's here (by its street line), and the caller may not see it; recorded when they may.</summary>
    public bool HidesAddress(Guid? locationId, string? address) => Withholds(_substitution.VictimsAtAddress(locationId, address));

    /// <summary>
    /// Someone else's address as the screen shows it: null when it is a victim's here (<see cref="HidesAddress"/>), and otherwise with
    /// what it tells of one replaced (<see cref="PseudonymSubstitution.Address"/>; roadmap 1.12), or, for a user who sees the true
    /// name, as written, each victim it tells of recorded.
    /// </summary>
    public string? Address(string? address)
    {
        if (address is null || _substitution.IsNothing)
            return address;
        if (HidesAddress(null, address))
            return null;
        if (!SeesTrueName)
            return _substitution.Address(address);
        foreach (var victim in _substitution.Victims)
            if (!string.Equals(PseudonymSubstitution.AddressWithout(victim, address), address, StringComparison.Ordinal))
                Record(victim);
        return address;
    }

    /// <summary>The phone is a victim's here (by its last seven digits), and the caller may not see it; recorded when they may.</summary>
    public bool HidesPhone(string? phone) => Withholds(_substitution.VictimsWithPhone(phone));

    /// <summary>
    /// The vehicle is a victim's here (<see cref="VictimVehicles"/>), and the caller may not see its record or numbers, which would say
    /// who the victim is; recorded when they may.
    /// </summary>
    public bool HidesVehicle(Guid? vehicleId, string? plate = null, string? vin = null) =>
        Withholds(_substitution.VictimsWithVehicle(vehicleId, plate, vin));

    /// <summary>As <see cref="HidesVehicle"/>, whoever asks: nothing is recorded.</summary>
    public bool MatchesVehicle(Guid? vehicleId, string? plate = null, string? vin = null) =>
        _substitution.VictimsWithVehicle(vehicleId, plate, vin).Count > 0;

    private bool Withholds(IReadOnlyList<PrintPseudonyms.Victim> victims)
    {
        if (victims.Count == 0)
            return false;
        if (!SeesTrueName)
            return true;
        foreach (var victim in victims)
            Record(victim);
        return false;
    }

    /// <summary>A person's name as matched against a victim's full names: first, middle and last, or null.</summary>
    public static string? PrintedName(string? first, string? middle, string? last) =>
        string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())) is { Length: > 0 } name
            ? name
            : null;

    private static void Record(PrintPseudonyms.Victim victim)
    {
        foreach (var id in victim.PseudonymIds)
            AuditScope.Current?.RecordProtectedShown(AuditSubject.ById(AuditSubjects.VictimPseudonym, id));
    }

    /// <param name="Pseudonym">The pseudonym in force, shown beside a true name or in its place.</param>
    /// <param name="Hide">The row shows <paramref name="NameCell"/> and withholds the date of birth, address and phone.</param>
    /// <param name="NameCell">What the row shows for the name: "A.B. (pseudonym)", or <see cref="PrintPseudonyms.NameWithheld"/>.</param>
    /// <param name="ReadsIncident">The caller can open an incident that gives the pseudonym, so they may be told it (D26).</param>
    public sealed record Shown(string Pseudonym, bool Hide, string NameCell, bool ReadsIncident)
    {
        /// <summary>The pseudonym for a screen to show; null for a caller who can open no incident that gives it.</summary>
        public string? PseudonymShown => ReadsIncident ? Pseudonym : null;
    }
}
