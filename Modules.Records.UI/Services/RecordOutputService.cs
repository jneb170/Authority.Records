using MediatR;
using Microsoft.JSInterop;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Services;

/// <summary>
/// Prints from the Blazor pages (1.7): sends the same print commands the HTTP API sends
/// (<c>OutputApiEndpoints</c>), so the permissions, sections, juvenile rules, row cap and output log are the
/// commands', then hands the file to the browser through the circuit (<c>wwwroot/js/fileDownload.js</c>).
/// </summary>
public interface IRecordOutputService
{
    /// <summary>Prints a report (logged before it is drawn) and saves the PDF in the browser.</summary>
    Task PrintAsync(IRequest<RecordReport> print);
}

public sealed class RecordOutputService(ISender sender, IJSRuntime js) : IRecordOutputService
{
    public async Task PrintAsync(IRequest<RecordReport> print)
    {
        var report = await sender.Send(print);
        await SaveAsync(report.FileName, "application/pdf", new RecordReportPdfDocument(report).GeneratePdf());
    }

    private async Task SaveAsync(string fileName, string contentType, byte[] content)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "/js/fileDownload.js");
        using var stream = new MemoryStream(content);
        using var reference = new DotNetStreamReference(stream);
        // A long report over a slow link can take longer than the default interop timeout.
        await module.InvokeVoidAsync("saveFile", TimeSpan.FromMinutes(5), fileName, contentType, reference);
    }
}
