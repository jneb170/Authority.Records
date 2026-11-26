using MediatR;
using Microsoft.JSInterop;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Services;

/// <summary>
/// Prints and exports from the Blazor pages (1.7): sends the same print and export commands the HTTP API sends
/// (<c>OutputApiEndpoints</c>), so the permissions, sections, juvenile rules, row cap and output log are the
/// commands', then hands the file to the browser through the circuit (<c>wwwroot/js/fileDownload.js</c>).
/// </summary>
public interface IRecordOutputService
{
    /// <summary>Prints a report (logged before it is drawn) and saves the PDF in the browser.</summary>
    Task PrintAsync(IRequest<RecordReport> print);

    /// <summary>Exports a list (logged, or refused and logged over the row cap) and saves the CSV in the browser.</summary>
    Task ExportAsync(IRequest<CsvExport> export);
}

public sealed class RecordOutputService(ISender sender, IJSRuntime js) : IRecordOutputService
{
    public async Task PrintAsync(IRequest<RecordReport> print)
    {
        var report = await sender.Send(print);
        await SaveAsync(report.FileName, "application/pdf", new RecordReportPdfDocument(report).GeneratePdf());
    }

    public async Task ExportAsync(IRequest<CsvExport> export)
    {
        var file = await sender.Send(export);
        await SaveAsync(file.FileName, "text/csv", file.Content);
    }

    private async Task SaveAsync(string fileName, string contentType, byte[] content)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "/js/fileDownload.js");
        using var stream = new MemoryStream(content);
        using var reference = new DotNetStreamReference(stream);
        // A 50,000-row export over a slow link can take longer than the default interop timeout.
        await module.InvokeVoidAsync("saveFile", TimeSpan.FromMinutes(5), fileName, contentType, reference);
    }
}
