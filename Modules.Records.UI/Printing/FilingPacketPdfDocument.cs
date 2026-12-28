using System.Runtime.CompilerServices;
using Modules.Records.Application.Cases.Filing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws a <see cref="FilingPacket"/> as the PDF bundle a prosecutor's office receives: a cover sheet
/// (case, defendant, custody, charges, offense, officers, handling notices), a table of contents, the
/// people on the report, the report and supplements in date order, the narratives of its arrests and citations, the list of the files, the activity log, the packet
/// checklist and the signed disclosure statement. Pure layout: the packet holds every word, already
/// formatted, so a stored packet always prints the same.
/// </summary>
public sealed class FilingPacketPdfDocument : IDocument
{
    // Arimo is embedded in this assembly and registered by the citation document's static
    // constructor; running it here means the packet never depends on a system font.
    private const string FontFamily = "Arimo";

    static FilingPacketPdfDocument() => RuntimeHelpers.RunClassConstructor(typeof(CitationTexasPdfDocument).TypeHandle);

    private const float BodySize = 9.5f;
    private const float SmallSize = 8f;
    private const string Rule = "#9CA3AF";
    private const string Muted = "#4B5563";
    private const string Shade = "#F3F4F6";

    private readonly FilingPacket _p;

    public FilingPacketPdfDocument(FilingPacket packet) => _p = packet;

    /// <summary>
    /// The file name a packet is handed out under, by the classic page and the API alike: the case number, the filing,
    /// and the disclosure or "draft-preview".
    /// </summary>
    public static string FileNameOf(FilingPacket packet) => $"{packet.FileNameStem()}.pdf";

    public DocumentMetadata GetMetadata() => new()
    {
        Title = $"{_p.CaseNumber} {_p.Title}",
        Author = _p.AgencyName,
        Subject = "Prosecutor filing packet",
    };

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.Letter);
            page.Margin(0.6f, Unit.Inch);
            page.DefaultTextStyle(t => t.FontSize(BodySize).FontFamily(FontFamily).FontColor(Colors.Black));

            page.Header().Element(Header);
            page.Content().PaddingTop(8).Element(Content);
            page.Footer().Element(Footer);

            if (_p.IsPreview)
            {
                page.Foreground().AlignCenter().AlignMiddle().Rotate(-30)
                    .Text("DRAFT PREVIEW – NOT SENT").FontSize(48).Bold().FontColor("#D1D5DB");
            }
        });
    }

    private void Header(IContainer c) => c.BorderBottom(1).BorderColor(Rule).PaddingBottom(4).Row(row =>
    {
        row.RelativeItem().Column(col =>
        {
            col.Item().Text(_p.AgencyName).Bold().FontSize(11);
            col.Item().Text($"Prosecutor filing packet · Case {_p.CaseNumber}").FontSize(SmallSize).FontColor(Muted);
        });
        row.ConstantItem(200).AlignRight().Column(col =>
        {
            col.Item().AlignRight().Text(_p.Title).Bold();
            col.Item().AlignRight().Text(_p.IsPreview ? $"Preview generated {_p.GeneratedAt}" : $"Sent {(_p.Statement?.CertifiedAt ?? _p.FiledAt)}")
                .FontSize(SmallSize).FontColor(Muted);
        });
    });

    private void Footer(IContainer c) => c.BorderTop(1).BorderColor(Rule).PaddingTop(4).Row(row =>
    {
        row.RelativeItem().Text("Contains criminal justice information. Victim and juvenile information is not for release.")
            .FontSize(7).FontColor(Muted);
        row.ConstantItem(90).AlignRight().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(SmallSize).FontColor(Muted));
            t.Span("Page ");
            t.CurrentPageNumber();
            t.Span(" of ");
            t.TotalPages();
        });
    });

    private void Content(IContainer c) => c.Column(col =>
    {
        col.Spacing(10);
        col.Item().Element(Cover);
        col.Item().Element(Contents);
        col.Item().Element(People);
        col.Item().Element(Narratives);
        if (_p.Attachments is { } files)
            col.Item().Element(x => Attachments(x, files));
        col.Item().Element(Activities);
        col.Item().Element(Checklist);
        col.Item().Element(Statement);
    });

    // ---- Cover sheet ----

    private void Cover(IContainer c) => c.Column(col =>
    {
        col.Spacing(8);
        col.Item().Text(_p.IsSupplemental ? "Supplemental disclosure" : "Case filing cover sheet").FontSize(15).Bold();

        if (_p.Notices.Count > 0)
        {
            col.Item().Border(1).BorderColor("#B45309").Background("#FFFBEB").Padding(6).Column(n =>
            {
                n.Item().Text("Handling").Bold().FontColor("#92400E");
                foreach (var notice in _p.Notices)
                    n.Item().Text($"• {notice}").FontSize(SmallSize);
            });
        }

        col.Item().Element(x => Fields(x,
        [
            ("Case number", _p.CaseNumber),
            ("RMS incident", $"#{_p.IncidentRecordNumber}"),
            ("Filing", _p.RefilesFilingNumber is { } r ? $"{_p.FilingNumber} (refiles filing {r})" : _p.FilingNumber.ToString()),
            ("Disclosure", _p.DisclosureNumber is { } d ? (_p.IsSupplemental ? $"{d} (supplemental)" : d.ToString()) : "Not sent"),
            ("Receiving office", _p.ProsecutorOffice),
            ("Prosecutor's case no.", _p.ProsecutorCaseNumber ?? "—"),
            ("Filed", _p.FiledAt is null ? "—" : $"{_p.FiledAt} by {_p.FiledBy} ({_p.FilingMethod})"),
            ("Times shown in", _p.TimeZoneName),
        ]));

        col.Item().Element(x => Section(x, "Defendant"));
        col.Item().Element(x => PersonBlock(x, _p.Defendant));
        col.Item().Element(x => Fields(x,
        [
            ("Custody at filing", _p.CustodyStatus),
            ("Arrest", _p.Arrest is null ? "No arrest on this filing" : $"{_p.Arrest.ArrestNumber}, {_p.Arrest.ArrestedAt}"),
            ("Arrest location", _p.Arrest?.Location ?? "—"),
            ("Arresting officer", _p.Arrest?.ArrestingOfficer ?? "—"),
            // Post-MVP item 5: a packet stored before the numbers existed has none, and its PDF reads as it did.
            .. (_p.Arrest?.Numbers ?? []).Select(n => (n.Label, n.Value)),
        ]));

        col.Item().Element(x => Section(x, "Charges"));
        // The DPS offense code is Texas's; packets from agencies whose charges carry none leave the column out.
        var showDpsCode = _p.Charges.Any(c => c.DpsOffenseCode is not null);
        col.Item().Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(22);
                cd.RelativeColumn(4);
                cd.RelativeColumn(2);
                cd.RelativeColumn(2);
                if (showDpsCode)
                    cd.RelativeColumn(1.4f);
                cd.ConstantColumn(40);
            });
            if (showDpsCode)
                HeaderRow(t, "#", "Offense", "Statute", "Level", "DPS code", "Counts");
            else
                HeaderRow(t, "#", "Offense", "Statute", "Level", "Counts");
            foreach (var charge in _p.Charges)
            {
                var label = charge.Stage == "As accepted" ? $"{charge.Offense} (as accepted)" : charge.Offense;
                if (charge.ArrestLines is { } lines)
                    label += "\n" + string.Join("\n", lines);
                if (showDpsCode)
                    Cells(t, charge.Sequence.ToString(), label, charge.Statute ?? "—", charge.Level ?? "—", charge.DpsOffenseCode ?? "—", charge.Counts.ToString());
                else
                    Cells(t, charge.Sequence.ToString(), label, charge.Statute ?? "—", charge.Level ?? "—", charge.Counts.ToString());
            }
        });

        // The owner's ruling of 26 December 2026: whose each arrest and citation of the report is that goes with the filing. None in a packet stored before.
        if (_p.OtherRecords is { Count: > 0 } records)
            col.Item().Element(x => OtherRecords(x, records));

        col.Item().Element(x => Section(x, "Offense"));
        col.Item().Element(x => Fields(x,
        [
            ("Occurred", _p.Offense.OccurredOn is null ? "—"
                : _p.Offense.OccurredTo is { } to ? $"{_p.Offense.OccurredOn} to {to}" : _p.Offense.OccurredOn),
            // Post-MVP item 2. A packet stored before the field existed has none, and its PDF reads as it did.
            .. _p.Offense.ReportedOn is { } reported ? [("Reported on", reported)] : Array.Empty<(string, string)>(),
            ("Location", _p.Offense.Location ?? "—"),
            ("Summary", _p.Offense.Summary),
        ]));

        col.Item().Element(x => Section(x, "Officers"));
        col.Item().Element(x => Fields(x, _p.Officers.Select(o => (o.Role, o.Name)).ToArray()));
    });

    private void OtherRecords(IContainer c, IReadOnlyList<FilingPacketRecord> records) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, _p.Arrest is null ? "Arrests and citations on the report" : "Other arrests and citations on the report"));
        // A table for each record, under one header: the cells of a table's row break over two pages each on its own.
        col.Item().Decoration(d =>
        {
            d.Before().Table(t =>
            {
                Columns(t);
                foreach (var header in new[] { "Record", "Person", "Date", "Place", "Officer", "Charges" })
                    HeaderCell(t.Cell(), header);
            });
            d.Content().Column(rows =>
            {
                foreach (var record in records)
                    rows.Item().EnsureSpace(RecordHeight).Table(t =>
                    {
                        Columns(t);
                        Cells(t,
                            FilingRecordKinds.Title(record.Kind, record.Number) + (record.Note is { } note ? $"\n{note}" : ""), record.Person, record.Date, record.Place ?? "—",
                            record.Officer ?? "—", record.Charges.Count == 0 ? "—" : string.Join("\n", record.Charges));
                    });
            });
        });

        static void Columns(TableDescriptor t) => t.ColumnsDefinition(cd =>
        {
            cd.RelativeColumn(1.5f);
            cd.RelativeColumn(1.7f);
            cd.RelativeColumn(1.5f);
            cd.RelativeColumn(2);
            cd.RelativeColumn(1.7f);
            cd.RelativeColumn(2.6f);
        });
    });

    /// <summary>One that is lower than this is never split over two pages. One with a long list of charges can be.</summary>
    private const float RecordHeight = 120;

    // A packet stored before files were part of one (roadmap 1.8, D26) has no such section, and its PDF reads as it did.
    private int AfterFiles => _p.Attachments is null ? 3 : 4;

    // A packet with none, one stored before arrests' narratives were sent among them (the owner's ruling of 26 December 2026), reads as it did.
    private string NarrativesTitle =>
        (_p.Narratives.Any(n => n.Record?.Kind == FilingRecordKinds.Arrest), _p.Narratives.Any(n => n.Record?.Kind == FilingRecordKinds.Citation)) switch
        {
            (true, true) => "2. Report, supplements, arrest and citation narratives",
            (true, false) => "2. Report, supplements and arrest narratives",
            (false, true) => "2. Report, supplements and citation narratives",
            _ => "2. Report and supplements",
        };

    private void Contents(IContainer c) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, "Contents"));
        col.Item().Text($"1. People on the report ({_p.Persons.Count})");
        col.Item().Text($"{NarrativesTitle} ({_p.Narratives.Count})");
        if (_p.Attachments is { } files)
            col.Item().Text($"3. Files ({files.Count(f => f.IsSent)} in this disclosure, {files.Count} {(files.Any(f => f.Record is not null) ? "in all" : "on the case")})");
        col.Item().Text($"{AfterFiles}. Activity log ({_p.Activities.Count})");
        col.Item().Text($"{AfterFiles + 1}. Packet checklist ({_p.Checklist.Count})");
        col.Item().Text($"{AfterFiles + 2}. Disclosure statement");
        col.Item().PaddingTop(2).Text(_p.Attachments is null
                ? "Media and physical evidence are held outside this packet; the checklist says what is attached separately or to follow."
                : "Files are listed here and go along separately. Physical evidence, and media not kept on the case, are held outside this packet; the checklist says what is attached separately or to follow.")
            .FontSize(SmallSize).FontColor(Muted);
    });

    private void People(IContainer c) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, "1. People on the report"));
        if (_p.Persons.Count == 0)
        {
            col.Item().Text("No people are listed on the report.").FontColor(Muted);
            return;
        }

        col.Spacing(6);
        foreach (var person in _p.Persons)
            col.Item().Element(x => PersonBlock(x, person));
    });

    private void Narratives(IContainer c) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, NarrativesTitle));
        if (_p.Narratives.Count == 0)
            col.Item().Text(_p.IsSupplemental ? "No new or changed narratives in this disclosure." : "None.").FontColor(Muted);

        FilingPacketRecordRef? record = null;
        foreach (var n in _p.Narratives)
        {
            // An arrest's or a citation's narratives stand together, after the report's.
            var isFirstOfRecord = n.Record is not null && n.Record != record;
            record = n.Record;
            col.Item().PaddingTop(6).Column(item =>
            {
                if (isFirstOfRecord)
                    item.Item().PaddingTop(4).PaddingBottom(4).Text(FilingRecordKinds.Title(n.Record!.Kind, n.Record.Number)).Bold().FontSize(11).FontColor(Muted);
                // Its kind first, where it has one (post-MVP item 12); a packet stored before kinds reads as it did.
                item.Item().Text($"{(n.Kind is null ? "" : $"{n.Kind}: ")}{n.Title} (narrative #{n.RecordNumber})").Bold().FontSize(11);
                var meta = $"Written {n.WrittenAt} by {n.Author}" + (n.LastChangedAt is { } changed ? $"; last changed {changed}" : "");
                item.Item().Text(meta).FontSize(SmallSize).FontColor(Muted);
                if (n.ChangeNote is not null)
                    item.Item().Text(n.ChangeNote).FontSize(SmallSize).Bold().FontColor("#92400E");
                item.Item().PaddingTop(3).Text(n.Content).LineHeight(1.3f);
            });
        }
    });

    private void Attachments(IContainer c, IReadOnlyList<FilingPacketAttachment> files) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, "3. Files"));
        if (files.Count == 0)
        {
            col.Item().Text("No files on the report or the case.").FontColor(Muted);
            return;
        }

        var hasRecords = files.Any(f => f.Record is not null);
        var hasPhotos = files.Any(f => f.IsPhoto);
        // "AR-2026-000123-PHOTO-3F9A21.jpg", "AR-2026-000123-ARR-A12.docx", or "CASE-A123.docx"
        var nameWidth = hasPhotos ? 150 : hasRecords ? 126 : 66;
        col.Item().Text($"Files on the report (INC){(hasRecords ? ", on the case (CASE) and, each with the record's number, on the report's arrests (ARR, and PHOTO for a booking photo), citations (CIT) and property (PROP)" : " and on the case (CASE)")}, "
                        + "listed and not printed. The files of this disclosure go along under the names given. "
                        + $"Each SHA-256 was taken when its file was added{(hasPhotos ? ", a booking photo's when this packet was made" : "")}: a copy whose SHA-256 matches is that file, unaltered.")
            .FontSize(SmallSize).FontColor(Muted);
        if (_p.IsSupplemental && files.All(f => !f.IsSent))
            col.Item().Text("No new or changed files in this disclosure.").FontColor(Muted);

        col.Item().PaddingTop(3).Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(nameWidth);
                cd.RelativeColumn(1.5f);
                cd.RelativeColumn(3);
                cd.RelativeColumn(1.3f);
                cd.RelativeColumn(1.7f);
                cd.RelativeColumn(1.5f);
            });
            HeaderRow(t, "File", "Type", "Title", "Kind and size", "Added", "Status");
            foreach (var file in files)
            {
                Cells(t,
                    file.FileName ?? file.Reference,
                    file.Type,
                    file.Title,
                    file.Size is { } size ? $"{file.Kind}, {size}" : "—",
                    file.AddedBy is { } by ? $"{file.AddedAt}, {by}" : file.AddedAt);
                var status = Cell(t).Text(file.Status).FontSize(SmallSize);
                if (file.IsSent)
                    status.Bold();
                else
                    status.FontColor(Muted);
            }
        });

        // A hash is 64 characters: a table of its own keeps each on one line.
        if (files.All(f => f.Sha256 is null))
            return;
        col.Item().PaddingTop(6).Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(nameWidth);
                cd.RelativeColumn();
            });
            HeaderRow(t, "File", "SHA-256");
            foreach (var file in files.Where(f => f.Sha256 is not null))
                Cells(t, file.FileName ?? file.Reference, file.Sha256!);
        });
    });

    private void Activities(IContainer c) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, $"{AfterFiles}. Activity log"));
        col.Item().Text("Every entry on the case, oldest first. Struck entries are included and marked.").FontSize(SmallSize).FontColor(Muted);
        if (_p.Activities.Count == 0)
        {
            col.Item().Text(_p.IsSupplemental ? "No new or changed entries in this disclosure." : "No entries.").FontColor(Muted);
            return;
        }

        col.Item().Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(118); // "07/15/2026 12:00 CDT", or "11/20/2026 10:07 PM CST", on one line (#134)
                cd.RelativeColumn(1.4f);
                cd.RelativeColumn(1.4f);
                cd.RelativeColumn(4);
            });
            HeaderRow(t, "When", "Type", "By", "Summary");
            foreach (var a in _p.Activities)
            {
                Cell(t).Text(a.PerformedAt).FontSize(SmallSize);
                Cell(t).Text(a.Type).FontSize(SmallSize);
                Cell(t).Text(a.PerformedBy).FontSize(SmallSize);
                Cell(t).Column(s =>
                {
                    var text = s.Item().Text(a.Summary).FontSize(SmallSize);
                    if (a.Struck is not null)
                        text.Strikethrough();
                    if (a.Struck is not null)
                        s.Item().Text(a.Struck).FontSize(7).Italic().FontColor(Muted);
                    if (a.ChangeNote is not null)
                        s.Item().Text(a.ChangeNote).FontSize(7).Bold().FontColor("#92400E");
                });
            }
        });
    });

    private void Checklist(IContainer c) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, $"{AfterFiles + 1}. Packet checklist"));
        if (_p.Checklist.Count == 0)
        {
            col.Item().Text("The agency has no packet checklist.").FontColor(Muted);
            return;
        }

        col.Item().Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.RelativeColumn(4);
                cd.RelativeColumn(1.6f);
                cd.RelativeColumn(3);
            });
            HeaderRow(t, "Item", "Answer", "Note");
            foreach (var item in _p.Checklist)
                Cells(t, item.Item, item.Answer, item.Note ?? "");
        });
    });

    private void Statement(IContainer c) => c.Column(col =>
    {
        col.Item().Element(x => Section(x, $"{AfterFiles + 2}. Disclosure statement"));
        if (_p.Statement is null)
        {
            col.Item().Text("Not certified: this is a preview of a draft filing and has not been sent.").FontColor(Muted);
            return;
        }

        col.Item().Text(_p.Statement.Text).LineHeight(1.3f);
        if (!string.IsNullOrWhiteSpace(_p.Statement.Authority))
            col.Item().PaddingTop(4).Text(_p.Statement.Authority).FontSize(SmallSize).FontColor(Muted);
        col.Item().PaddingTop(18).Row(row =>
        {
            row.RelativeItem().Column(s =>
            {
                s.Item().BorderBottom(1).BorderColor(Colors.Black).Height(16);
                s.Item().Text($"{_p.Statement.CertifiedBy} (certified in the RMS {_p.Statement.CertifiedAt})").FontSize(SmallSize);
            });
            row.ConstantItem(30);
            row.ConstantItem(140).Column(s =>
            {
                s.Item().BorderBottom(1).BorderColor(Colors.Black).Height(16);
                s.Item().Text("Date").FontSize(SmallSize);
            });
        });
    });

    // ---- Building blocks ----

    private static void Section(IContainer c, string title)
        => c.PaddingTop(6).BorderBottom(1).BorderColor(Rule).PaddingBottom(2).Text(title).Bold().FontSize(11.5f);

    private static void Fields(IContainer c, (string Label, string Value)[] fields) => c.Table(t =>
    {
        t.ColumnsDefinition(cd =>
        {
            cd.ConstantColumn(115);
            cd.RelativeColumn();
        });
        foreach (var (label, value) in fields)
        {
            t.Cell().PaddingVertical(1.5f).Text(label).FontSize(SmallSize).FontColor(Muted);
            t.Cell().PaddingVertical(1.5f).Text(value);
        }
    });

    private static void PersonBlock(IContainer c, FilingPacketPerson person) => c.Border(1).BorderColor("#E5E7EB").Padding(5).Column(col =>
    {
        col.Item().Row(row =>
        {
            row.RelativeItem().Text(t =>
            {
                t.Span(person.Name).Bold();
                t.Span($"  ·  {person.Role}").FontColor(Muted);
            });
            if (person.IsProtected)
                row.AutoItem().PaddingLeft(4).Text("PROTECTED").FontSize(7).Bold().FontColor("#B91C1C");
            if (person.IsJuvenile)
                row.AutoItem().PaddingLeft(4).Text("JUVENILE").FontSize(7).Bold().FontColor("#B91C1C");
        });

        var details = new[]
        {
            person.DateOfBirth is null ? null : $"DOB {person.DateOfBirth}",
            person.Sex, person.Race, person.Height, person.Weight,
            person.DriversLicense is null ? null : $"DL {person.DriversLicense}",
            person.Identifiers,
        }.Where(x => !string.IsNullOrWhiteSpace(x));
        col.Item().Text(string.Join("  ·  ", details)).FontSize(SmallSize);

        var contact = string.Join("  ·  ", new[] { person.Address, person.Phone }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (contact.Length > 0)
            col.Item().Text(contact).FontSize(SmallSize).FontColor(Muted);
    });

    private static void HeaderRow(TableDescriptor t, params string[] headers)
    {
        t.Header(h =>
        {
            foreach (var header in headers)
                HeaderCell(h.Cell(), header);
        });
    }

    private static void HeaderCell(IContainer cell, string header) =>
        cell.Background(Shade).BorderBottom(1).BorderColor(Rule).Padding(3).Text(header).Bold().FontSize(SmallSize);

    private static IContainer Cell(TableDescriptor t) => t.Cell().BorderBottom(0.5f).BorderColor("#E5E7EB").Padding(3);

    private static void Cells(TableDescriptor t, params string[] values)
    {
        foreach (var value in values)
            Cell(t).Text(value).FontSize(SmallSize);
    }
}
