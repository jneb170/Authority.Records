using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

public static partial class NibrsIncidentCheck
{
    private static readonly HashSet<string> ViolentUnder11Offenses = ["09A", "09B", "11A", "120"];
    private const string DrivingUnderTheInfluence = "90D";

    // ---------------------------------------------------------------------
    // Arrestee segment: DE 40 to DE 52 (roadmap 1.2)
    // ---------------------------------------------------------------------

    private static void CheckArrestees(
        Incident incident,
        IReadOnlyList<IncidentOffense> offenses,
        IReadOnlyList<IncidentOffender> offenders,
        NibrsCheckContext context,
        List<NibrsFinding> findings)
    {
        foreach (var label in context.NotYetReportedList)
        {
            Add(findings, "RMS-004", "Arrestee", null, "Incident",
                $"{label} is linked to this incident but is not reported until it is opened or issued.");
        }

        var arrestees = context.ArresteeList;
        if (arrestees.Count == 0)
            return;

        var knownOffenders = offenders.Count(o => !o.IsUnknown);
        if (offenders.Count > 0 && knownOffenders == 0)
        {
            Add(findings, "656", "Arrestee", null, "Incident",
                "The incident has an arrestee but only the unknown offender (00). Enter the offender who was arrested.");
        }
        else if (arrestees.Count > knownOffenders)
        {
            Add(findings, "656", "Arrestee", null, "Incident",
                $"The incident has {arrestees.Count} arrestees but {knownOffenders} offender{(knownOffenders == 1 ? "" : "s")}. Every arrestee is also an offender: add the offenders.");
        }

        if (offenses.Any(o => o.OffenseCode == "09C"))
        {
            Add(findings, "669", "Arrestee", null, "Incident",
                "A justifiable homicide (09C) never has an arrest. Turn off \"report as arrestee\" on the arrest's link, or correct the offense.");
        }

        if (offenses.All(o => o.AttemptedCompleted == "U"))
        {
            Add(findings, "1610", "Arrestee", null, "Incident",
                "Every offense is U = Unfounded, so the incident should report no arrestee. Correct the offenses or the arrest's link.");
        }

        foreach (var arrestee in arrestees)
        {
            var primary = arrestee.Primary;
            var label = $"Arrestee {arrestee.SequenceLabel}: {arrestee.Apprehension.Label}";
            void Report(string number, string message) => Add(findings, number, "Arrestee", primary.Id, label, message);

            CheckArresteeFields(arrestee.Apprehension, groupB: false, context.Today, Report);

            if (context.IncidentDate is { } occurred && primary.ArrestDate < occurred)
                Report("665", "The arrest date (DE 42) is earlier than the incident date (DE 3). Correct either date.");

            if (incident.IsClearedExceptionally && incident.ExceptionalClearanceDate is { } cleared && primary.ArrestDate <= cleared)
            {
                Report("071", $"The incident is cleared exceptionally on {cleared:yyyy-MM-dd}, but this arrest was made on or before that date. An arrest clears the incident: remove the exceptional clearance, or correct the dates.");
            }
        }
    }

    /// <summary>
    /// The checks on one apprehension's own fields, numbered for an Arrestee Segment (6xx, 16xx) or a
    /// Group B Arrest Report (7xx, 17xx). Shared by the incident check and <see cref="NibrsArrestCheck"/>.
    /// </summary>
    internal static void CheckArresteeFields(NibrsApprehension apprehension, bool groupB, DateOnly today, Action<string, string> report)
    {
        string Number(string arrestee, string groupBReport) => groupB ? groupBReport : arrestee;

        var primary = apprehension.Primary;
        var details = primary.Details;

        var missing = Missing(
            primary.TypeOfArrest is null, "the type of arrest (DE 43)",
            apprehension.ArrestOffenseCode is null, "the arrest offense (DE 45)",
            details.ArmedWith.Count == 0, "what the arrestee was armed with (DE 46, 01 = Unarmed when nothing)",
            details.Age is null, "the age (DE 47, 00 when unknown)",
            details.Sex is null, "the sex (DE 48)",
            details.Race is null, "the race (DE 49)");
        if (missing.Length > 0)
            report(Number("601", "701"), $"Enter {missing} on {primary.Label}.");

        if (primary.ArrestDate > today)
            report(Number("605", "705"), "The arrest date (DE 42) is after today. Correct when the arrest was made.");

        var transaction = apprehension.TransactionNumber;
        if (transaction.HasInvalidCharacters)
        {
            report(Number("617", "717"),
                $"The number \"{primary.Number}\" gives the arrest transaction number (DE 41), which can use only A-Z, 0-9 and hyphens. Change the agency's number format.");
        }

        if (transaction.TooLong)
        {
            report("RMS-002",
                $"The number \"{primary.Number}\" is longer than {NibrsTransactionNumber.MaxLength} characters even without its hyphens, so it can't be the arrest transaction number (DE 41). Change the agency's number format.");
        }

        if (apprehension.TransactionNumberUsedElsewhere)
        {
            report("RMS-007",
                $"Another arrest or citation of the agency gives the same arrest transaction number {transaction.Value} (DE 41). Change one of the numbers.");
        }

        if (details.JuvenileDisposition is null && details.IsJuvenile)
            report(Number("652", "752"), "The arrestee is under 18, so enter the disposition (DE 52): H = Handled Within Department or R = Referred to Other Authorities.");
        else if (details.JuvenileDisposition is not null && details.IsAdult)
            report(Number("653", "753"), "The arrestee is 18 or older, so the juvenile disposition (DE 52) must be blank.");
        else if (details.JuvenileDisposition is null && details.IsPossibleJuvenile)
            report(Number("1640", "1740"), $"The age range {details.Age} averages under 18 but has no juvenile disposition (DE 52). Check the age or enter the disposition.");

        if (details.ParsedAge is { IsUnknown: false, Years: { } years } age)
        {
            if (years < 3)
                report(Number("1601", "1701"), $"The arrestee's age is {age.Value} (DE 47). Check that a sequence number was not entered as the age.");

            if (age.Value == NibrsAge.OverNinetyEight)
                report(Number("1641", "1741"), "Age 99 (DE 47) means over 98 years old. Use 00 when the age is unknown.");

            if (age.IsRange && age.Low == 1 && age.High >= 98)
                report(Number("1651", "1751"), $"The age range {age.Value} (DE 47) says nothing about the arrestee. Narrow it, or use 00 when the age is unknown.");

            if (apprehension.ArrestOffenseCode == DrivingUnderTheInfluence && years < 13)
                report(Number("1608", "1708"), "Driving under the influence (90D) with an arrestee under 13. Check the age (DE 47) or the arrest offense (DE 45).");

            if (!groupB && apprehension.ArrestOffenseCode is { } code && ViolentUnder11Offenses.Contains(code) && years < 11)
                report("1609", "Homicide, rape or robbery with an arrestee under 11. Check the age (DE 47) or the arrest offense (DE 45).");
        }

        if (apprehension.HasDifferentOffenseCodes)
        {
            var codes = string.Join(", ", apprehension.Records.Select(r => r.Details.ArrestOffenseCode).OfType<string>().Distinct());
            report("RMS-005",
                $"The records of this apprehension give different arrest offenses ({codes}). Only {primary.Label}'s, {apprehension.ArrestOffenseCode}, is reported (DE 45): make it the most serious.");
        }

        if (apprehension.Records.Count > 1)
        {
            report("RMS-006",
                $"{apprehension.Label} are reported as one apprehension: the same person on the same day. If they were separate arrests, say so to the records unit.");
        }
    }
}
