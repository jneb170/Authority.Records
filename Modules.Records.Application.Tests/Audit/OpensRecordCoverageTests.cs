using System.Reflection;
using MediatR;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Tests.Authorization;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Roadmap 1.3, D22 and D28: an open of a restricted record writes a row of its own, and so does a refused attempt at
/// one, for the views that open a record whole (marked <see cref="AuditedAttribute.OpensRecord"/>) and every print and
/// export. A view that answers with a whole incident, arrest, citation or case is such an open, so a new one that is not
/// marked would open restricted records unrecorded; this fails for it.
/// </summary>
public sealed class OpensRecordCoverageTests
{
    /// <summary>The answers that are a restrictable record whole: an incident, an arrest, a citation, a case.</summary>
    private static readonly IReadOnlySet<string> WholeRecords = new HashSet<string>(StringComparer.Ordinal)
    {
        "IncidentDto", "ArrestDto", "CitationDto", "CaseDetailDto",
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
        Assert.True(views.Count >= 8, $"Found only {views.Count} views of a whole record.");
        var unmarked = views.Where(t => !AuditRequestRule.For(t).OpensRecord).Select(t => t.Name).ToList();
        Assert.True(unmarked.Count == 0,
            "A view answering with a whole incident, arrest, citation or case opens it: mark it "
            + "[Audited(AuditKind.View, ..., OpensRecord = true)] so an open of a restricted one is recorded (1.3, D22): "
            + string.Join(", ", unmarked));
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
    public void The_opens_of_each_record_are_marked(string requestName)
    {
        var request = Assert.Single(CommandAuthorizationCoverageTests.RequestTypes(), t => t.Name == requestName);
        Assert.True(AuditRequestRule.For(request).OpensRecord);
    }

    [Fact]
    public void A_part_of_a_record_is_not_an_open_and_every_print_and_export_is()
    {
        Assert.False(AuditRequestRule.For(typeof(Modules.Records.Application.Charges.Queries.GetChargesByIncident.GetChargesByIncidentQuery)).OpensRecord);
        Assert.False(AuditRequestRule.For(typeof(Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner.GetNarrativesByOwnerQuery)).OpensRecord);
        foreach (var request in CommandAuthorizationCoverageTests.RequestTypes()
                     .Where(t => t.GetCustomAttribute<AuditedAttribute>(inherit: false)?.Kind is AuditKind.Print or AuditKind.Export))
            Assert.True(AuditRequestRule.For(request).OpensRecord, request.Name);
    }
}
