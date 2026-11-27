using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The Texas family violence indicator (DPS Segment 8, data element T2) of an incident, derived
/// from its relationships and offenses, and the officer's override (roadmap 1.2, specification
/// section 3).
/// </summary>
/// <param name="Applies">The incident reports Segment 8: it has a crime against a person or a robbery, or the officer set the indicator.</param>
/// <param name="Derived">Y or N as the relationships say, or null when one is OK or CO and the officer must choose.</param>
/// <param name="Override">What the officer set, or null.</param>
/// <param name="Reason">Why the derived value is what it is, for the screen.</param>
public sealed record TexasFamilyViolenceIndicator(bool Applies, bool? Derived, bool? Override, string Reason)
{
    /// <summary>The value reported: the override, otherwise the derived value; null when a choice is needed or it does not apply.</summary>
    public bool? Effective => Applies ? Override ?? Derived : null;

    /// <summary>A relationship is OK or CO and the officer has not said whether this is family violence (T-850).</summary>
    public bool NeedsChoice => Applies && Override is null && Derived is null;
}

public static class TexasFamilyViolence
{
    public static TexasFamilyViolenceIndicator Evaluate(Incident incident)
    {
        var relationships = incident.Victims.SelectMany(v => v.RelationshipList).Select(r => r.Code).ToList();
        var family = relationships.FirstOrDefault(TexasNibrsCodes.FamilyRelationships.Contains);
        var choice = relationships.FirstOrDefault(TexasNibrsCodes.ChoiceRelationships.Contains);
        var personOrRobbery = incident.Offenses.Any(o => o.Offense.CrimeAgainst == "Person" || o.OffenseCode == "120");
        var applies = personOrRobbery || incident.TexasFamilyViolenceOverride is not null;

        if (family is not null)
        {
            return new(applies, true, incident.TexasFamilyViolenceOverride,
                $"A victim's relationship to an offender is {NibrsCodes.Relationship.Describe(family)}, a family relationship (Family Code secs. 71.003, 71.0021).");
        }

        if (choice is not null)
        {
            return new(applies, null, incident.TexasFamilyViolenceOverride,
                $"A victim's relationship to an offender is {NibrsCodes.Relationship.Describe(choice)}, which can be family violence or not: say which.");
        }

        return personOrRobbery
            ? new(applies, false, incident.TexasFamilyViolenceOverride, "No victim's relationship to an offender is a family relationship.")
            : new(applies, null, incident.TexasFamilyViolenceOverride, "The incident has no crime against a person or robbery, so DPS's family violence segment does not apply.");
    }
}
