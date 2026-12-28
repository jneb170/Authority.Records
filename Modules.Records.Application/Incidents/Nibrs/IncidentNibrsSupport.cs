using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs;

/// <summary>Shared steps of the incident NIBRS commands.</summary>
public static class IncidentNibrsSupport
{
    /// <summary>
    /// Loads an incident with its offense, victim and offender segments, which are owned by the
    /// incident and come with it. The Agency and Jurisdiction query filters hide another agency's
    /// incidents, so "not found" also covers "not yours".
    /// </summary>
    public static async Task<Incident> LoadAsync(IApplicationDbContext db, ITenantProvider tenant, Guid incidentId, CancellationToken cancellationToken) =>
        await db.Incidents.FirstOrDefaultAsync(i => i.Id == incidentId && i.JurisdictionId == tenant.GetJurisdictionId(), cancellationToken)
        ?? throw new InvalidOperationException("Incident not found.");

    /// <summary>
    /// Reads a name record's sex, race and ethnicity (stored as NCIC codes, the same letters NIBRS
    /// uses) and its age on the incident date. A value that is not a valid NIBRS code is left out.
    /// Throws when the name is not in this agency's index or is not a person.
    /// </summary>
    public static async Task<NibrsNameDescriptors> ReadNameAsync(
        IApplicationDbContext db,
        Guid nameId,
        DateTime? incidentDate,
        bool allowInfantCodes,
        CancellationToken cancellationToken)
    {
        var name = await db.Names.AsNoTracking().FirstOrDefaultAsync(n => n.Id == nameId, cancellationToken)
                   ?? throw new InvalidOperationException("That name is not in the name index.");

        if (name.NameType != NameTypes.Person)
            throw new InvalidOperationException("Only a person can be linked as an individual victim or an offender.");

        var picklistIds = new[] { name.SexId, name.RaceId, name.EthnicityId }.OfType<Guid>().ToList();
        var values = await db.PicklistItems.AsNoTracking()
            .Where(p => picklistIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Value, cancellationToken);

        string? Code(Guid? id, NibrsCodeList list) =>
            id is { } key && values.TryGetValue(key, out var value) && list.Contains(value) ? value : null;

        var age = name.DateOfBirth is { } dob && incidentDate is { } on
            ? NibrsAge.FromDateOfBirth(dob, on, allowInfantCodes)?.Value
            : null;

        return new NibrsNameDescriptors(age, Code(name.SexId, NibrsCodes.Sex), Code(name.RaceId, NibrsCodes.Race), Code(name.EthnicityId, NibrsCodes.Ethnicity));
    }

    /// <summary>
    /// The calendar date of the incident in the zone it was entered in, which is the date NIBRS ages
    /// are measured on (DE 3 is agency-local). <see cref="Incident.OccurredOn"/> is stored in UTC, so an
    /// evening incident in a US agency is already the next day in UTC; the stored offset gives the local
    /// date, so a later change to the agency's zone cannot move it (#134). The agency's zone is read only
    /// for an incident the startup backfill has not reached.
    /// </summary>
    public static async Task<DateTime?> IncidentLocalDateAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken) =>
        (await IncidentLocalTimeAsync(db, incident, cancellationToken))?.Date;

    /// <summary>
    /// As <see cref="IncidentLocalDateAsync"/>, with the time of day: DE 3's hour is read from it (roadmap 1.2,
    /// specification section 1).
    /// </summary>
    public static async Task<DateTime?> IncidentLocalTimeAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        if (incident.OccurredOn is not { } occurredUtc)
            return null;

        if (AgencyLocalTime.FromStored(occurredUtc, incident.OccurredOnOffsetMinutes, incident.TimeZoneId) is { } stored)
            return stored.Local;

        var settings = await AgencySettings.ReadAsync(db, incident.AgencyId, cancellationToken);
        return TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(occurredUtc, DateTimeKind.Utc), AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)));
    }

    /// <summary>
    /// The date the report was taken, which DE 3 reports with Report Date Indicator R when the occurrence date is unknown
    /// (post-MVP item 2): <see cref="Incident.ReportedOnUtc"/> in the zone it was entered in (the agency's zone,
    /// <paramref name="agencyZone"/>, when its offset is empty), or for a report from before that field the date the record
    /// was created in the agency's zone.
    /// </summary>
    public static DateTime ReportDate(Incident incident, TimeZoneInfo agencyZone) => incident.ReportedOnUtc is { } reported
        ? Modules.Records.Application.Common.RecordTimes.Incident(reported, incident.ReportedOnOffsetMinutes, incident.TimeZoneId, agencyZone).Local.Date
        : ToAgencyDate(incident.CreatedAt, agencyZone);

    /// <summary>The agency-local calendar date of a UTC instant.</summary>
    public static DateTime ToAgencyDate(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).Date;

    /// <summary>
    /// The name to link: <paramref name="nameId"/>, or the name it was merged into when it is
    /// retired. A form opened before a merge still carries the retired name, and a draft incident
    /// is edited without a lock, so the merge cannot stop that save; resolving here keeps it from
    /// putting the retired record back. Throws when there is no such name in the jurisdiction.
    /// </summary>
    public static async Task<Guid> ActiveNameIdAsync(IApplicationDbContext db, Incident incident, Guid nameId, CancellationToken cancellationToken) =>
        (await ActiveNames.FindAsync(db, nameId, incident.JurisdictionId, cancellationToken))?.Id
        ?? throw new InvalidOperationException("That name is not in the name index.");

    /// <summary>
    /// Refuses saving a victim or offender form when the segment's name link changed after the form
    /// was opened with <paramref name="openedNameId"/>: a reviewer relinked it to another person,
    /// and saving the form would quietly put the wrong person back. A draft is edited without a
    /// lock, so nothing else stops that save. A link moved by a merge is not a change: the retired
    /// name the form carries resolves to the survivor now stored. No check when
    /// <paramref name="openedNameId"/> is null.
    /// </summary>
    public static async Task EnsureLinkUnchangedAsync(
        IApplicationDbContext db, Incident incident, Guid? storedNameId, Guid? openedNameId, string label,
        CancellationToken cancellationToken)
    {
        if (openedNameId is not { } opened || opened == Guid.Empty || storedNameId == opened)
            return;

        var resolved = (await ActiveNames.FindAsync(db, opened, incident.JurisdictionId, cancellationToken))?.Id;
        if (storedNameId != resolved)
        {
            throw new DomainException("nibrs.name.changed",
                $"{label} was linked to another name after you opened it. Reload the incident and make your change again.");
        }
    }

    /// <summary>
    /// Refuses a victim or offender save that links a name, or moves the link to another name, when the caller may
    /// not read names (roadmap 1.3): linking a person copies the name record's age, sex, race and ethnicity into the
    /// segment, as linking a name to an arrest or a report copies its details, and linking an organization (roadmap 1.13,
    /// D17) copies nothing but still tells the caller which index record the victim is. Refused as the name not being there, the answer
    /// a name that does not exist gets, so nothing is said about the record. Keeping the stored link, or removing
    /// it, is allowed. Returns whether the save may read the linked name's descriptors: only for a reader of names.
    /// </summary>
    public static async Task<bool> EnsureMayLinkAsync(
        IApplicationDbContext db, Incident incident, Guid? nameId, Guid? storedNameId, CancellationToken cancellationToken)
    {
        if (db.Access.CanReadNames)
            return true;

        if (nameId is not { } id || id == Guid.Empty || id == storedNameId)
            return false;

        // A retired name the form still carries resolves to the survivor the merge stored: not a new link.
        var active = (await ActiveNames.FindAsync(db, id, incident.JurisdictionId, cancellationToken))?.Id;
        if (active is null || active != storedNameId)
            throw new InvalidOperationException("That name is not in the name index.");

        return false;
    }

    /// <summary>Why a society/public or unknown victim (DE 25 S, U) is refused a name: it is no one in the index.</summary>
    public const string VictimLinksNoNameMessage = "A society/public or unknown victim is not linked to a name.";

    /// <summary>Why a person is refused as an organization victim (DE 25 B, F, G, R, O; roadmap 1.13, D17).</summary>
    public const string OrganizationVictimMessage =
        "Only an organization can be linked to a business, financial institution, government, religious organization or other victim.";

    /// <summary>Why an organization is refused as an individual or officer victim (DE 25 I, L).</summary>
    public const string PersonVictimMessage = "Only a person can be linked to an individual or law enforcement officer victim.";

    /// <summary>
    /// Fills blank victim descriptors from the linked name; what the officer entered wins. When the
    /// victim is relinked to a different name, descriptors still equal to the ones stored for the
    /// previous name came from that person and are replaced by the new name's. A retired name is
    /// replaced by the name it was merged into (see <see cref="ActiveNameIdAsync"/>). With
    /// <paramref name="fromName"/> false (a caller who may not read names, <see cref="EnsureMayLinkAsync"/>)
    /// the link is checked and resolved but nothing is read from the name record.
    /// <para>
    /// The name must be of the kind the victim's type is (roadmap 1.13, D17): a person for an individual or officer
    /// (<see cref="NibrsCodes.PersonVictimTypes"/>), an organization for a business, financial institution, government,
    /// religious organization or other victim (<see cref="NibrsCodes.OrganizationVictimTypes"/>), whose segment takes
    /// nothing from it; a society/public or unknown victim links no name. The kind is checked whoever saves, the stored
    /// link kept by a caller who may not read names included, so a change of type cannot leave the link on the wrong kind.
    /// </para>
    /// </summary>
    public static async Task<IncidentVictimDetails> PrefillAsync(
        IApplicationDbContext db, Incident incident, IncidentVictimDetails details, CancellationToken cancellationToken,
        IncidentVictimDetails? stored = null, bool fromName = true)
    {
        if (details.NameId is not { } nameId)
            return details;

        var linked = await NameOfTypeAsync(db, incident, nameId, details.VictimType, cancellationToken);
        // Nothing is read from an organization: it has no age, sex, race or ethnicity (D17).
        if (NibrsCodes.OrganizationVictimTypes.Contains(details.VictimType))
            return details with { NameId = linked.Id };

        nameId = linked.Id;
        if (!fromName)
            return details with { NameId = nameId };
        var name = await ReadNameAsync(db, nameId, await IncidentLocalDateAsync(db, incident, cancellationToken), allowInfantCodes: true, cancellationToken);
        var relinked = stored?.NameId is { } previous && previous != nameId;
        return details with
        {
            NameId = nameId,
            Age = Fill(details.Age, stored?.Age, relinked, name.Age),
            Sex = Fill(details.Sex, stored?.Sex, relinked, name.Sex),
            Race = Fill(details.Race, stored?.Race, relinked, name.Race),
            Ethnicity = Fill(details.Ethnicity, stored?.Ethnicity, relinked, name.Ethnicity),
        };
    }

    /// <summary>
    /// Refuses a victim whose type cannot link the name it links, for a change of type that comes without the victim's own save
    /// (an untouched filled-in answer that follows, roadmap 4.13, E13). It reads the name's kind and fills nothing in.
    /// </summary>
    public static async Task EnsureNameFitsTypeAsync(IApplicationDbContext db, Incident incident, IncidentVictim victim, CancellationToken cancellationToken)
    {
        if (victim.NameId is { } nameId)
            await NameOfTypeAsync(db, incident, nameId, victim.VictimType, cancellationToken, keptOnRecord: true);
    }

    /// <summary>The active record of a victim's linked name, refused where a victim of that type links no name or one of another kind (D17).</summary>
    private static async Task<Name> NameOfTypeAsync(
        IApplicationDbContext db, Incident incident, Guid nameId, string victimType, CancellationToken cancellationToken, bool keptOnRecord = false)
    {
        var organization = NibrsCodes.OrganizationVictimTypes.Contains(victimType);
        if (!organization && !NibrsCodes.PersonVictimTypes.Contains(victimType))
            throw new InvalidOperationException(VictimLinksNoNameMessage);

        var linked = await ActiveNames.FindAsync(db, nameId, incident.JurisdictionId, cancellationToken, keptOnRecord)
                     ?? throw new InvalidOperationException("That name is not in the name index.");
        if (organization && linked.NameType != NameTypes.Business)
            throw new InvalidOperationException(OrganizationVictimMessage);
        if (!organization && linked.NameType != NameTypes.Person)
            throw new InvalidOperationException(PersonVictimMessage);
        return linked;
    }

    /// <summary>
    /// Fills blank offender descriptors from the linked name; what the officer entered wins. A
    /// relinked offender, a retired name and <paramref name="fromName"/> are handled as for a victim.
    /// </summary>
    public static async Task<IncidentOffenderDetails> PrefillAsync(
        IApplicationDbContext db, Incident incident, IncidentOffenderDetails details, CancellationToken cancellationToken,
        IncidentOffenderDetails? stored = null, bool fromName = true)
    {
        if (details.NameId is not { } nameId)
            return details;

        nameId = await ActiveNameIdAsync(db, incident, nameId, cancellationToken);
        if (!fromName)
            return details with { NameId = nameId };
        var name = await ReadNameAsync(db, nameId, await IncidentLocalDateAsync(db, incident, cancellationToken), allowInfantCodes: false, cancellationToken);
        var relinked = stored?.NameId is { } previous && previous != nameId;
        return details with
        {
            NameId = nameId,
            Age = Fill(details.Age, stored?.Age, relinked, name.Age),
            Sex = Fill(details.Sex, stored?.Sex, relinked, name.Sex),
            Race = Fill(details.Race, stored?.Race, relinked, name.Race),
            Ethnicity = Fill(details.Ethnicity, stored?.Ethnicity, relinked, name.Ethnicity),
        };
    }

    /// <summary>
    /// The name's value when the entered one is blank, or when the record was relinked and the
    /// entered value is just the previous person's carried over.
    /// </summary>
    private static string? Fill(string? entered, string? stored, bool relinked, string? fromName)
    {
        if (Blank(entered))
            return fromName;
        if (relinked && string.Equals(entered!.Trim(), stored?.Trim(), StringComparison.OrdinalIgnoreCase))
            return fromName;
        return entered;
    }

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);
}
