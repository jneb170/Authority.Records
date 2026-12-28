using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Whether a report shows signs of family violence, so that its section is put to the officer and a finished report needs it (post-MVP
/// item 7, D9): a victim's relationship to an offender, a charge that is family violence by its own statute, on the report or on an arrest
/// linked to it, a charge of such an arrest that an officer marked as family violence, or the officer's own answer in the NIBRS section. A report without any of them can have the
/// section answered all the same.
/// </summary>
public static class FamilyViolenceCall
{
    /// <summary>
    /// Texas offenses that are, or may be, against a family or household member, or against an order that protects one, by section of the Penal
    /// Code: 22.01(b)(2) and (b-3) assault with a prior or by impeding breath, 22.02(b)(1) aggravated assault, 25.07 and 25.072 violating an
    /// order (which can also be one made for a sexual assault, stalking or trafficking), and 25.11 continuous violence. Read on the statute
    /// text on 2026-12-23.
    /// </summary>
    private static readonly string[] TexasSections = ["22.01(b)(2)", "22.01(b-3)", "22.02(b)(1)", "25.07", "25.072", "25.11"];

    /// <summary>The half of 22.02(b)(1) that is about anybody: a brain or spine injury. The family member is in (A).</summary>
    private const string BrainOrSpineInjury = "22.02(b)(1)(b)";

    /// <summary>
    /// The roles of a report's suspects, whose entry is not a victim's: somebody who is both has an entry as each. Only these two, because a
    /// role the agency made may be a victim's.
    /// </summary>
    private static readonly HashSet<string> SuspectRoles = new(StringComparer.OrdinalIgnoreCase) { "Suspect", "Arrestee" };

    /// <summary>The role of a report's victims, whom a screen lists first when the section is begun.</summary>
    private const string VictimRole = "Victim";

    public static bool IsVictimRole(string? role) => string.Equals(role, VictimRole, StringComparison.OrdinalIgnoreCase);

    public static bool IsSuspectRole(string? role) => role is not null && SuspectRoles.Contains(role);

    /// <param name="charges">The incident's own charges.</param>
    /// <param name="arrestShows">An arrest on the incident, one the reader may see, has a charge marked as family violence
    /// (<see cref="ArrestChargeLink.FamilyViolence"/>), as a plain assault's statute does not say so, or one that nobody has answered for and that is
    /// family violence by its own statute.</param>
    public static bool IsSignaled(Incident incident, IEnumerable<StatuteSection> charges, bool arrestShows, StateProfile state) =>
        incident.TexasFamilyViolenceOverride == true
        || arrestShows
        || incident.Victims.SelectMany(v => v.RelationshipList).Any(r => IsFamilyOrHousehold(r.Code, state))
        || charges.Any(IsFamilyViolence);

    /// <summary>
    /// A relationship that is, or may be, family, dating or household: in Texas the addendum's (its two that need the officer's word
    /// among them), elsewhere the FBI's family and partner values, and a cohabitant.
    /// </summary>
    public static bool IsFamilyOrHousehold(string relationship, StateProfile state) => IsFamily(relationship, state)
        || (state.HasTexasNibrsAddendum ? TexasNibrsCodes.ChoiceRelationships.Contains(relationship) : relationship == "CO");

    /// <summary>A family relationship by the agency's own rule for the figures and the state's indicator, needing nobody's word.</summary>
    public static bool IsFamily(string relationship, StateProfile state) => state.HasTexasNibrsAddendum
        ? TexasNibrsCodes.FamilyRelationships.Contains(relationship)
        : NibrsOffenseGroups.FamilyRelationships.Contains(relationship);

    /// <summary>A charge whose own statute is one of <see cref="TexasSections"/>, by the charge's state, not the agency's.</summary>
    public static bool IsFamilyViolence(StatuteSection charge)
    {
        if (charge.State != UsStates.Texas || !string.Equals(charge.Code?.Trim(), "PC", StringComparison.OrdinalIgnoreCase) || charge.Citation is null)
            return false;
        var citation = string.Concat(charge.Citation.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        return !citation.StartsWith(BrainOrSpineInjury, StringComparison.Ordinal) && TexasSections.Any(s => citation.StartsWith(s, StringComparison.Ordinal)
                                      && (citation.Length == s.Length || !char.IsAsciiDigit(citation[s.Length])));
    }
}

/// <summary>A charge's place in the law: the state, the code ("PC") and the section ("22.01(b)(2)(B)").</summary>
public readonly record struct StatuteSection(string State, string? Code, string? Citation);
