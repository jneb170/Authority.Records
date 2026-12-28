using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// An arrest's custody record on the arrest report (post-MVP item 5, D16): what is recorded, and no line for what is not. The clocks are
/// not printed, because a printed one is wrong an hour later. The nationality is on this report, which stays with those who work the
/// case, and on nothing released to the public. So is what a juvenile's record alone has (post-MVP item 6): the parent told, the adult they
/// were released to, and what became of the case.
/// </summary>
internal static class CustodyLines
{
    /// <param name="wallClock">The report's own way to write a time, with its zone (<see cref="ReportPrinter.WallClock"/>).</param>
    /// <param name="labels">The labels of the picklist items named (<see cref="ReportParts.LabelsAsync"/>).</param>
    /// <param name="text">What replaces a protected victim's name in typed text (<see cref="PseudonymSubstitution.Text"/>).</param>
    /// <param name="pseudonym">Whether a pseudonym stands for the person: the country would help to say who they are, and a parent's name would.</param>
    public static IReadOnlyList<ReportField> Of(
        ArrestCustodyDto custody, Func<DateTime, string, string> wallClock, Func<Guid?, string?> labels, Func<string?, string?> text, bool pseudonym)
    {
        var lines = new List<ReportField>();
        string? Time(CustodyTimeDto? time) => time is null ? null : wallClock(time.At, time.Zone);
        void Add(string field, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                lines.Add(new ReportField(ArrestCustodyFields.Label(field, custody.Answer), value));
        }

        Add(ArrestCustodyFields.Answer, ArrestCustodyAnswers.Label(custody.Answer!));
        Add(ArrestCustodyFields.Facility, labels(custody.FacilityId));
        Add(ArrestCustodyFields.Place, text(custody.PlaceName));
        Add(ArrestCustodyFields.BookedAt, Time(custody.BookedAt));
        Add(ArrestCustodyFields.MedicalReleaseAt, Time(custody.MedicalReleaseAt));
        Add(ArrestCustodyFields.MagistrateAt, Time(custody.MagistrateAt));
        Add(ArrestCustodyFields.MagistrateName, text(custody.MagistrateName));
        Add(ArrestCustodyFields.ProbableCauseAt, Time(custody.ProbableCauseAt));
        Add(ArrestCustodyFields.ReleasedAt, Time(custody.ReleasedAt));
        Add(ArrestCustodyFields.ReleaseMethod, labels(custody.ReleaseMethodId));
        if (custody.Juvenile is { } juvenile)
            AddJuvenile(juvenile);
        // Yes when the box is ticked or an affidavit is sworn, and which (post-MVP item 12, PR 2).
        Add(ArrestCustodyFields.Affidavit, custody.SwornAffidavit is { } sworn
            ? $"{(sworn.IsDeclaration ? "Declared" : "Sworn")} {Time(sworn.SwornAt)} (affidavit {sworn.Number})"
            : custody.AffidavitWritten ? "Written" : "Not recorded as written");
        Add(ArrestCustodyFields.ForeignNational, custody.ForeignNational switch { true => "Yes", false => "No", null => null });
        Add(ArrestCustodyFields.Country, custody.CountryId is null ? null : pseudonym ? PseudonymSubstitution.WithheldCell : labels(custody.CountryId));
        Add(ArrestCustodyFields.ConsularRightsAt, Time(custody.ConsularRightsAt));
        Add(ArrestCustodyFields.ConsulateToldAt, Time(custody.ConsulateToldAt));
        return lines;

        string? Relative(string? words) => pseudonym && !string.IsNullOrWhiteSpace(words) ? PseudonymSubstitution.WithheldCell : text(words);

        void AddJuvenile(JuvenileCustodyDto juvenile)
        {
            Add(ArrestCustodyFields.ReleasedToName, Relative(juvenile.ReleasedToName));
            Add(ArrestCustodyFields.ReleasedToRelation, juvenile.ReleasedToRelation is { } adult ? JuvenileAdults.Label(adult) : null);
            Add(ArrestCustodyFields.ReturnPromised, juvenile.ReturnPromised switch { true => "Yes", false => "No", null => null });
            Add(ArrestCustodyFields.JuvenileFacility, labels(juvenile.FacilityId));
            Add(ArrestCustodyFields.ProcessingOffice, labels(juvenile.ProcessingOfficeId));
            Add(ArrestCustodyFields.ProcessingInAt, Time(juvenile.ProcessingInAt));
            Add(ArrestCustodyFields.ProcessingOutAt, Time(juvenile.ProcessingOutAt));
            Add(ArrestCustodyFields.ParentName, Relative(juvenile.ParentName));
            Add(ArrestCustodyFields.ParentRelation, juvenile.ParentRelation is { } parent ? JuvenileAdults.Label(parent) : null);
            // Said even when it is not recorded: whoever reviews the report looks for it. One who took the juvenile home was told then, as the clock has it.
            var tookHome = juvenile.ReleasedToRelation is { } taker && JuvenileAdults.MustBeTold.Contains(taker) ? Time(custody.ReleasedAt) : null;
            Add(ArrestCustodyFields.ParentToldAt, Time(juvenile.ParentToldAt)
                ?? (!juvenile.Applies ? null : tookHome is null ? "Not recorded" : $"When the juvenile was released to them, {tookHome}"));
            Add(ArrestCustodyFields.ParentNote, Relative(juvenile.ParentNote));
            if (juvenile.NamesWithheld)
                lines.Add(new ReportField("Relatives' names", PseudonymSubstitution.WithheldCell));
            Add(ArrestCustodyFields.CourtOfficeToldAt, Time(juvenile.CourtOfficeToldAt));
            Add(ArrestCustodyFields.StatementWarnedAt, Time(juvenile.StatementWarnedAt));
            Add(ArrestCustodyFields.StatementWarnedBy, text(juvenile.StatementWarnedBy));
            Add(ArrestCustodyFields.CaseHandling, juvenile.CaseHandling is { } handling ? JuvenileCaseHandlings.Label(handling) : null);
            Add(ArrestCustodyFields.CaseHandledAt, Time(juvenile.CaseHandledAt));
        }
    }
}
