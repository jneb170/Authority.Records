namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>What the arrest check compares against: the agency's ORI and its today.</summary>
public sealed record NibrsArrestCheckContext(string? Ori, DateOnly Today);

/// <summary>
/// Checks an arrest's or a citation's apprehension as the record's own NIBRS view shows it (roadmap
/// 1.2). For an arrestee on a Group A incident it runs the field checks the incident shows, numbered
/// for the Arrestee Segment; checks that need the incident (656, 665, 071) stay on the incident. For
/// a Group B Arrest Report it runs the 7xx and 17xx edits and 088. A record not reported yet is
/// checked as it will be reported. A record that is not reported at all has no findings.
/// </summary>
public static class NibrsArrestCheck
{
    public static IReadOnlyList<NibrsFinding> Run(NibrsApprehension apprehension, NibrsArrestReport report, NibrsArrestCheckContext context)
    {
        var findings = new List<NibrsFinding>();
        var primary = apprehension.Primary;
        var kind = report.EffectiveKind;

        if (kind == NibrsArrestReportKind.NotReportable)
            return findings;

        var groupB = kind == NibrsArrestReportKind.GroupB;
        var segment = groupB ? "Group B" : "Arrestee";
        void Report(string number, string message) => NibrsIncidentCheck.Add(findings, number, segment, primary.Id, apprehension.Label, message);

        if (kind == NibrsArrestReportKind.WaitingForIncident)
        {
            Report("RMS-003",
                $"The arrest offense {apprehension.ArrestOffenseCode} (DE 45) is a Group A offense, but no incident it is linked to as the arrestee reports a Group A offense yet. "
                + "Link the incident with \"report as arrestee\" on, and report the offense on it; the arrest is reported with it.");
        }

        if (groupB && context.Ori is null)
            Report("701", "The agency's ORI (DE 1) is not set. An administrator enters it in the agency settings (AgencyOri).");

        NibrsIncidentCheck.CheckArresteeFields(apprehension, groupB, context.Today, Report);

        if (groupB && apprehension.TransactionNumberIsAnIncidentNumber)
        {
            Report("088",
                $"The arrest transaction number {apprehension.TransactionNumber.Value} (DE 41) is also one of the agency's incident numbers, which a Group B Arrest Report can't share. Change the arrest's number.");
        }

        return findings;
    }
}
