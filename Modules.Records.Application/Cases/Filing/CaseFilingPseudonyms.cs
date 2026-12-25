using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// The people of a case's filings under the pseudonyms of its incident (roadmap 1.27): one place decides whom the filings
/// screen hides from a caller and whom a save may therefore not name, so the two never differ.
/// </summary>
internal sealed class CaseFilingPseudonyms
{
    /// <summary>Nobody is hidden: the names as recorded.</summary>
    public static readonly CaseFilingPseudonyms Nothing = new(ScreenSubstitution.Nothing, []);

    private readonly ILookup<Guid, PersonCopy> _copies;

    private CaseFilingPseudonyms(ScreenSubstitution screen, IEnumerable<PersonCopy> copies)
    {
        Screen = screen;
        _copies = copies.ToLookup(c => c.NameId);
    }

    /// <summary>What a screen of the filings on this incident's case shows this caller.</summary>
    public ScreenSubstitution Screen { get; }

    public static async Task<CaseFilingPseudonyms> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid incidentId, CancellationToken cancellationToken)
    {
        var screen = await ScreenAsync(db, user, incidentId, cancellationToken);
        return screen.IsNothing ? Nothing : new CaseFilingPseudonyms(screen, await CopiesAsync(db, [incidentId], cancellationToken));
    }

    /// <summary>As <see cref="Screen"/>, for the text of a filing alone.</summary>
    public static async Task<ScreenSubstitution> ScreenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid incidentId, CancellationToken cancellationToken) =>
        (await ScreenPseudonyms.LoadAsync(db, user, [incidentId], cancellationToken)).For(incidentId);

    /// <summary>
    /// The person as the filings show them: null when they have no pseudonym on the incident. Matched by the name record, or by
    /// its full name and date of birth, for a duplicate record of the victim's; and by those the report and its arrests copied
    /// from that record, which the incident's own people are matched by: the duplicate may have been corrected since.
    /// </summary>
    /// <param name="showsTrueName">The caller is shown the name itself when nothing hides it, so the audit row names the pseudonym.</param>
    public ScreenSubstitution.Shown? Shown(Guid nameId, Name? name, bool showsTrueName) =>
        _copies[nameId].Select(c => (c.Name, c.Born)).Prepend((Name: PrintedName(name), Born: name?.DateOfBirth))
            .Select(p => showsTrueName ? Screen.Person(nameId, p.Name, p.Born) : Screen.PersonWithoutReveal(nameId, p.Name, p.Born))
            .FirstOrDefault(shown => shown is not null);

    /// <summary>The filings hide this person from the caller (<see cref="Shown"/>); read to decide, a deleted name too.</summary>
    public async Task<bool> HidesAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken)
    {
        if (Screen.IsNothing || Screen.SeesTrueName)
            return false;
        var name = await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstOrDefaultAsync(n => n.Id == nameId, cancellationToken);
        return Shown(nameId, name, showsTrueName: false) is { Hide: true };
    }

    /// <summary>
    /// What these incidents' reports, the arrests linked to them and the arrests their filings name copied from each person's
    /// name record. An arrest corrected to another person keeps the copy it was made with, so that copy is the record's it was
    /// made from (or was merged into since). It is the other person's too only when they were born on the same day: they may be
    /// another record of the same person. Read to decide whom to hide, whatever the caller may see: never shown.
    /// </summary>
    public static async Task<IReadOnlyList<PersonCopy>> CopiesAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var onReports = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(i.OwnerId) && i.Snapshot != null)
            .Select(i => new { IncidentId = i.OwnerId, i.NameId, i.Snapshot!.FirstName, i.Snapshot.MiddleName, i.Snapshot.LastOrBusinessName, i.Snapshot.DateOfBirth })
            .ToListAsync(cancellationToken);

        var arrests = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => incidentIds.Contains(l.IncidentId))
            .Select(l => new { l.IncidentId, l.ArrestId })
            .Union(db.CaseFilings.AsNoTracking()
                .Where(f => incidentIds.Contains(f.IncidentId) && f.ArrestId != null)
                .Select(f => new { f.IncidentId, ArrestId = f.ArrestId!.Value }))
            .ToListAsync(cancellationToken);
        var arrestIds = arrests.Select(a => a.ArrestId).Distinct().ToList();
        var onArrests = arrestIds.Count == 0 ? [] : await (
                from a in db.Arrests.AsNoTracking().ReadToDecide(access)
                where arrestIds.Contains(a.Id) && a.NameId != null
                join s in db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access) on a.Id equals s.ArrestId
                select new
                {
                    a.Id, NameId = a.NameId!.Value, MadeFrom = s.SourceNameId ?? a.NameId!.Value, s.FirstName, s.MiddleName, s.LastOrBusinessName, s.DateOfBirth,
                    Born = db.Names.ReadToDecide(access).Where(n => n.Id == a.NameId).Select(n => n.DateOfBirth).FirstOrDefault(),
                })
            .ToListAsync(cancellationToken);
        var moved = onArrests.Where(p => p.MadeFrom != p.NameId).Select(p => p.MadeFrom).ToList();
        IReadOnlyDictionary<Guid, Guid> survivors = moved.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await CourtOrderInvolvements.SurvivorsAsync(db, access, moved, cancellationToken);

        return onReports
            .Select(p => new PersonCopy(p.IncidentId, p.NameId, ScreenSubstitution.PrintedName(p.FirstName, p.MiddleName, p.LastOrBusinessName), p.DateOfBirth))
            .Concat(
                from at in arrests
                join p in onArrests on at.ArrestId equals p.Id
                from nameId in p.Born is { } born && born.Date == p.DateOfBirth?.Date
                    ? new[] { p.NameId, survivors.GetValueOrDefault(p.MadeFrom, p.MadeFrom) }
                    : [survivors.GetValueOrDefault(p.MadeFrom, p.MadeFrom)]
                select new PersonCopy(at.IncidentId, nameId, ScreenSubstitution.PrintedName(p.FirstName, p.MiddleName, p.LastOrBusinessName), p.DateOfBirth))
            .Distinct()
            .ToList();
    }

    private static string? PrintedName(Name? name) =>
        name is null ? null : ScreenSubstitution.PrintedName(name.FirstName, name.MiddleName, name.LastOrBusinessName);

    /// <summary>A person's name and date of birth as a report, or an arrest on it, copied them from their name record.</summary>
    public sealed record PersonCopy(Guid IncidentId, Guid NameId, string? Name, DateTime? Born);
}
