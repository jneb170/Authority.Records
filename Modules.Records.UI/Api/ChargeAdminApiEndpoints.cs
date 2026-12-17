using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Charges.Commands.ActivateCharge;
using Modules.Records.Application.Charges.Commands.DeactivateCharge;
using Modules.Records.Application.Charges.Commands.DeleteCharge;
using Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Application.Charges.Queries.GetChargeStates;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's charge catalog as an administrator keeps it (roadmap 1.25 PR 14, slice G): the catalog with inactive
/// rows, rows a later state list closed and rows of another state's law, as the Charges screen browses it; adding, editing,
/// switching on and off and deleting an agency-defined row; the agency's state and every state's offense levels; and the
/// two Texas DPS imports. Each route but <c>/states</c> sends the request the classic Charges page sent (the React Charges
/// screen since classic retirement B5b), so its permission (<c>admin.charges</c> for every change), validation, the Texas gate
/// (<c>DpsListAvailability</c>, in the import handlers) and the audit apply unchanged. The lookups under
/// <c>/charges</c> stay the pickers'.
/// </summary>
public static class ChargeAdminApiEndpoints
{
    /// <summary>The largest import body: the workbook and the form's other fields and boundaries.</summary>
    private const long MaxImportBodyBytes = ImportDpsOffenseCodesCommandValidator.MaxFileBytes + 64 * 1024;

    public static RouteGroupBuilder MapChargeAdminApi(this RouteGroupBuilder api)
    {
        var charges = api.MapGroup("/admin/charges").WithTags("Charge catalog");

        charges.MapGet("/", SearchAsync)
            .WithSummary("Search the agency's whole charge catalog, as the Charges screen does")
            .WithDescription("By offense name. Every word of q must match the literal, statute citation, DPS offense code, NIBRS code or "
                + "level. Rows of another state's law are included (an agency that changed state still sees its old rows); inactive rows "
                + "only with includeInactive=true, and rows a later state list closed only with includeHistorical=true. At most 100. "
                + "Needs charge.read, as the lookups do.");

        charges.MapGet("/states", (ISender sender, CancellationToken ct) => sender.Send(new GetChargeStatesQuery(), ct))
            .Produces<ChargeStatesDto>()
            .WithSummary("The agency's state and every state's offense levels, as the Charges screen needs them")
            .WithDescription("state, stateName and hasDpsOffenseCodeList are the agency's (the DPS imports, codes and superseded rows "
                + "are offered only where it is true). levels names every offense level; states gives, for each state code, the levels a "
                + "charge under its law may carry, so a row is edited with its own state's levels. Needs config.read, as the agency's settings do.");

        charges.MapPost("/", CreateAsync)
            .Produces<CreatedIdResponse>(StatusCodes.Status201Created)
            .WithSummary("Add an agency-defined charge (an ordinance or a local row)")
            .WithDescription("The row follows the agency's state's law: outside Texas only felony and misdemeanor levels are taken. "
                + "offenseLevel and isCitationEligible are required. A row with the same UCR code and offense name is a 422. Needs admin.charges; audited.");

        charges.MapPut("/{id:guid}", UpdateAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save an agency-defined charge")
            .WithDescription("Replaces every field, as the Charges screen's Save does: a field left out is cleared (the four NIBRS "
                + "fields are sent blank, never left out), and offenseLevel, isCitationEligible and isActive are required. A row imported from the state's list cannot be edited (a 422). Needs admin.charges; audited.");

        charges.MapPost("/{id:guid}/activate", (Guid id, ISender sender, CancellationToken ct) => NoContentAsync(new ActivateChargeCommand(id), sender, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Switch a charge on, so the pickers offer it again")
            .WithDescription("Needs admin.charges; audited.");

        charges.MapPost("/{id:guid}/deactivate", (Guid id, ISender sender, CancellationToken ct) => NoContentAsync(new DeactivateChargeCommand(id), sender, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Switch a charge off: the pickers stop offering it, and the records that hold it keep it")
            .WithDescription("Needs admin.charges; audited.");

        charges.MapDelete("/{id:guid}", (Guid id, ISender sender, CancellationToken ct) => NoContentAsync(new DeleteChargeCommand(id), sender, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a charge no record holds")
            .WithDescription("A charge linked to any incident, arrest or citation is refused with a 422: switch it off instead. "
                + "Needs admin.charges; audited.");

        charges.MapPost("/dps-offense-codes", ImportOffenseCodesAsync)
            .Produces<DpsOffenseCodeImportResult>()
            .WithMetadata(new RequestSizeLimitAttribute(MaxImportBodyBytes))
            // The group's ApiAntiforgeryFilter checks the token and answers its own problem, as on every other route (the
            // framework's check for a form-bound endpoint would refuse a missing token first, as a plain bad request).
            .DisableAntiforgery()
            .WithSummary("Import the Texas DPS offense code list into the agency's catalog")
            .WithDescription("multipart/form-data with file (the workbook as downloaded from DPS, at most 10 MB; a larger one is a 400 under errors.Content, "
                + "or a 413 when the server refuses the body before reading it) and effectiveFrom (the first offense date the list applies to; optional for a version the application knows, and the "
                + "revision date for a corrected reissue). Codes new to the catalog are added, changed ones close the old row and add a "
                + "new one, and current codes absent from the file are closed; conflicts lists the rows not applied. Texas agencies only: "
                + "any other agency's import is a 422. Needs admin.charges; audited.");

        charges.MapPost("/dps-nibrs-mapping", ImportNibrsMappingAsync)
            .Produces<DpsNibrsMappingImportResult>()
            .WithMetadata(new RequestSizeLimitAttribute(MaxImportBodyBytes))
            .DisableAntiforgery()
            .WithSummary("Apply the Texas DPS UCR Offense Code Table to the catalog's DPS rows")
            .WithDescription("multipart/form-data with file (txucroffensecodetable.xlsx from the DPS NIBRS Technical Documentation page, "
                + "at most 10 MB; a larger one is a 400 under errors.Content, or a 413 when the server refuses the body before reading it). Each current DPS row gets the NIBRS offense code or codes DPS assigns to it. "
                + "Import the offense code list first. Texas agencies only: any other agency's import is a 422. Needs admin.charges; audited.");

        return charges;
    }

    /// <param name="q">Words matched against the offense literal, statute, DPS offense code, NIBRS code and level.</param>
    /// <param name="includeInactive">Also the rows switched off.</param>
    /// <param name="includeHistorical">Also the state list's rows a later list closed.</param>
    private static Task<IReadOnlyList<ChargeDto>> SearchAsync(
        string? q, bool? includeInactive, bool? includeHistorical, ISender sender, CancellationToken ct) =>
        sender.Send(new SearchChargesQuery(
            Term: q,
            IncludeInactive: includeInactive ?? false,
            CitationEligibleOnly: false,
            EffectiveOn: null,
            IncludeHistorical: includeHistorical ?? false,
            IncludeOtherStates: true,
            StatuteFirst: false), ct);

    private static async Task<IResult> CreateAsync(CreateChargeRequest body, ISender sender, CancellationToken ct)
    {
        var id = await sender.Send(body.ToCommand(), ct);
        return TypedResults.Created((string?)null, new CreatedIdResponse(id));
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateChargeRequest body, ISender sender, CancellationToken ct)
    {
        await sender.Send(body.ToCommand(id), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> NoContentAsync(IRequest command, ISender sender, CancellationToken ct)
    {
        await sender.Send(command, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ImportOffenseCodesAsync(
        IFormFile file, [FromForm] DateOnly? effectiveFrom, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(
            new ImportDpsOffenseCodesCommand(await ReadAsync(file, ImportDpsOffenseCodesCommandValidator.MaxFileBytes, ct), effectiveFrom), ct));

    private static async Task<IResult> ImportNibrsMappingAsync(IFormFile file, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(
            new ImportDpsNibrsMappingCommand(await ReadAsync(file, ImportDpsNibrsMappingCommandValidator.MaxFileBytes, ct)), ct));

    /// <summary>
    /// The upload's bytes, at most one past what the import takes. Nothing is refused here: the permission is checked
    /// first, so a refusal is audited, and the validator judges the size (a 400 under errors.Content). Kestrel refuses a
    /// body over the route's limit with a 413 before this runs; the test server applies no such limit.
    /// </summary>
    private static async Task<byte[]> ReadAsync(IFormFile file, int maxBytes, CancellationToken ct)
    {
        var content = new byte[Math.Min(file.Length, maxBytes + 1L)];
        await using var stream = file.OpenReadStream();
        var length = 0;
        int read;
        while (length < content.Length && (read = await stream.ReadAsync(content.AsMemory(length), ct)) > 0)
            length += read;
        return length == content.Length ? content : content[..length];
    }
}
