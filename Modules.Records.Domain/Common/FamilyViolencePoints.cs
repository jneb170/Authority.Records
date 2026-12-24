namespace Modules.Records.Domain.Common;

/// <summary>Something the section should say, or that follows from what it says.</summary>
/// <param name="Code">One of <see cref="FamilyViolencePoints"/>' codes.</param>
/// <param name="State">One of <see cref="FamilyViolencePoints"/>' states.</param>
/// <param name="Law">The law it rests on, where the agency's state has one on file.</param>
/// <param name="InvolvementId">The victim it is about, by their entry on the incident; the text names nobody.</param>
/// <param name="DueAtUtc">When it must be done by, where the law gives hours.</param>
public sealed record FamilyViolencePoint(string Code, string State, string Text, string? Law = null, Guid? InvolvementId = null, DateTime? DueAtUtc = null);

/// <summary>What the points are worked out from, beside the section itself.</summary>
/// <param name="Signaled">The report shows signs of family violence (<see cref="FamilyViolenceCall.IsSignaled"/>).</param>
/// <param name="FamilyRelationship">A victim's relationship to an offender is a family one by the agency's own rule for the indicator.</param>
/// <param name="FamilyVictimsNotListed">How many victims with such a relationship the section leaves out.</param>
/// <param name="CalledAtUtc">When the call or the report came in, which the state's hours count from.</param>
public sealed record FamilyViolenceFacts(bool Signaled, bool FamilyRelationship, int FamilyVictimsNotListed, DateTime CalledAtUtc);

/// <summary>
/// What an officer, a sergeant and a prosecutor look for on a family violence report, worked out from the section whenever it is read and
/// never stored (post-MVP item 7, D7). Nothing is refused for a point; what a report cannot be submitted without is
/// <see cref="IncidentReportRequirements.FamilyViolence"/>.
/// </summary>
public static class FamilyViolencePoints
{
    // What it is about
    public const string Answer = "answer";
    public const string Victims = "victims";
    public const string Notice = "notice";
    public const string Unlisted = "unlisted";
    public const string Relationship = "relationship";
    public const string Breathing = "breathing";
    public const string EmergencyOrder = "emergency-order";
    public const string Photos = "photos";
    public const string Lethality = "lethality";
    public const string FosterHome = "foster-home";
    public const string MilitaryNotice = "military-notice";

    // How it stands
    /// <summary>Something is still to be done or said.</summary>
    public const string Missing = "missing";

    /// <summary>It is to be done by a time that has not come.</summary>
    public const string Due = "due";

    /// <summary>It was to be done by a time that has passed.</summary>
    public const string Past = "past";

    /// <summary>Something to know.</summary>
    public const string Note = "note";

    public static IReadOnlyList<FamilyViolencePoint> Of(
        FamilyViolenceEntry section, FamilyViolenceFacts facts, FamilyViolenceQuestions asked, FamilyViolenceLaw? law, DateTime nowUtc)
    {
        if (section.Answer is null)
            return facts.Signaled ? [new(Answer, Missing, "Say whether this is family violence.")] : [];

        var points = new List<FamilyViolencePoint>();
        if (!FamilyViolenceAnswers.Concerns(section.Answer))
        {
            if (facts.FamilyRelationship)
                points.Add(new(Relationship, Note,
                    "This says it is not family violence, but a victim's relationship to an offender is a family one. Correct the one that is wrong."));
            return points;
        }

        if (section.VictimList.Count == 0)
            points.Add(new(Victims, Missing, "List each victim, and say when they were given the written notice.", law?.Notice));
        foreach (var victim in section.VictimList.Where(v => !v.NoticeAnswered))
            points.Add(new(Notice, Missing, "Say when this victim was given the written notice, or why they were not.", law?.Notice, victim.InvolvementId));
        // By number only: which of the report's people it is could tie a victim shown by a pseudonym to their segment.
        if (facts.FamilyVictimsNotListed > 0)
            points.Add(new(Unlisted, Note, facts.FamilyVictimsNotListed == 1
                ? "A victim with a family relationship to an offender is not listed here."
                : $"{facts.FamilyVictimsNotListed} victims with a family relationship to an offender are not listed here."));

        if (law is not null)
        {
            foreach (var victim in section.VictimList.Where(v => v.BreathingImpeded == true))
                points.Add(new(Breathing, Note,
                    $"Impeding the breath or circulation of a family or household member makes an assault {law.BreathingLevel}.", law.Breathing, victim.InvolvementId));
            if (section.OrderMandatory)
                points.Add(new(EmergencyOrder, Note,
                    "If the suspect is arrested for this, the magistrate must issue an order for emergency protection: a deadly weapon was used or shown, or a victim has serious bodily injury.",
                    law.EmergencyOrder));
            if (section is { FosterHome: true, FosterHomeReportedAtUtc: null })
            {
                var due = facts.CalledAtUtc.AddHours(law.FosterHomeHours);
                points.Add(new(FosterHome, nowUtc > due ? Past : Due,
                    $"Tell the Department of Family and Protective Services within {law.FosterHomeHours} hours: the address, or that of somebody involved, is a foster home's.", law.FosterHome, DueAtUtc: due));
            }
            if (section is { SuspectMilitary: true, MilitaryNoticeAtUtc: null })
                points.Add(new(MilitaryNotice, Missing,
                    "Send the written notice to the staff judge advocate or the provost marshal of the suspect's service.", law.Military));
        }

        foreach (var victim in section.VictimList)
        {
            if (victim.Injury is FamilyViolenceInjuries.Visible or FamilyViolenceInjuries.Serious && victim.InjuriesPhotographed != true)
                points.Add(new(Photos, Missing, "Photograph this victim's injuries.", InvolvementId: victim.InvolvementId));
            if (asked.Lethality && victim.Lethality is null)
                points.Add(new(Lethality, Missing, "Record this victim's lethality assessment.", InvolvementId: victim.InvolvementId));
        }
        return points;
    }
}
