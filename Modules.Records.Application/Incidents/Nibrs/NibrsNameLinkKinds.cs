using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Merging;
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

    /// <summary>
    /// Refuses changing the name <paramref name="nameId"/> from <paramref name="fromType"/> to <paramref name="toType"/> while
    /// a segment links it that takes its present kind. A protective check: it reads every agency's incidents, deleted ones
    /// included (one restored would bring its link back), whatever the caller may see. Its refusal names the incident only
    /// when the caller may open one that holds such a link and would be shown the person there: not one where the person
    /// is a victim with a pseudonym the caller may not see through (roadmap 1.27), whose link the incident and the name's
    /// linked records withhold. Otherwise it names no record type, as a name kept by another agency's warrant is refused
    /// its deletion.
    /// </summary>
    public static async Task EnsureTypeChangeKeepsLinksAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid nameId, string fromType, string toType,
        CancellationToken cancellationToken)
    {
        var toOrganization = fromType == NameTypes.Person && toType != NameTypes.Person;
        var toPerson = fromType == NameTypes.Business && toType != NameTypes.Business;
        if (!toOrganization && !toPerson)
            return;

        var victimTypes = (toOrganization ? NibrsCodes.PersonVictimTypes : NibrsCodes.OrganizationVictimTypes).ToList();
        var linking = await db.Incidents.AsNoTracking()
            .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
            .Where(i => i.JurisdictionId == jurisdictionId
                        && (i.Victims.Any(v => v.NameId == nameId && victimTypes.Contains(v.VictimType))
                            || (toOrganization && i.Offenders.Any(o => o.NameId == nameId))))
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
        var screen = await ScreenPseudonyms.LoadAsync(db, user, visible.Select(i => (Guid?)i.Id), cancellationToken);
        var shown = visible.FirstOrDefault(i => screen.For(i.Id).Person(nameId) is not { Hide: true })?.IncidentNum;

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
}
