using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Net.Http.Headers;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Pages.Cases;

/// <summary>
/// Serves a filing packet as a PDF: the copy stored with disclosure <c>?disclosure=N</c>, or a
/// draft's preview without it. Every request is an audited export (see <see cref="ExportFilingPacketCommand"/>),
/// which also decides who may have it. Opens inline; <c>?download=1</c> returns a file.
/// </summary>
[Authorize(Roles = RoleGroups.AgencyStaff)]
public class FilingPacketPdfModel(ISender sender) : PageModel
{
    public async Task<IActionResult> OnGetAsync(Guid filingId, int? disclosure = null, bool download = false, CancellationToken cancellationToken = default)
    {
        Application.Cases.Filing.FilingPacket packet;
        try
        {
            packet = await sender.Send(new ExportFilingPacketCommand(filingId, disclosure), cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
        catch (Domain.Common.Exceptions.DomainException)
        {
            return NotFound();
        }

        var pdf = new FilingPacketPdfDocument(packet).GeneratePdf();
        var suffix = packet.DisclosureNumber is { } n ? $"-disclosure-{n}" : "-draft-preview";
        var fileName = $"{Sanitize(packet.CaseNumber)}-filing-{packet.FilingNumber}{suffix}.pdf";

        Response.Headers[HeaderNames.ContentDisposition] = new ContentDispositionHeaderValue(download ? "attachment" : "inline")
        {
            FileNameStar = fileName,
            FileName = fileName,
        }.ToString();
        // A packet is criminal justice information: never cached by the browser or a proxy.
        Response.Headers[HeaderNames.CacheControl] = "no-store";

        return File(pdf, "application/pdf");
    }

    private static string Sanitize(string value)
    {
        var cleaned = string.Join("_", value.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(cleaned) ? "case" : cleaned;
    }
}
