using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Incidents.Nibrs;

/// <summary>
/// A name linked to a NIBRS segment keeps the kind the segment takes (roadmap 1.13, D2, D17): a person linked as an
/// individual or officer victim, or as an offender, cannot become an organization, and an organization linked as a business,
/// financial institution, government, religious organization or other victim cannot become a person. The name aggregate
/// cannot see the incidents' segments, so the name's save asks here.
/// </summary>
internal static class NibrsNameLinkKinds
{
    /// <summary>The refusal's code, whichever way the type was to change.</summary>
    public const string TypeChangeRefusedCode = "name.type.linked";

    /// <summary>The longest chain of merges followed back from the name (as <c>ActiveNames</c> follows it forward).</summary>
    private const int MaxChain = 10;

    /// <summary>
    /// Every agency's records, deleted and restricted ones too: a protective read, of ids only, to refuse the change; what
    /// the caller is told is decided apart (<see cref="EnsureTypeChangeKeepsLinksAsync"/>).
    /// </summary>
    private static readonly string[] EveryRecord = [QueryFilterNames.Agency, QueryFilterNames.SoftDelete, QueryFilterNames.Visibility];

    /// <summary>
    /// Refuses changing the name <paramref name="nameId"/> from <paramref name="fromType"/> to <paramref name="toType"/> while
    /// a segment links it, or a name merged into it, that takes its present kind: a merge leaves a segment on the retired
    /// name where the incident already lists the survivor, and that link becomes this name on the segment's next save. A
    /// protective check: it reads every agency's incidents, deleted ones included (one restored would bring its link back),
    /// whatever the caller may see, but not a voided one, which is never reported and whose links cannot be moved or
    /// removed. Its refusal names the incident only when the caller may open one that holds such a link and would be shown
    /// the person there: not one where the person is a victim with a pseudonym the caller may not see through (roadmap
    /// 1.27), whose link the incident and the name's linked records withhold. Otherwise it names no record type, as a name
    /// kept by another agency's warrant is refused its deletion.
    /// </summary>
    public static async Task EnsureTypeChangeKeepsLinksAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid nameId, string fromType, string toType,
        CancellationToken cancellationToken)
    {
        var toOrganization = fromType == NameTypes.Person && toType != NameTypes.Person;
        var toPerson = fromType == NameTypes.Business && toType != NameTypes.Business;
        if (!toOrganization && !toPerson)
            return;

        var names = await WithMergedIntoAsync(db, jurisdictionId, nameId, cancellationToken);
        var victimTypes = (toOrganization ? NibrsCodes.PersonVictimTypes : NibrsCodes.OrganizationVictimTypes).ToList();
        var linking = await db.Incidents.AsNoTracking()
            .IgnoreQueryFilters(EveryRecord)
            .Where(i => i.JurisdictionId == jurisdictionId && i.VoidedAtUtc == null
                        && (i.Victims.Any(v => v.NameId != null && names.Contains(v.NameId.Value) && victimTypes.Contains(v.VictimType))
                            || (toOrganization && i.Offenders.Any(o => o.NameId != null && names.Contains(o.NameId.Value)))))
            .Select(i => i.Id)
            .ToListAsync(cancellationToken);
        if (linking.Count == 0)
            return;

        var visible = await db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .Where(i => linking.Contains(i.Id))
            .OrderBy(i => i.IncidentNum)
            .Select(i => new { i.Id, i.IncidentNum })
            .ToListAsync(cancellationToken);
        var screen = await ScreenPseudonyms.LoadAsync(db, user, visible.Select(i => (Guid?)i.Id), cancellationToken, asking: names.Cast<Guid?>());
        var shown = visible.FirstOrDefault(i => !names.Any(n => screen.For(i.Id).Person(n) is { Hide: true }))?.IncidentNum;

        throw new DomainException(TypeChangeRefusedCode, (toOrganization, shown) switch
        {
            (true, { } number) => $"This person is a victim or an offender in the NIBRS section of incident {number}. "
                                  + "Move that link to another name, or remove it, before making the name an organization.",
            (true, null) => "This name is linked to records that need it to stay a person, so it cannot be made an organization.",
            (false, { } number) => $"This organization is a victim in the NIBRS section of incident {number}. "
                                   + "Move that link to another organization, or remove it, before making the name a person.",
            (false, null) => "This name is linked to records that need it to stay an organization, so it cannot be made a person.",
        });
    }

    /// <summary>The name and every name merged into it, however many merges back, ids only.</summary>
    private static async Task<List<Guid>> WithMergedIntoAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken)
    {
        var names = new List<Guid> { nameId };
        var survivors = new List<Guid> { nameId };
        for (var i = 0; i < MaxChain && survivors.Count > 0; i++)
        {
            var retired = await db.Names.AsNoTracking()
                .IgnoreQueryFilters(EveryRecord)
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId != null && survivors.Contains(n.MergedIntoNameId.Value))
                .Select(n => n.Id)
                .ToListAsync(cancellationToken);
            survivors = retired.Except(names).ToList();
            names.AddRange(survivors);
        }
        return names;
    }
}
