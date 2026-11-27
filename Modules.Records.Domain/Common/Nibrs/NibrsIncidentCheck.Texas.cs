using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

public static partial class NibrsIncidentCheck
{
    private static readonly HashSet<string> ParentCodes = ["PA"];
    private static readonly HashSet<string> ChildCodes = ["CH"];
    private static readonly HashSet<string> SpouseCodes = ["SE", "CS", "XS"];
    private static readonly HashSet<string> SiblingCodes = ["SB", "SS"];
    private static readonly HashSet<string> GrandchildCodes = ["GC", "SC"];
    private static readonly HashSet<string> GrandparentCodes = ["GP", "SP"];

    // ---------------------------------------------------------------------
    // Texas DPS addendum (roadmap 1.2, specification section 3), for a state profile that has it
    // ---------------------------------------------------------------------

    /// <summary>The Texas rules on NIBRS segments 1 to 7.</summary>
    private static void CheckTexasSegments(
        IReadOnlyList<IncidentOffense> offenses,
        IReadOnlyList<IncidentVictim> victims,
        IReadOnlyList<IncidentOffender> offenders,
        List<NibrsFinding> findings)
    {
        foreach (var offense in offenses)
        {
            var label = OffenseLabel(offense);
            void Report(string number, string message) => Add(findings, number, "Offense", offense.Id, label, message);
            var weapons = offense.WeaponList.Select(w => w.Code).ToList();

            if (offense.OffenseCode == "36B")
                Report("T-203", "Statutory rape (36B) is not reportable in Texas. Report the forcible sex offense against a child (11A to 11D) instead.");

            if (TexasNibrsCodes.WeaponRequiredOffenses.Contains(offense.OffenseCode) && weapons.Contains("99"))
                Report("T-221", $"In Texas the weapon for {offense.OffenseCode} can't be 99 = None. Enter the weapon or force used, such as 40 = Personal Weapons.");

            if (offense.OffenseCode == "210" && weapons.Count > 0 && !(weapons.Count == 1 && weapons[0] == "99"))
                Report("T-285", "In Texas extortion/blackmail (210) is reported with weapon 99 = None.");

            var bias = offense.BiasMotivationCodes;
            if (bias.Contains("99"))
                Report("T-1920", "Bias 99 = Unknown is resubmitted after the investigation as 88 = None or the bias found (DE 8A).");
            if (bias.Count > 1)
                Report("T-1921", "More than one bias motivation is entered (DE 8A). Check that each applies.");
        }

        if (offenses.Select(o => o.LocationType).OfType<string>().Distinct().Count() > 1)
        {
            Add(findings, "T-208", "Offense", null, "Incident",
                "In Texas every offense of an incident has the same location type (DE 9). Make them match.");
        }

        var codes = offenses.Select(o => o.OffenseCode).ToHashSet();
        foreach (var victim in victims)
        {
            var label = $"Victim {victim.SequenceLabel}";
            void Report(string number, string message) => Add(findings, number, "Victim", victim.Id, label, message);
            var suffered = victim.OffenseCodeList;
            var relationships = victim.RelationshipList;

            if (suffered.Contains("36A") && victim.ParsedAge is { IsUnknown: false, High: { } high } && high < TexasNibrsCodes.ChildAge)
                Report("T-451", "In Texas an incest (36A) victim can't be under 17. Report the sex offense against a child instead, or correct the age.");

            if (suffered.Any(TexasNibrsCodes.ForcibleSexOffenses.Contains) && relationships.Any(r => r.Code == NibrsCodes.RelationshipVictimWasOffender))
                Report("T-473", "In Texas VO = Victim Was Offender is not used for a forcible sex offense (11A to 11D).");

            if (suffered.Contains("36A") && relationships.FirstOrDefault(r => !TexasNibrsCodes.IncestRelationships.Contains(r.Code)) is { } notFamily)
            {
                Report("T-486", $"An incest (36A) victim's relationship to offender {notFamily.OffenderSequenceNumber:00} is {notFamily.Code}. "
                    + "In Texas it is PA, SP, SB, CH, SC, GP, GC or OF.");
            }

            if (suffered.Contains("13A")
                && offenses.Any(o => o.OffenseCode == "13A" && o.WeaponList.Any(w => w.Code == "40"))
                && victim.InjuryCodes.Any(i => i is "N" or "M"))
            {
                Report("T-484", "In Texas an aggravated assault with personal weapons (40) has an injury other than N = None or M = Apparent Minor Injury. "
                    + "Correct the injury, or report a simple assault (13B).");
            }
        }

        if (codes.Contains("120") && !victims.Any(v => v.IsPerson && v.OffenseCodeList.Contains("120")))
        {
            Add(findings, "T-487", "Victim", null, "Incident",
                "In Texas a robbery (120) has at least one individual (I) or law enforcement officer (L) victim.");
        }

        if (codes.Contains("36A"))
        {
            foreach (var offender in offenders.Where(o => !o.IsUnknown && o.ParsedAge is { IsUnknown: false, High: < TexasNibrsCodes.ChildAge }))
            {
                Add(findings, "T-551", "Offender", offender.Id, $"Offender {offender.SequenceLabel}",
                    "In Texas an incest (36A) offender can't be under 17. Correct the age or the offense.");
            }
        }
    }

    /// <summary>The family violence rules (Segment 8, T2).</summary>
    private static void CheckTexasFamilyViolence(Incident incident, List<NibrsFinding> findings)
    {
        var indicator = TexasFamilyViolence.Evaluate(incident);
        if (!indicator.Applies)
            return;

        void Report(string number, string message) => Add(findings, number, "Family violence", null, "Incident", message);
        var relationships = incident.Victims.SelectMany(v => v.RelationshipList).Select(r => r.Code).ToList();
        var family = relationships.Any(TexasNibrsCodes.FamilyRelationships.Contains);
        var choice = relationships.Any(TexasNibrsCodes.ChoiceRelationships.Contains);

        if (indicator.NeedsChoice)
            Report("T-850", "A victim's relationship to an offender is OK = Otherwise Known or CO = Cohabitant. Say whether this is family violence (T2): Y or N.");

        if (indicator.Effective == true)
        {
            if (!family && !choice)
                Report("T-844", "Family violence is Y, but no victim has a family relationship to an offender. Correct the relationships or the indicator.");
            if (!incident.Offenses.Any(o => TexasNibrsCodes.FamilyViolenceOffenses.Contains(o.OffenseCode)))
                Report("T-846", "Family violence is Y, but no offense is one DPS collects family violence for (assault, homicide, kidnapping, robbery, sex offenses, human trafficking).");
            if (relationships.Contains("OK"))
                Report("T-1863", "OK = Otherwise Known with family violence Y is only for roommates, people living in the same dwelling. Check the relationship.");
        }

        if (indicator.Effective == false && family)
            Report("T-845", "Family violence is N, but a victim's relationship to an offender is a family relationship. Correct the relationship or the indicator.");
    }

    /// <summary>The sexual assault rules (Segment 9). Runs whether or not the incident has offenses: a standalone Segment 9 has none.</summary>
    private static void CheckTexasSexualAssault(Incident incident, List<NibrsFinding> findings)
    {
        var offenses = incident.Offenses;
        var codes = offenses.Select(o => o.OffenseCode).ToHashSet();
        var lines = incident.TexasSexOffenses;
        var hasGroupA = offenses.Any(o => o.Offense?.Group == NibrsOffenseGroup.GroupA);

        foreach (var line in lines)
        {
            void Report(string number, string message) => Add(findings, number, "Sexual assault", line.Id, line.Label, message);
            var lineCodes = line.CodeList;
            var extended = line.Extended;

            IncidentVictim? victim = null;
            IncidentOffender? offender = null;
            if (extended is null)
            {
                victim = incident.Victims.FirstOrDefault(v => v.SequenceNumber == line.VictimSequenceNumber && v.VictimType == NibrsCodes.VictimIndividual);
                offender = incident.Offenders.FirstOrDefault(o => o.SequenceNumber == line.OffenderSequenceNumber);
                if (victim is null)
                    Report("RMS-010", $"Victim {line.VictimSequenceNumber:000} is not an individual (I) victim of this incident. Choose the victim, or add the victim first.");
                if (offender is null)
                    Report("RMS-011", $"Offender {line.OffenderSequenceNumber:00} is not on this incident. Choose the offender, or add the offender first.");
            }

            var victimAge = extended is not null ? ParseAge(extended.VictimAge, infant: true) : victim?.ParsedAge;
            var offenderAge = extended is not null ? ParseAge(extended.OffenderAge, infant: false) : offender?.ParsedAge;
            var relationship = extended is not null
                ? extended.Relationship
                : victim?.RelationshipList.FirstOrDefault(r => r.OffenderSequenceNumber == line.OffenderSequenceNumber)?.Code;

            if (lineCodes.Any(c => c is "02" or "03") && victimAge is { IsUnknown: false, Low: { } low } && low >= TexasNibrsCodes.ChildAge)
                Report("T-915", "Indecency with a child (02, 03) needs a victim under 17. Correct the age or the code.");
            if (lineCodes.Contains("06") && victimAge is { IsUnknown: false, Low: { } low18 } && low18 >= 18)
                Report("T-916", "Sexual performance by a child (06) needs a victim under 18. Correct the age or the code.");
            if (lineCodes.Any(c => c is "04" or "05") && !codes.Overlaps(["11A", "11B", "11C"]))
                Report("T-928", "Sexual assault or aggravated sexual assault (04, 05) needs rape, sodomy or sexual assault with an object (11A, 11B, 11C) on the incident.");
            if (lineCodes.Contains("06") && !codes.Contains("370"))
                Report("T-929", "Sexual performance by a child (06) needs pornography/obscene material (370) on the incident.");
            if (!hasGroupA && lineCodes.Any(c => c is not ("03" or "08")))
                Report("T-942", "The incident has no Group A offense, so its Texas sexual assault lines can use only 03 and 08. Add the offense, or correct the codes.");
            if (lineCodes.Contains("07") && lineCodes.Contains("08"))
                Report("T-951", "07 and 08 can't both be on one line: 08 is a lesser included offense of 07.");

            if (extended is not null)
            {
                var missing = Missing(
                    extended.VictimAge is null, "the victim's age", extended.VictimSex is null, "sex", extended.VictimRace is null, "race",
                    extended.OffenderAge is null, "the offender's age", extended.OffenderSex is null, "the offender's sex", extended.OffenderRace is null, "the offender's race");
                if (missing.Length > 0)
                    Report("T-939", $"With 03, 06 or 08, enter {missing}.");
                if (extended.Weapons.Count == 0)
                    Report("T-940", "With 03, 06 or 08, enter the weapon or force (99 = None when none).");
                if (extended.Injuries.Count == 0)
                    Report("T-952", "With 03, 06 or 08, enter the injury (N = None when none).");
                if (extended.LocationType is null)
                    Report("T-953", "With 03, 06 or 08, enter the location type.");
                if (extended.OffenderSuspectedOfUsing.Count == 0)
                    Report("T-954", "With 03, 06 or 08, enter what the offender was suspected of using (N = Not Applicable when nothing).");
                if (extended.BiasMotivations.Count == 0)
                    Report("T-955", "With 03, 06 or 08, enter the bias motivation (88 = None when none).");
                if (extended.LocationType is { } location && offenses.Select(o => o.LocationType).OfType<string>().FirstOrDefault() is { } offenseLocation && location != offenseLocation)
                    Report("T-985", $"The line's location type {location} differs from the offenses' {offenseLocation}. In Texas every location of an incident matches.");
                if (extended.BiasMotivations.Count > 0 && offenses.Where(o => o.Offense?.Group == NibrsOffenseGroup.GroupA).ToList() is { Count: > 0 } groupA
                    && !groupA.Any(o => o.BiasMotivationCodes.ToHashSet().SetEquals(extended.BiasMotivations)))
                {
                    Report("T-990", "The line's bias motivation differs from the bias reported on the incident's Group A offense (DE 8A). Make them match.");
                }
            }

            if (relationship is null && (extended is not null || line.OffenderSequenceNumber != IncidentOffender.UnknownSequenceNumber))
            {
                Report("T-958", extended is not null
                    ? "Enter the victim's relationship to the offender."
                    : $"Victim {line.VictimSequenceNumber:000} has no relationship to offender {line.OffenderSequenceNumber:00} (DE 35). Enter it on the victim.");
            }

            CheckTexasAgesFitRelationship(relationship, victimAge, offenderAge, Report);

            if (offenderAge is { IsUnknown: false, Years: <= 10 })
                Report("T-1870", "The offender is 10 or younger. Check the age.");

            var offenderUnknown = extended is not null
                ? extended.OffenderAge is NibrsAge.Unknown || extended.OffenderSex == "U" || extended.OffenderRace == "U"
                : line.OffenderSequenceNumber == IncidentOffender.UnknownSequenceNumber || offender is { Age: NibrsAge.Unknown } or { Sex: "U" } or { Race: "U" };
            if (offenderUnknown)
                Report("T-1923", "The offender is 00 = Unknown or has an unknown age, sex or race. Check that the offense still meets its age, sex and relationship requirements.");

            if (lineCodes.Contains("01") && victimAge is { IsUnknown: false, Low: >= 14 })
                Report("T-1924", "Continuous sexual abuse (01) needs a victim under 14 or a disabled person. Check the victim.");
        }

        // A NIBRS victim of a forcible sex offense needs a line with the matching Texas codes.
        foreach (var victim in incident.Victims.Where(v => v.VictimType == NibrsCodes.VictimIndividual))
        {
            var suffered = victim.OffenseCodeList;
            var theirCodes = lines.Where(l => l.VictimSequenceNumber == victim.SequenceNumber).SelectMany(l => l.CodeList).ToHashSet();
            void Report(string number, string message) => Add(findings, number, "Sexual assault", victim.Id, $"Victim {victim.SequenceLabel}", message);

            if (suffered.Any(c => c is "11A" or "11B" or "11C") && !theirCodes.Overlaps(["01", "04", "05"]))
                Report("T-980", "A victim of rape, sodomy or sexual assault with an object (11A to 11C) needs a Texas sexual assault line with 01, 04 or 05.");
            if (suffered.Contains("11C") && !theirCodes.Overlaps(["01", "04", "05", "09"]))
                Report("T-983", "A victim of sexual assault with an object (11C) needs a Texas sexual assault line with 01, 04, 05 or 09.");
            if (suffered.Contains("11D") && victim.ParsedAge is { IsUnknown: false } age)
            {
                if (age.High < TexasNibrsCodes.ChildAge && !theirCodes.Overlaps(["01", "02", "07"]))
                    Report("T-981", "A victim of fondling (11D) under 17 needs a Texas sexual assault line with 01, 02 or 07.");
                else if (age.Low >= TexasNibrsCodes.ChildAge && !theirCodes.Overlaps(["01", "07"]))
                    Report("T-982", "A victim of fondling (11D) aged 17 or older needs a Texas sexual assault line with 01 or 07.");
            }

            if (suffered.Contains("64A") && victim.ParsedAge is { IsUnknown: false, High: < 14 } && !theirCodes.Contains("01"))
                Report("T-1873", "Human trafficking for commercial sex acts (64A) with a victim under 14 may also be continuous sexual abuse of a young child (01). Check, and add the line if it is.");
        }
    }

    private static void CheckTexasAgesFitRelationship(string? relationship, NibrsAge? victim, NibrsAge? offender, Action<string, string> report)
    {
        if (relationship is null || victim is not { IsUnknown: false, Years: { } v })
            return;

        if (SpouseCodes.Contains(relationship) && v < 14)
            report("T-1866", "The victim is the offender's spouse or ex-spouse and under 14. Check the ages and the relationship.");

        if (offender is not { IsUnknown: false, Years: { } o })
            return;

        if (ParentCodes.Contains(relationship) && v - o < 15)
            report("T-1864", "The victim is the offender's parent and less than 15 years older. Check the ages and the relationship.");
        if (ChildCodes.Contains(relationship) && o - v < 15)
            report("T-1865", "The victim is the offender's child and less than 15 years younger. Check the ages and the relationship.");
        if (SiblingCodes.Contains(relationship) && Math.Abs(v - o) >= 18)
            report("T-1867", "The victim is the offender's sibling or stepsibling, with 18 years or more between them. Check the ages and the relationship.");
        if (GrandchildCodes.Contains(relationship) && v > o)
            report("T-1868", "The victim is the offender's grandchild or stepchild and older than the offender. Check the ages and the relationship.");
        if (GrandparentCodes.Contains(relationship) && v < o)
            report("T-1869", "The victim is the offender's grandparent or stepparent and younger than the offender. Check the ages and the relationship.");
    }

    private static NibrsAge? ParseAge(string? text, bool infant) =>
        text is not null && NibrsAge.TryParse(text, infant, out var age, out _) ? age : null;
}
