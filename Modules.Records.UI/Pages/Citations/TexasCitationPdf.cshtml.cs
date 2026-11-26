using Modules.Records.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Net.Http.Headers;
using Modules.Records.UI.Printing;
using MediatR;
using Modules.Records.Application.Configurations.Queries.GetAgencyStateSettings;
using Modules.Records.Application.Printing.Reports;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Pages.Citations;

/// <summary>
/// Serves the Texas UTC citation as a server-generated PDF. The form opens this inline (so the
/// browser's PDF viewer provides the native Save-as-PDF + printer-selection dialog); appending
/// <c>?download=1</c> returns it as a file attachment instead. Only agencies whose state is Texas
/// (<see cref="Modules.Records.Domain.Common.ConfigurationKeys.AgencyState"/>) print this form.
/// </summary>
[Authorize(Policy = Permissions.CitationRead)]
public class TexasCitationPdfModel : PageModel
{
    private readonly ICitationTexasPrintModelBuilder _builder;
    private readonly ISender _sender;

    public TexasCitationPdfModel(ICitationTexasPrintModelBuilder builder, ISender sender)
    {
        _builder = builder;
        _sender = sender;
    }

    public async Task<IActionResult> OnGetAsync(long recordNumber, bool download = false, string? size = null, CancellationToken cancellationToken = default)
    {
        // Read from the database on every request, not the circuit's cache: if the state can't be read
        // the query throws and no form is served.
        var state = await _sender.Send(new GetAgencyStateSettingsQuery(), cancellationToken);
        if (!state.State.HasTexasCitationForm)
            return NotFound();

        var model = await _builder.BuildAsync(recordNumber, cancellationToken);
        if (model is null)
            return NotFound();

        // Every print of the form is logged (1.7) before the file is served; if it cannot be logged, nothing is.
        await _sender.Send(new RecordCitationFormPrintCommand(recordNumber), cancellationToken);

        var printSize = ParseSize(size);
        var pdf = new CitationTexasPdfDocument(model, printSize).GeneratePdf();
        var suffix = printSize == CitationPrintSize.FourInch ? "-4in" : string.Empty;
        var fileName = $"{Sanitize(model.DocumentTitle)}{suffix}.pdf";

        // Inline by default so the browser PDF viewer (with its native print/save controls) renders
        // it; attachment only when explicitly downloading.
        var disposition = new ContentDispositionHeaderValue(download ? "attachment" : "inline")
        {
            FileNameStar = fileName,
            FileName = fileName,
        };
        Response.Headers[HeaderNames.ContentDisposition] = disposition.ToString();
        // The form holds the defendant's details: no browser or proxy keeps a copy.
        Response.Headers[HeaderNames.CacheControl] = "no-store";

        return File(pdf, "application/pdf");
    }

    // Anything that isn't an explicit 4-inch request falls back to the Letter (left-anchored) default.
    private static CitationPrintSize ParseSize(string? size) => size?.Trim().ToLowerInvariant() switch
    {
        "4" or "4in" or "four" or "fourinch" or "thermal" => CitationPrintSize.FourInch,
        _ => CitationPrintSize.Letter,
    };

    private static string Sanitize(string value)
    {
        var cleaned = string.Join("_", value.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(cleaned) ? "citation" : cleaned;
    }
}
