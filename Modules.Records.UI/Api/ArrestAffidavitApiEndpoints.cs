using MediatR;
using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Arrests.Queries.GetArrestById;

namespace Modules.Records.UI.Api;

/// <summary>
/// The probable cause affidavit of an arrest (post-MVP item 12, PR 2; "The affidavit" in <c>Documents/specs/narrative-kinds.md</c>):
/// written, printed, signed on paper, marked as sworn and kept. Each endpoint sends one request of
/// <c>Modules.Records.Application/Arrests/Affidavits</c>; the statement itself is a narrative and is locked, saved and deleted through
/// the narrative endpoints until the affidavit is sworn.
/// </summary>
public static class ArrestAffidavitApiEndpoints
{
    private const string Pdf = "application/pdf";

    private const string Refusals =
        "Needs records.write and arrest.write over the arrest, which is not closed, archived, void or deleted (422 arrest.narrative.closed and so on); "
        + "the arrest's review does not matter. ";

    /// <summary>The refusal of a paper that is read outside the agency (3.3 B9); a sealed arrest is 404 to everybody but its custodian of records.</summary>
    private const string Sealed = " Refused on an arrest that a court sealed (422 sealed-record.outward-paper, to its custodian of records).";

    public static void MapArrestAffidavitApi(this RouteGroupBuilder arrests)
    {
        var affidavits = arrests.MapGroup("/{id:guid}/affidavits");

        affidavits.MapGet("/", ListAsync).Produces<ArrestAffidavitsDto>()
            .WithSummary("The arrest's probable cause affidavits, with what each still misses before printing")
            .WithDescription("Needs records.read. title is what the state's law calls the document. Each affidavit has its statement (a narrative: "
                + "lock, save and delete it through the narrative endpoints while state is Draft), the charge lines ticked, the affiant, the closing "
                + "words (form: Oath or Declaration), its kept prints and, once sworn, how, when and before whom. missing lists what a print would "
                + "lack (a warning, not a refusal) and is null for a reader who may not print; printsAsDraft says a print would be marked DRAFT and "
                + "kept nowhere; a print's isCurrent says the affidavit still reads as that print, so it can be marked as the one signed. "
                + "notOffered says why none is written on this arrest (a juvenile's, or one a court sealed, said to its custodian of records alone) and "
                + "cannotPrint why this one is neither printed nor marked. An affidavit never shows among the arrest's narratives.");

        affidavits.MapPost("/", StartAsync).Produces<ArrestAffidavitsDto>()
            .WithSummary("Start an affidavit on the arrest, or one that replaces a sworn one")
            .WithDescription(Refusals + "Every charge of the arrest is ticked to begin with. replacesAffidavitId names a sworn affidavit of this "
                + "arrest: the new one starts from its statement and choices, and both are kept. Refused on a juvenile's arrest (422 "
                + "arrest.affidavit.juvenile), for one that is not sworn (arrest.affidavit.replaces.not-sworn) and for one already being replaced "
                + "(arrest.affidavit.replaces.already)." + Sealed);

        affidavits.MapPut("/{affidavitId:guid}", SaveChoicesAsync).Produces<ArrestAffidavitsDto>()
            .WithSummary("Save which charges it alleges, whether the writer is the affiant, and its closing words")
            .WithDescription(Refusals + "affiantIsWriter makes the caller the affiant in place of the arresting officer. form is sent only where "
                + "writerChoosesForm is true (422 arrest.affidavit.form.agency otherwise). A charge line that is not the arrest's is 422 "
                + "arrest.affidavit.charge; a sworn affidavit is 422 arrest.affidavit.sworn.");

        affidavits.MapPost("/{affidavitId:guid}/print", PrintAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print the affidavit to be signed on paper (PDF); the print's file is kept")
            .WithDescription(Refusals + "Also needs records.print, arrest.read, name.read and charge.read, and incident.read and location.read "
                + "where the arrest has an incident or a place: it is printed whole or not at all (403). The filled parts are read again from the "
                + "arrest. With no statement or no affiant it is marked DRAFT and no file is kept. The names the arrest's incidents protect are "
                + "replaced as on every print; where the arrested person is such a victim it is refused (422 arrest.affidavit.protected-accused). "
                + "A sworn affidavit is not printed again (422 arrest.affidavit.sworn.print): open its signed print. Optional body: recipient." + Sealed
                + " Where only its primary incident is sealed it is 403.");

        affidavits.MapPost("/{affidavitId:guid}/sworn", MarkSwornAsync).Produces<ArrestAffidavitsDto>()
            .WithSummary("Record that a print came back signed: when, and before whom")
            .WithDescription(Refusals + "Needs what printing needs. fileId is the print that was signed; it is refused when the statement or a "
                + "filled part has changed since that print (422 arrest.affidavit.changed). An oath takes who gave it (oathGiverName, with a title; "
                + "not the affiant: 422 arrest.affidavit.oath-giver.affiant); a declaration takes the county and nobody else. swornAt is the "
                + "clock in the arrest's zone (timeZoneId), not in the future (422 arrest.affidavit.sworn-at.future). From then on the statement "
                + "is locked, the signed print's file is the affidavit, and the other prints' files are deleted." + Sealed);

        affidavits.MapPut("/{affidavitId:guid}/sworn", CorrectMarkingAsync).Produces<ArrestAffidavitsDto>()
            .WithSummary("Correct a mistake in the marking of a sworn affidavit, with the reason")
            .WithDescription(Refusals + "The signed paper, its file and the statement do not change, and sworn is never taken back. reason is "
                + "required (400 validation, on reason); a correction that changes nothing is 422 arrest.affidavit.correction.nothing.");

        affidavits.MapGet("/files/{fileId:guid}", GetFileAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("The kept PDF of one print, byte for byte: of a sworn affidavit, the paper that was signed")
            .WithDescription("Needs records.print and what printing the affidavit needs. Audited as an export of the arrest. A print made "
                + "before a victim of a linked incident had a pseudonym is opened only by a user who may see the victim's name (422 "
                + "arrest.affidavit.pseudonym).");
    }

    private static async Task<IResult> ListAsync(Guid id, ISender sender, CancellationToken ct) =>
        // The arrest first, as for its custody record: a reader who may not read arrests is told so.
        await sender.Send(new GetArrestByIdQuery(id), ct) is null || await sender.Send(new GetArrestAffidavitsQuery(id), ct) is not { } affidavits
            ? ApiProblems.NotFound("arrest")
            : TypedResults.Ok(affidavits);

    private static async Task<IResult> ReadBackAsync(Guid id, ISender sender, CancellationToken ct) =>
        await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetArrestAffidavitsQuery(id), ct)) is { } affidavits
            ? TypedResults.Ok(affidavits)
            : TypedResults.NoContent();

    private static async Task<IResult> StartAsync(Guid id, StartAffidavitRequest? request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new StartArrestAffidavitCommand(id, request?.ReplacesAffidavitId), ct);
        return await ReadBackAsync(id, sender, ct);
    }

    private static async Task<IResult> SaveChoicesAsync(Guid id, Guid affidavitId, AffidavitChoicesRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new SaveArrestAffidavitChoicesCommand(id, affidavitId, request.ChargeLineIds ?? [], request.AffiantIsWriter, request.Form), ct);
        return await ReadBackAsync(id, sender, ct);
    }

    private static async Task<IResult> PrintAsync(Guid id, Guid affidavitId, PrintAffidavitRequest? request, ISender sender, CancellationToken ct)
    {
        var print = await sender.Send(new PrintArrestAffidavitCommand(id, affidavitId, request?.Recipient), ct);
        return TypedResults.File(print.Content, Pdf, print.FileName);
    }

    private static async Task<IResult> MarkSwornAsync(Guid id, Guid affidavitId, AffidavitSwornRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new MarkArrestAffidavitSwornCommand(id, affidavitId, request.FileId ?? Guid.Empty, request.SwornAt?.ToTime()!,
            request.OathGiverUserId, request.OathGiverName, request.OathGiverTitle, request.DeclarationCounty, request.EntryTimeZoneId), ct);
        return await ReadBackAsync(id, sender, ct);
    }

    private static async Task<IResult> CorrectMarkingAsync(Guid id, Guid affidavitId, AffidavitSwornRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new CorrectArrestAffidavitMarkingCommand(id, affidavitId, request.SwornAt?.ToTime()!, request.Reason ?? "",
            request.OathGiverUserId, request.OathGiverName, request.OathGiverTitle, request.DeclarationCounty, request.EntryTimeZoneId), ct);
        return await ReadBackAsync(id, sender, ct);
    }

    // A file the caller cannot see is the query's "Affidavit not found.": a 404, audited as not found.
    private static async Task<IResult> GetFileAsync(Guid id, Guid fileId, ISender sender, CancellationToken ct)
    {
        var file = await sender.Send(new GetArrestAffidavitFileQuery(id, fileId), ct);
        return TypedResults.File(file.Content, Pdf, file.FileName);
    }
}
