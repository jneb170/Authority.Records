using System.Text;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Printing;
using UglyToad.PdfPig;

namespace Modules.Records.UI.Tests.Printing;

/// <summary>
/// A real PDF of a release copy (roadmap 1.19, D18): a redaction removes the text. The withheld values never reach
/// the renderer, so neither the page text nor the document's metadata nor its raw bytes hold them, and no box,
/// annotation or hidden layer covers them.
/// </summary>
public sealed class ReleaseCopyPdfRendererTests
{
    private static readonly StateProfile Texas = StateProfile.Texas;
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 26, 16, 0, 0, DateTimeKind.Utc);

    public ReleaseCopyPdfRendererTests() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

    private const string Description = "Rhea Complainanta reported that Juniper Littlewren was at 4418 Larkspur Ln.";

    private static (ReleaseBuild Build, ReleaseCopy Copy) Decided()
    {
        var request = ReleaseRequest.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 12,
            new ReleaseRequester("A. Requester", null, null, ReleaseRequests.PublicRequester),
            new ReleaseReceipt(Now, new DateOnly(2026, 11, 9), ReleaseRequests.Email, null), "The report", [], null,
            new ReleaseDeadlinePolicy(Texas, new PublicRecordsCalendar(Texas), 10, ReleaseRequests.BusinessDays), new DateOnly(2026, 11, 26), Clerk, Now);
        var child = Description.IndexOf("Juniper Littlewren", StringComparison.Ordinal);
        var street = Description.IndexOf("4418 Larkspur Ln", StringComparison.Ordinal);
        ReleaseElement[] elements =
        [
            new("incident.number", IncidentReleaseBuilder.OffenseReport, "Incident number", "26-000123", false, true, false, ReleaseProtection.None, null, null, []),
            new("incident.description", IncidentReleaseBuilder.OffenseReport, "Description", Description, true, true, true, ReleaseProtection.None, null, null,
                [new(child, "Juniper Littlewren".Length, ReleaseReasons.TexasProtected, null, Mandatory: true)]),
            new("person.1.role", IncidentReleaseBuilder.Persons, "Person 1", "Victim", false, true, false, ReleaseProtection.None, null, null, []),
            new("person.1.name", IncidentReleaseBuilder.Persons, "Person 1, name", null, false, true, false, ReleaseProtection.Withheld, null,
                "A child at the time: identifying details are withheld.", []),
        ];
        var build = new ReleaseBuild(Guid.NewGuid(), 10023, "26-000123", elements, null, [], false, true, false);
        var facts = build.FactsFor(ReleaseCopies.Report);
        var copy = ReleaseCopy.Create(request, 1, ReleaseCopies.Report, build.IncidentId, build.RecordNumber, [], facts, Texas, Clerk, Now);
        copy.Decide(
        [
            new ReleaseDecisionInput("incident.number", ReleaseCopies.Included, null, null, false, null),
            new ReleaseDecisionInput("person.1.role", ReleaseCopies.Included, null, null, false, null),
            // The clerk withholds the street under 552.108(a)(1) as a span of the reviewed description.
            new ReleaseDecisionInput("incident.description", ReleaseCopies.Included, null, null, true,
                [new ReleaseClerkSpan(street, "4418 Larkspur Ln".Length, ReleaseReasons.TexasLawEnforcementInterference)]),
        ], [], facts, Texas, Clerk, Now);
        return (build, copy);
    }

    private static ReportHeader Header() =>
        new("Demo Police Department", null, "Public release copy.", "P-2026-000099", "Demo Police Department", "11/26/2026 10:00 CST",
            "Records request R-2026-000012", false);

    [Fact]
    public void The_withheld_text_is_not_in_the_pdf_its_metadata_or_its_bytes_and_nothing_covers_text()
    {
        var (build, copy) = Decided();
        var composed = ReleaseCopyReport.Compose(build, copy, Texas, "Some information was withheld under Gov't Code 552.130.", Header(), NondisclosureReleaseCitations.Shared);

        var pdf = new ReleaseCopyPdfRenderer().Render(composed.Report);

        using var document = PdfDocument.Open(pdf);
        var text = string.Join("\n", document.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
        Assert.Contains("26-000123", text);
        Assert.Contains("Complainanta", text);
        Assert.Contains("[Withheld: Gov't Code 552.101]", text);
        Assert.Contains("[Withheld: Gov't Code 552.108(a)(1)]", text);
        Assert.Contains("Information confidential by law was withheld (Gov't Code 552.101).", text);
        foreach (var never in new[] { "Juniper", "Littlewren", "Larkspur", "4418", "Person 1, name", "Internal copy" })
            Assert.DoesNotContain(never, text);

        var info = document.Information;
        Assert.Equal("Demo Police Department", info.Author);
        Assert.Equal("Public release copy: Incident 26-000123", info.Title);
        Assert.Equal("Public release copy, output P-2026-000099", info.Subject);
        Assert.True(string.IsNullOrEmpty(info.Keywords));

        Assert.All(document.GetPages(), page => Assert.Empty(page.ExperimentalAccess.GetAnnotations()));
        var raw = Encoding.Latin1.GetString(pdf);
        foreach (var never in new[] { "Littlewren", "Larkspur" })
            Assert.DoesNotContain(never, raw);
    }
}
