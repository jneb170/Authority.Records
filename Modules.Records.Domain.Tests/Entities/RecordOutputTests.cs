using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The output log (1.7): every print and export is one row, numbered per agency and year, and audited.</summary>
public sealed class RecordOutputTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 11, 26, 16, 0, 0, DateTimeKind.Utc);

    private static RecordOutput IncidentPrint(string? recipient = null, IReadOnlyCollection<string>? sections = null) =>
        RecordOutput.Print(Jurisdiction, Agency, 2026, 45, RecordOutputs.IncidentReport, RecordOutputs.Pdf,
            "Incident", Guid.NewGuid(), 12, sections ?? [PrintSections.Front, PrintSections.Persons], recipient, User, At);

    [Fact]
    public void A_print_records_its_subject_sections_and_recipient_and_raises_the_audit_event()
    {
        var subject = Guid.NewGuid();
        var output = RecordOutput.Print(Jurisdiction, Agency, 2026, 45, RecordOutputs.IncidentReport, RecordOutputs.Pdf,
            "Incident", subject, 12, [PrintSections.Front, PrintSections.Narratives], "  Harris County DA  ", User, At);

        Assert.Equal(RecordOutputs.Print, output.Kind);
        Assert.Equal(RecordOutputs.Completed, output.Outcome);
        Assert.Equal(subject, output.SubjectId);
        Assert.Equal("front,narratives", output.Sections);
        Assert.Equal("Harris County DA", output.Recipient);
        Assert.Null(output.RowCount);
        Assert.Equal("P-2026-000045", output.DisplayNumber);

        var e = Assert.IsType<RecordOutputRecordedDomainEvent>(Assert.Single(output.DomainEvents));
        Assert.Equal(output.Id, e.AggregateId);
        Assert.Equal(subject, e.SubjectId);
        Assert.Equal(12, e.SubjectRecordNumber);
        Assert.Equal(User, e.UserId);
        Assert.Equal("Harris County DA", e.Recipient);
    }

    [Fact]
    public void A_blank_recipient_is_not_kept()
    {
        Assert.Null(IncidentPrint(recipient: "   ").Recipient);
    }

    [Fact]
    public void A_print_without_sections_stores_none()
    {
        Assert.Null(IncidentPrint(sections: []).Sections);
    }

    [Fact]
    public void A_recipient_over_the_limit_is_refused()
    {
        Assert.Throws<ArgumentException>(() => IncidentPrint(recipient: new string('x', RecordOutputs.RecipientMaxLength + 1)));
    }

    [Fact]
    public void A_print_must_be_a_print_type_and_name_its_record()
    {
        Assert.Throws<ArgumentException>(() => RecordOutput.Print(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentList,
            RecordOutputs.Pdf, "Incident", Guid.NewGuid(), 1, [], null, User, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.Print(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentReport,
            RecordOutputs.Pdf, "Incident", Guid.Empty, 1, [], null, User, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.Print(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentReport,
            "Docx", "Incident", Guid.NewGuid(), 1, [], null, User, At));
    }

    [Fact]
    public void An_export_records_its_counts_and_filter_and_has_no_subject()
    {
        var output = RecordOutput.Export(Jurisdiction, Agency, 2026, 46, RecordOutputs.NameList, RecordOutputs.Csv,
            "last name starts with SMI", 214, 3, User, At);

        Assert.Equal(RecordOutputs.Export, output.Kind);
        Assert.Equal(RecordOutputs.Completed, output.Outcome);
        Assert.Equal(214, output.RowCount);
        Assert.Equal(3, output.WithheldCount);
        Assert.Null(output.SubjectId);
        Assert.Null(output.Sections);

        var e = Assert.IsType<RecordOutputRecordedDomainEvent>(Assert.Single(output.DomainEvents));
        Assert.Equal(214, e.RowCount);
        Assert.Equal(3, e.WithheldCount);
    }

    [Fact]
    public void A_refused_export_is_recorded_with_the_count_it_matched()
    {
        var output = RecordOutput.RefusedExport(Jurisdiction, Agency, 2026, 47, RecordOutputs.IncidentList, RecordOutputs.Csv,
            "all incidents", 120_000, User, At);

        Assert.Equal(RecordOutputs.Refused, output.Outcome);
        Assert.Equal(120_000, output.RowCount);
        Assert.Equal(RecordOutputs.Refused, Assert.IsType<RecordOutputRecordedDomainEvent>(Assert.Single(output.DomainEvents)).Outcome);
    }

    [Fact]
    public void A_long_filter_description_is_cut_to_the_column()
    {
        var output = RecordOutput.Export(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentList, RecordOutputs.Csv,
            new string('a', 1000), 1, 0, User, At);

        Assert.Equal(RecordOutputs.FilterDescriptionMaxLength, output.FilterDescription!.Length);
        Assert.EndsWith("…", output.FilterDescription);
    }

    [Fact]
    public void An_export_must_be_an_export_type_with_counts()
    {
        Assert.Throws<ArgumentException>(() => RecordOutput.Export(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentReport,
            RecordOutputs.Csv, "", 1, 0, User, At));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordOutput.Export(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentList,
            RecordOutputs.Csv, "", -1, 0, User, At));
    }

    [Theory]
    [InlineData(RecordOutputs.ReportResult, RecordOutputs.Pdf, "Report result")]
    [InlineData(RecordOutputs.ReportRecords, RecordOutputs.Pdf, "Report list of records")]
    [InlineData(RecordOutputs.DailyActivity, RecordOutputs.Csv, "Daily activity report")]
    public void A_reports_file_is_an_export_with_a_name_of_its_own(string outputType, string format, string label)
    {
        // Roadmap 1.21, D32: a report's result and the daily activity report are exports in 1.7's vocabulary.
        var output = RecordOutput.Export(Jurisdiction, Agency, 2026, 3, outputType, format, "Daily activity v1; 2026-03-10", 12, 1, User, At);

        Assert.Equal((RecordOutputs.Export, outputType, format, 12, 1), (output.Kind, output.OutputType, output.Format, output.RowCount, output.WithheldCount));
        Assert.Null(output.SubjectId);
        Assert.Equal(label, RecordOutputs.Label(outputType));
        Assert.Throws<ArgumentException>(() => RecordOutput.Print(Jurisdiction, Agency, 2026, 4, outputType, format, "Incident", Guid.NewGuid(), 1, [], null, User, At));
    }

    [Fact]
    public void A_return_package_is_a_print_of_the_order_and_of_no_record()
    {
        var orderId = Guid.NewGuid();
        var output = RecordOutput.Print(Jurisdiction, Agency, 2026, 4, RecordOutputs.CourtOrderReturnPackage, RecordOutputs.Pdf, "CourtOrder", orderId, 7, [], null, User, At);

        Assert.Contains(RecordOutputs.CourtOrderReturnPackage, RecordOutputs.PrintTypes);
        Assert.Equal("Court order return package", RecordOutputs.Label(output.OutputType));
        Assert.Equal((RecordOutputs.Print, "CourtOrder", (Guid?)orderId, (string?)null, (string?)null),
            (output.Kind, output.SubjectRecordType, output.SubjectId, output.Sections, output.Recipient));
    }

    [Fact]
    public void An_output_belongs_to_an_agency_and_is_numbered_from_one()
    {
        Assert.Throws<ArgumentException>(() => RecordOutput.Export(Jurisdiction, Guid.Empty, 2026, 1, RecordOutputs.IncidentList,
            RecordOutputs.Csv, "", 1, 0, User, At));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordOutput.Export(Jurisdiction, Agency, 2026, 0, RecordOutputs.IncidentList,
            RecordOutputs.Csv, "", 1, 0, User, At));
    }

    [Fact]
    public void A_downloaded_file_is_an_export_of_its_record_in_the_file_format()
    {
        // Roadmap 1.8, D23: a download is numbered and logged as an export whose subject is the record the file is on.
        var caseId = Guid.NewGuid();
        var output = RecordOutput.Download(Jurisdiction, Agency, 2026, 47, "Case", caseId, 123, "  CASE-A1, Pdf  ", User, At, prepared: true);

        Assert.Equal((RecordOutputs.Export, RecordOutputs.Attachment, RecordOutputs.File, RecordOutputs.Prepared),
            (output.Kind, output.OutputType, output.Format, output.Outcome));
        Assert.Equal(("Case", (Guid?)caseId, (long?)123), (output.SubjectRecordType, output.SubjectId, output.SubjectRecordNumber));
        Assert.Equal("CASE-A1, Pdf", output.FilterDescription);
        Assert.Equal((1, 0), (output.RowCount, output.WithheldCount));
        Assert.Null(output.Sections);
        Assert.Null(output.Recipient);
        Assert.Equal(("Attachment", "file as stored"), (RecordOutputs.Label(output.OutputType), RecordOutputs.FormatLabel(output.Format)));

        var e = Assert.IsType<RecordOutputRecordedDomainEvent>(Assert.Single(output.DomainEvents));
        Assert.Equal((RecordOutputs.Attachment, RecordOutputs.File, "Case", (Guid?)caseId, (long?)123),
            (e.OutputType, e.Format, e.SubjectRecordType, e.SubjectId, e.SubjectRecordNumber));

        output.ConfirmHandedOver();
        Assert.Equal(RecordOutputs.Completed, output.Outcome);
    }

    [Fact]
    public void A_download_names_its_record_and_file_and_the_file_format_is_its_own()
    {
        Assert.Throws<ArgumentException>(() => RecordOutput.Download(Jurisdiction, Agency, 2026, 1, "", Guid.NewGuid(), 1, "INC-A1, Image", User, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.Download(Jurisdiction, Agency, 2026, 1, "Incident", Guid.Empty, 1, "INC-A1, Image", User, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.Download(Jurisdiction, Agency, 2026, 1, "Incident", Guid.NewGuid(), 1, " ", User, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.Download(Jurisdiction, Agency, 2026, 1, "Incident", Guid.NewGuid(), 1,
            new string('a', RecordOutputs.FilterDescriptionMaxLength + 1), User, At));
        // A record number is optional: a case whose incident's number cannot be read is still logged by its id.
        Assert.Null(RecordOutput.Download(Jurisdiction, Agency, 2026, 1, "Case", Guid.NewGuid(), null, "CASE-A1, Image", User, At).SubjectRecordNumber);

        // Only a download is a file handed out as stored; a print or a list export in that format is refused.
        Assert.Throws<ArgumentException>(() => RecordOutput.Print(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentReport, RecordOutputs.File,
            "Incident", Guid.NewGuid(), 1, [], null, User, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.Export(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentList, RecordOutputs.File,
            "", 1, 0, User, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.Export(Jurisdiction, Agency, 2026, 1, RecordOutputs.Attachment, RecordOutputs.Csv,
            "", 1, 0, User, At));
    }

    [Fact]
    public void Output_numbers_read_P_year_and_six_digits()
    {
        Assert.Equal("P-2027-000001", RecordOutputs.FormatNumber(2027, 1));
        Assert.Equal("P-2026-1234567", RecordOutputs.FormatNumber(2026, 1_234_567));
    }

    private static RecordOutput Labels(IReadOnlyList<Guid> items, IReadOnlyList<(string, Guid)>? covers = null, string type = RecordOutputs.EvidenceLabels) =>
        RecordOutput.PrintOfSeveral(Jurisdiction, Agency, 2026, 46, type, RecordOutputs.Pdf, "EvidenceItem", items,
            covers ?? items.Select(i => (RecordOutputSubject.EvidenceItem, i)).ToList(), User, At);

    [Fact]
    public void A_print_of_several_records_is_one_output_that_names_each()
    {
        // Roadmap 1.11 PR 7a: a batch of labels is one print and one number.
        Guid[] items = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

        var output = Labels(items);

        Assert.Equal((RecordOutputs.Print, RecordOutputs.Completed, 3), (output.Kind, output.Outcome, output.RowCount));
        Assert.Equal(("EvidenceItem", (Guid?)null, (long?)null), (output.SubjectRecordType, output.SubjectId, output.SubjectRecordNumber));
        Assert.Equal(items, output.Subjects.Select(s => s.RecordId));
        Assert.All(output.Subjects, s => Assert.Equal((Jurisdiction, Agency, output.Id, RecordOutputSubject.EvidenceItem),
            (s.JurisdictionId, s.AgencyId, s.RecordOutputId, s.RecordType)));
        var e = Assert.IsType<RecordOutputRecordedDomainEvent>(Assert.Single(output.DomainEvents));
        Assert.Equal((output.Id, null, 3), (e.AggregateId, e.SubjectId, e.RowCount));
    }

    [Fact]
    public void A_print_of_one_of_them_names_it_as_any_print_does_and_a_receipt_names_the_events_it_covers()
    {
        var item = Guid.NewGuid();
        var handOff = Guid.NewGuid();

        var receipt = Labels([item], [(RecordOutputSubject.EvidenceCustodyEvent, handOff)], RecordOutputs.EvidenceReceipt);

        Assert.Equal(item, receipt.SubjectId);
        var covered = Assert.Single(receipt.Subjects);
        Assert.Equal((RecordOutputSubject.EvidenceCustodyEvent, handOff), (covered.RecordType, covered.RecordId));
    }

    [Fact]
    public void A_print_of_several_is_refused_for_none_too_many_one_named_twice_another_type_or_an_unknown_kind_of_record()
    {
        var item = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => Labels([]));
        Assert.Throws<ArgumentException>(() => Labels([item, item]));
        Assert.Throws<ArgumentException>(() => Labels([Guid.Empty]));
        Assert.Throws<ArgumentException>(() => Labels(Enumerable.Range(0, RecordOutputs.MaxSubjects + 1).Select(_ => Guid.NewGuid()).ToList()));
        Assert.Throws<ArgumentException>(() => Labels([item], type: RecordOutputs.IncidentReport));
        Assert.Throws<ArgumentException>(() => Labels([item], [("Incident", item)]));
    }
}

/// <summary>The agency's print logo (1.7).</summary>
public sealed class AgencyPrintLogoTests
{
    private static readonly Guid User = Guid.NewGuid();

    [Fact]
    public void Replacing_returns_the_old_key_and_raises_an_event()
    {
        var logo = AgencyPrintLogo.For(Guid.NewGuid(), Guid.NewGuid());

        Assert.Null(logo.Replace("j/2026/11/a.png", "image/png", 1000, User));
        Assert.Equal("j/2026/11/a.png", logo.Replace("j/2026/11/b.jpg", "image/jpeg", 2000, User));
        Assert.Equal("image/jpeg", logo.ContentType);
        Assert.True(logo.HasImage);
        Assert.Equal(2, logo.DomainEvents.OfType<AgencyPrintLogoChangedDomainEvent>().Count());
    }

    [Fact]
    public void Removing_clears_the_image_once()
    {
        var logo = AgencyPrintLogo.For(Guid.NewGuid(), Guid.NewGuid());
        logo.Replace("k.png", "image/png", 10, User);

        Assert.Equal("k.png", logo.Remove(User));
        Assert.False(logo.HasImage);
        Assert.Null(logo.Remove(User));
        Assert.True(Assert.IsType<AgencyPrintLogoChangedDomainEvent>(logo.DomainEvents.Last()).Removed);
    }

    [Fact]
    public void Only_a_small_png_or_jpeg_is_accepted()
    {
        var logo = AgencyPrintLogo.For(Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => logo.Replace("k.gif", "image/gif", 10, User));
        Assert.Throws<ArgumentOutOfRangeException>(() => logo.Replace("k.png", "image/png", AgencyPrintLogo.MaxBytes + 1, User));
    }
}

/// <summary>The sections an agency ticks by default for each report (1.7).</summary>
public sealed class PrintSectionsTests
{
    [Fact]
    public void Codes_parse_without_regard_to_case_in_report_order_without_repeats()
    {
        Assert.True(PrintSections.TryParse(" Narratives, persons ,PERSONS", PrintSections.Incident, out var codes, out _));
        Assert.Equal([PrintSections.Persons, PrintSections.Narratives], codes);
    }

    [Fact]
    public void None_ticks_nothing()
    {
        Assert.True(PrintSections.TryParse("none", PrintSections.Arrest, out var codes, out _));
        Assert.Empty(codes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("persons,photo")]
    [InlineData("front")]
    [InlineData(" , ")]
    public void Unknown_or_blank_lists_are_refused(string value)
    {
        Assert.False(PrintSections.TryParse(value, PrintSections.Incident, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Unset_or_invalid_settings_leave_no_section_out()
    {
        Assert.Equal(PrintSections.CaseReport, PrintSections.PrintedByDefault(null, PrintSections.CaseReport));
        Assert.Equal(PrintSections.CaseReport, PrintSections.PrintedByDefault("bogus", PrintSections.CaseReport));
        Assert.Equal(PrintSections.CaseReport, PrintSections.PrintedByDefault("none", PrintSections.CaseReport));
    }

    [Fact]
    public void The_setting_lists_the_sections_left_out_and_every_other_section_prints_in_report_order()
    {
        Assert.Equal([PrintSections.Screening, PrintSections.Activities, PrintSections.Filings, PrintSections.Attachments],
            PrintSections.PrintedByDefault("tasks", PrintSections.CaseReport));
        Assert.Equal([PrintSections.Persons, PrintSections.Offenses, PrintSections.FamilyViolence, PrintSections.Property, PrintSections.Attachments, PrintSections.Links],
            PrintSections.PrintedByDefault(" Case, NARRATIVES ", PrintSections.Incident));
        Assert.Empty(PrintSections.PrintedByDefault(string.Join(",", PrintSections.Arrest), PrintSections.Arrest));
    }

    [Fact]
    public void A_section_the_setting_does_not_name_prints_so_a_section_added_later_reaches_every_agency()
    {
        // A list saved before Property existed (#424) does not name it, so Property prints.
        Assert.Contains(PrintSections.Property, PrintSections.PrintedByDefault("narratives,links", PrintSections.Incident));
        // Nor before Attachments (roadmap 1.8 PR 7a), on any of the three reports.
        Assert.Contains(PrintSections.Attachments, PrintSections.PrintedByDefault("narratives,links", PrintSections.Incident));
        Assert.Contains(PrintSections.Attachments, PrintSections.PrintedByDefault("photo,charges,incidents,narratives", PrintSections.Arrest));
        Assert.Contains(PrintSections.Attachments, PrintSections.PrintedByDefault("screening,activities,tasks,filings", PrintSections.CaseReport));
    }

    [Fact]
    public void The_attachments_index_is_a_section_of_the_incident_arrest_and_case_reports_after_their_narratives_or_filings()
    {
        // Roadmap 1.8, D25: an agency may leave it out (its *PrintSectionsOff setting), so it is a code in each list.
        Assert.Equal(PrintSections.Narratives, PrintSections.Incident[PrintSections.Incident.ToList().IndexOf(PrintSections.Attachments) - 1]);
        Assert.Equal(PrintSections.Attachments, PrintSections.Arrest[^1]);
        Assert.Equal(PrintSections.Attachments, PrintSections.CaseReport[^1]);
        Assert.Equal("Attachments", PrintSections.Label(PrintSections.Attachments));
        Assert.True(PrintSections.TryParse("ATTACHMENTS", PrintSections.CaseReport, out var codes, out _));
        Assert.Equal([PrintSections.Attachments], codes);
    }
}
