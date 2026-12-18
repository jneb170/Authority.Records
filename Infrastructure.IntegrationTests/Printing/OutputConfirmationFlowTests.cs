using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Roadmap 1.4 with 1.7, through the pipeline: a print's output is saved as Prepared with its change row, and becomes
/// Completed only in the save of the access row that records the request, so an output counts as handed over only
/// with its audit row.
/// </summary>
public sealed class OutputConfirmationFlowTests : MasterIndexHarness
{
    [Fact]
    public async Task A_print_is_completed_in_the_save_of_its_access_row()
    {
        var nameId = await CreateNameAsync("Printwell", "Ada", new DateTime(1981, 5, 6));
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();

        await Send(new PrintNameReportCommand(RecordNumber: recordNumber));

        await using var check = CreateDb();
        var output = await check.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(RecordOutputs.Completed, output.Outcome);
        var change = await check.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Printed");
        Assert.Contains("prepared for printing", change.Message);
        var access = await check.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.Category == AuditCategories.Of(AuditKind.Print));
        Assert.Equal(AuditOutcomes.Succeeded, access.Outcome);
        Assert.Equal(nameof(PrintNameReportCommand), access.RequestName);
    }
}
