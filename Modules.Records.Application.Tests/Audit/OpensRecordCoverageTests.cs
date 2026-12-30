using System.Reflection;
using MediatR;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Tests.Authorization;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Roadmap 1.3, D22 and D28: an open of a restricted record writes a row of its own, and so does a refused attempt at
/// one, for the views that open a record whole (marked <see cref="AuditedAttribute.OpensRecord"/>) and every print and
/// export. What these tests check: a view whose answer is an <c>IncidentDto</c>, <c>ArrestDto</c>, <c>CitationDto</c> or
/// <c>CaseDetailDto</c> is marked; and every print and export can name the restrictable records it opens (by its subject,
/// by what it says it is about, or by what its answer holds), or is listed as opening none. A view that shows a record
/// under another type (the release workbench) is marked by hand; a list of a record's parts (its arrests, its review
/// history) is a part, not an open (D28).
/// </summary>
public sealed class OpensRecordCoverageTests
{
    /// <summary>The answers that are a restrictable record whole: an incident, an arrest, a citation, a field contact, a case.</summary>
    private static readonly IReadOnlySet<string> WholeRecords = new HashSet<string>(StringComparer.Ordinal)
    {
        "IncidentDto", "ArrestDto", "CitationDto", "FieldContactDto", "CaseDetailDto",
    };

    private static Type? ResponseType(Type request) => request.GetInterfaces()
        .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))
        ?.GetGenericArguments()[0];

    [Fact]
    public void Every_view_that_answers_with_a_whole_record_is_marked_as_opening_it()
    {
        var views = CommandAuthorizationCoverageTests.RequestTypes()
            .Where(t => t.GetCustomAttribute<AuditedAttribute>(inherit: false)?.Kind == AuditKind.View)
            .Where(t => ResponseType(t) is { } response && WholeRecords.Contains(response.Name))
            .ToList();

        // The opens by id and by number of each type, and the case's two: the discovery found them.
        Assert.True(views.Count >= 10, $"Found only {views.Count} views of a whole record.");
        var unmarked = views.Where(t => !AuditRequestRule.For(t).OpensRecord).Select(t => t.Name).ToList();
        Assert.True(unmarked.Count == 0,
            "A view answering with a whole incident, arrest, citation, field contact or case opens it: mark it "
            + "[Audited(AuditKind.View, ..., OpensRecord = true)] so an open of a restricted one is recorded (1.3, D22): "
            + string.Join(", ", unmarked));
    }

    /// <summary>
    /// The scope, stated: D28 audits the opens of the main record only. The views below list a part of a record and are not
    /// opens; each must stay unmarked. The test below also fails for any marked view that is neither a whole-record answer nor
    /// hand-marked, so a review view or part list marked as an open is a decision, not an accident.
    /// </summary>
    private static readonly string[] PartsAndReviewViewsNotOpens =
    [
        "GetChargesByIncidentQuery", "GetNarrativesByOwnerQuery",
    ];

    [Fact]
    public void The_scope_is_the_main_record_only_so_a_view_answering_with_a_part_is_not_marked_as_an_open()
    {
        var all = CommandAuthorizationCoverageTests.RequestTypes().ToList();
        foreach (var name in PartsAndReviewViewsNotOpens)
            Assert.False(AuditRequestRule.For(Assert.Single(all, t => t.Name == name)).OpensRecord, name);

        // Every marked view answers with a whole record, is a print or export, or is one of the hand-marked views.
        // The release workbench (1.19), a file's content view (roadmap 1.8, D24: the record's content leaving the screen), and a name
        // record, which carries no restriction but the mark of one held for a court order (roadmap 1.20, D29). What a message to another
        // system said (roadmap 1G.0, PR 12b) is the record as it left.
        var handMarked = new HashSet<string>(StringComparer.Ordinal)
            { "GetReleaseCopyQuery", "GetAttachmentContentQuery", "GetNameByIdQuery", "GetNameByRecordNumberQuery", "GetInterfaceSentContentQuery" };
        var marked = all.Where(t => t.GetCustomAttribute<AuditedAttribute>(inherit: false)?.Kind == AuditKind.View)
            .Where(t => AuditRequestRule.For(t).OpensRecord)
            .Where(t => !(ResponseType(t) is { } r && WholeRecords.Contains(r.Name)) && !handMarked.Contains(t.Name))
            .Select(t => t.Name)
            .ToList();
        Assert.True(marked.Count == 0,
            "Only a view of a whole incident, arrest, citation, field contact or case (or a hand-marked one) opens a record (D28); review views "
            + "and part lists are not opens: " + string.Join(", ", marked));
    }

    [Theory]
    [InlineData("GetIncidentByIdQuery")]
    [InlineData("GetIncidentByRecordNumberQuery")]
    [InlineData("GetArrestByIdQuery")]
    [InlineData("GetArrestByRecordNumberQuery")]
    [InlineData("GetCitationByIdQuery")]
    [InlineData("GetCitationByRecordNumberQuery")]
    [InlineData("GetCaseByIdQuery")]
    [InlineData("GetCaseByIncidentQuery")]
    [InlineData("GetReleaseCopyQuery")]
    [InlineData("GetAttachmentContentQuery")]
    [InlineData("DownloadAttachmentCommand")]
    [InlineData("GetInterfaceSentContentQuery")]
    [InlineData("GetNameByIdQuery")]
    [InlineData("GetNameByRecordNumberQuery")]
    [InlineData("PrintNameReportCommand")]
    public void The_opens_of_each_record_are_marked(string requestName)
    {
        var request = Assert.Single(CommandAuthorizationCoverageTests.RequestTypes(), t => t.Name == requestName);
        Assert.True(AuditRequestRule.For(request).OpensRecord);
    }

    [Fact]
    public void A_part_of_a_record_is_not_an_open_and_every_print_and_export_is()
    {
        Assert.False(AuditRequestRule.For(typeof(Modules.Records.Application.Charges.Queries.GetChargesByIncident.GetChargesByIncidentQuery)).OpensRecord);
        // A file's list and details are parts of the record (D24, 1.3's D28); its content and download open it.
        Assert.False(AuditRequestRule.For(typeof(Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner.GetAttachmentsByOwnerQuery)).OpensRecord);
        Assert.False(AuditRequestRule.For(typeof(Modules.Records.Application.Attachments.Queries.GetAttachment.GetAttachmentQuery)).OpensRecord);
        Assert.False(AuditRequestRule.For(typeof(Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner.GetNarrativesByOwnerQuery)).OpensRecord);
        foreach (var request in CommandAuthorizationCoverageTests.RequestTypes()
                     .Where(t => t.GetCustomAttribute<AuditedAttribute>(inherit: false)?.Kind is AuditKind.Print or AuditKind.Export))
            Assert.True(AuditRequestRule.For(request).OpensRecord, request.Name);
    }

    /// <summary>
    /// Prints and exports that open no incident, arrest, citation or case as a whole, or record those opens themselves, and
    /// why. Each other print or export must name what it opens, so the restricted ones among them get their row.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> OpenNoRestrictableRecord = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ExportNameListCommand"] = "the name index, a shared index (D29); no incident, arrest, citation or case",
        ["ExportLocationListCommand"] = "the location index, a shared index (D29)",
        ["ExportAgencyConfigurationQuery"] = "the agency's settings, no record",
        ["FinalizeReleaseLetterCommand"] = "a letter to a requester (3.4): the required statements and what the clerk typed, never "
            + "a word filled in from a record; its row names the request",
        ["PrintCourtOrderReturnPackageCommand"] = "it opens every record on the order, and its own row may not name one (1.20, D21, "
            + "D25): its handler writes the row of each restricted record, without the order (CourtOrderReturnPackageTests)",
        ["PrintCourtOrderLetterCommand"] = "a letter to the court about its order (1.20, D10): what the register holds of the order and the "
            + "agency's wording, never a word of a record on it; its row names the order",
        ["PrintCourtOrderCertificateCommand"] = "the certificate of a court order (1.20, D27): what the order stored when it was carried out, a record "
            + "by its type and number alone and never a word of it; its row names the order",
    };

    [Fact]
    public void Every_print_and_export_names_what_it_opens_or_is_listed_as_opening_no_restrictable_record()
    {
        var unnamed = new List<string>();
        foreach (var request in CommandAuthorizationCoverageTests.RequestTypes())
        {
            var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
            if (audited?.Kind is not (AuditKind.Print or AuditKind.Export))
                continue;
            var named = (audited.Subject is { } subject && audited.SubjectKey is not null && RestrictedRecordAccessLog.Candidates.Contains(subject))
                || typeof(IAuditSubjectSource).IsAssignableFrom(request)
                || (ResponseType(request) is { } response && typeof(IAuditSubjects).IsAssignableFrom(response));
            if (!named && !OpenNoRestrictableRecord.ContainsKey(request.Name))
                unnamed.Add(request.Name);
        }

        Assert.True(unnamed.Count == 0,
            "A print or export must name the restrictable records it opens (its Subject, IAuditSubjectSource, or an answer "
            + "implementing IAuditSubjects), so an open of a restricted one writes its row (1.3, D22), or be listed as opening "
            + "none with the reason: " + string.Join(", ", unnamed));

        var stale = OpenNoRestrictableRecord.Keys.Where(name => !CommandAuthorizationCoverageTests.RequestTypes().Any(t => t.Name == name)).ToList();
        Assert.True(stale.Count == 0, "Remove these from the list: " + string.Join(", ", stale));
    }
}
