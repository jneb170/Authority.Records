using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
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

    /// <summary>The descriptors on a name record, as NIBRS codes, for prefilling a victim or offender.</summary>
    public sealed record NameDescriptors(string? Age, string? Sex, string? Race, string? Ethnicity);

    /// <summary>
    /// Reads a name record's sex, race and ethnicity (stored as NCIC codes, the same letters NIBRS
    /// uses) and its age on the incident date. A value that is not a valid NIBRS code is left out.
    /// Throws when the name is not in this agency's index or is not a person.
    /// </summary>
    public static async Task<NameDescriptors> ReadNameAsync(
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

        return new NameDescriptors(age, Code(name.SexId, NibrsCodes.Sex), Code(name.RaceId, NibrsCodes.Race), Code(name.EthnicityId, NibrsCodes.Ethnicity));
    }

    /// <summary>Fills blank victim descriptors from the linked name; what the officer entered wins.</summary>
    public static async Task<IncidentVictimDetails> PrefillAsync(
        IApplicationDbContext db, Incident incident, IncidentVictimDetails details, CancellationToken cancellationToken)
    {
        if (details.NameId is not { } nameId || details.VictimType is not (NibrsCodes.VictimIndividual or NibrsCodes.VictimLawEnforcement))
            return details;

        var name = await ReadNameAsync(db, nameId, incident.OccurredOn, allowInfantCodes: true, cancellationToken);
        return details with
        {
            Age = Blank(details.Age) ? name.Age : details.Age,
            Sex = Blank(details.Sex) ? name.Sex : details.Sex,
            Race = Blank(details.Race) ? name.Race : details.Race,
            Ethnicity = Blank(details.Ethnicity) ? name.Ethnicity : details.Ethnicity,
        };
    }

    /// <summary>Fills blank offender descriptors from the linked name; what the officer entered wins.</summary>
    public static async Task<IncidentOffenderDetails> PrefillAsync(
        IApplicationDbContext db, Incident incident, IncidentOffenderDetails details, CancellationToken cancellationToken)
    {
        if (details.NameId is not { } nameId)
            return details;

        var name = await ReadNameAsync(db, nameId, incident.OccurredOn, allowInfantCodes: false, cancellationToken);
        return details with
        {
            Age = Blank(details.Age) ? name.Age : details.Age,
            Sex = Blank(details.Sex) ? name.Sex : details.Sex,
            Race = Blank(details.Race) ? name.Race : details.Race,
            Ethnicity = Blank(details.Ethnicity) ? name.Ethnicity : details.Ethnicity,
        };
    }

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);
}
