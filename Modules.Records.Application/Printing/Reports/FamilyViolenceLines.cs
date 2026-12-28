using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// The family violence section on the incident report (post-MVP item 7, D9): what is recorded, and no line for what is not. A victim is the
/// persons table's own entry ("Victim 1") and never a name, so a pseudonym is kept by that table alone. What is still owed is not printed,
/// because a printed list is wrong once somebody has done it. The section is on the agency's own report and on nothing released to the public.
/// </summary>
internal static class FamilyViolenceLines
{
    /// <summary>What the section prints; empty where nobody has answered and the report shows no sign of family violence.</summary>
    /// <param name="wallClock">The report's own way to write a time, with its zone (<see cref="ReportPrinter.WallClock"/>).</param>
    public static IReadOnlyList<ReportBlock> Of(FamilyViolenceDto section, Func<DateTime, string, string> wallClock)
    {
        if (section.Answer is null)
            return section.Signaled ? [new ReportNote("Nobody has said yet whether this is family violence.")] : [];

        var fields = new List<ReportField>();
        void Add(string field, string? value)
        {
            if (value is not null)
                fields.Add(new ReportField(FamilyViolenceFields.Label(field), value));
        }
        string? Time(CustodyTimeDto? time) => time is null ? null : wallClock(time.At, time.Zone);

        Add(FamilyViolenceFields.Answer, Label(section.Answer, FamilyViolenceAnswers.All));
        Add(FamilyViolenceFields.ChildrenPresent, YesNo(section.ChildrenPresent));
        Add(FamilyViolenceFields.DeadlyWeapon, YesNo(section.DeadlyWeapon));
        Add(FamilyViolenceFields.EarlierViolence, Label(section.EarlierViolence, FamilyViolenceHistory.All));
        Add(FamilyViolenceFields.OrderRequestedBy, Label(section.OrderRequestedBy, EmergencyOrderRequesters.All));
        Add(FamilyViolenceFields.FosterHome, YesNo(section.FosterHome));
        Add(FamilyViolenceFields.FosterHomeReportedAt, Time(section.FosterHomeReportedAt));
        Add(FamilyViolenceFields.SuspectMilitary, YesNo(section.SuspectMilitary));
        Add(FamilyViolenceFields.MilitaryNoticeAt, Time(section.MilitaryNoticeAt));

        var concerns = FamilyViolenceAnswers.Concerns(section.Answer);
        if (!concerns && section.Victims.Count == 0)
            return [new ReportFields(fields)];

        // Under a "no" only the notice is asked, and a column nobody was asked would read as left blank.
        List<string> headers = [FamilyViolenceFields.Label(FamilyViolenceFields.Person), "Written notice"];
        if (concerns)
            headers.AddRange([FamilyViolenceFields.Label(FamilyViolenceFields.Injury), FamilyViolenceFields.Label(FamilyViolenceFields.InjuriesPhotographed),
                FamilyViolenceFields.Label(FamilyViolenceFields.BreathingImpeded)]);
        var lethality = section.Victims.Any(v => v.Lethality is not null);
        if (lethality)
            headers.Add(FamilyViolenceFields.Label(FamilyViolenceFields.Lethality));
        return
        [
            new ReportFields(fields),
            new ReportTable(headers, [.. section.Victims.Select(v => (IReadOnlyList<string?>)
            [
                $"{v.RoleLabel ?? "Person"} {v.SequenceNumber}",
                Time(v.NoticeGivenAt) is { } given ? $"Given {given}"
                    : v.NoticeNotGiven is { } why ? $"Not given: {Label(why, FamilyViolenceNoticeReasons.All)}" : "Not recorded",
                .. concerns ? [Label(v.Injury, FamilyViolenceInjuries.All), YesNo(v.InjuriesPhotographed), YesNo(v.BreathingImpeded)] : Array.Empty<string?>(),
                .. lethality ? [Label(v.Lethality, LethalityResults.All)] : Array.Empty<string?>(),
            ])], "No victims listed."),
        ];
    }

    private static string? YesNo(bool? answer) => answer switch { true => "Yes", false => "No", null => null };

    private static string? Label(string? code, IReadOnlyList<FamilyViolenceChoice> choices) =>
        code is null ? null : choices.FirstOrDefault(c => c.Code == code)?.Label ?? code;
}
