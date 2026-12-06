using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Reports.Public;

namespace Modules.Records.UI.Api;

/// <summary>
/// The media blotter and public statistics over HTTP (roadmap 1.21, PR 9, <c>Documents/specs/1.21-reports.md</c>, D37 to D43):
/// prepare, read what was prepared, issue, and the issued outputs with their stored files. Each endpoint sends one MediatR
/// request and decides nothing: who may prepare and issue, what leaves the agency, the separation of the two, and the audit
/// are the requests'.
/// </summary>
/// <remarks>
/// <para><b>Errors.</b> <c>report-needs-permission</c> (403, naming <c>permission</c>) without <c>restricted.juvenile</c>,
/// <c>restricted.sensitive</c> or a read the output needs, each held at agency scope (roadmap 1.3, PR 5); a plain 403 for a preparer outside the agency's preparer roles;
/// <c>report-facts-building</c> (503) while any record is queued for the figures; <c>public-output-changed</c> (409) when the
/// output built again at issue differs from what was prepared; <c>public-output-held-rows</c> (422) while a held row is
/// undecided; <c>reports.separation</c> (422) when the preparer, or someone who decided a held row, tries to issue it under the
/// agency's default separation; <c>public-output-unclassified-restriction</c> (422) when a record a table would count carries
/// a restriction the public rules do not know; <c>public-output-period-open</c> (422) when a table's period is still being
/// blottered; <c>concurrency</c> (409) for an issue against an older version.</para>
/// <para>The request bodies live here, not in <c>ApiContracts.cs</c>, as <c>ReportApiEndpoints</c>' do.</para>
/// </remarks>
public static class PublicOutputApiEndpoints
{
    private const string Pdf = "application/pdf";

    public static RouteGroupBuilder MapPublicOutputApi(this RouteGroupBuilder api)
    {
        var outputs = api.MapGroup("/reports/public-outputs").WithTags("Reports");

        outputs.MapGet("/tables", (ISender sender, CancellationToken ct) => sender.Send(new GetPublicTablesQuery(), ct))
            .Produces<IReadOnlyList<PublicTableDefinition>>()
            .WithSummary("The fixed catalogue of public statistics tables")
            .WithDescription("Needs reports.public. Each table has a fixed shape and is issued only for a whole calendar period (periods: "
                + "Month, Quarter, Year) whose media blotters have all closed; a demographic table only for a year. reads are the read "
                + "permissions its preparer and issuer need. A table that reads a switched-off module is not listed.");

        outputs.MapGet("/prepared", (ISender sender, CancellationToken ct) => sender.Send(new GetPreparedPublicOutputsQuery(), ct))
            .Produces<IReadOnlyList<PreparedPublicOutputSummary>>()
            .WithSummary("The media blotters and public statistics prepared and waiting for issue")
            .WithDescription("Needs reports.public. Newest first, at most 100. mayIssue says whether you may issue it: not while a held row "
                + "is undecided, and, under the agency's default separation, not if you prepared it or decided one of its held rows.");

        outputs.MapPost("/prepared/blotter", ([FromBody] PrepareBlotterRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new PrepareMediaBlotterCommand(body.Date, body.ConfirmedAges, body.LeftOutRows), ct))
            .Produces<PreparedBlotterDto>()
            .WithSummary("Prepare the media blotter for one day")
            .WithDescription("Needs reports.public, restricted.juvenile, restricted.sensitive, incident.read, and arrest.read and "
                + "location.read where those modules are on, and a role the agency names in PublicOutputPreparerRoles (Command by default). "
                + "date is an agency-local date, today or earlier. The blotter lists incidents whose reports were approved that day with "
                + "a Group A offense that is not unfounded, and custodial arrests made that day. A sealed or internal record never "
                + "enters it. A juvenile's or a sensitive record is left out and counted in leftOut, for you only. A row with a sensitive "
                + "offense or charge, family violence, a bias motivation, or a child or pseudonym victim prints reduced: the kind of crime "
                + "and the date. An arrest's charge prints by its NIBRS offense name (or, where the agency's BlotterChargeWording says "
                + "CatalogDescription, the catalog's description) with its level. One whose offense category can reveal family violence "
                + "or a child (a crime against a person, a robbery, a nonviolent family offense, pornography, or a charge with no NIBRS "
                + "code), or, under NibrsOffense, whose NIBRS offense is not settled, prints as the agency's BlotterNeutralChargeLabel with its level, and its "
                + "row prints no place. A row concerning a person whose age is unknown is held: list in confirmedAges the keys of its heldPeople "
                + "you confirm were not under the age at the time, or its key in leftOutRows to leave it out, and prepare again. "
                + "printed is exactly what each row prints. Audited as a List naming every record on it, held rows included.");

        outputs.MapPost("/prepared/statistics", ([FromBody] PrepareStatisticsRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new PreparePublicStatisticsCommand(body.Table, body.Period, body.Start), ct))
            .Produces<PreparedStatisticsDto>()
            .WithSummary("Prepare a table of public statistics for a calendar period that has ended")
            .WithDescription("Needs reports.public, restricted.juvenile, restricted.sensitive and the table's reads (GET /tables), and a "
                + "role the agency names in PublicOutputPreparerRoles. table is a key of the catalogue, period Month, Quarter or Year "
                + "as the table allows, start the period's first day. The figures count what the agency's NIBRS submission counts "
                + "(sealed, nondisclosure-restricted and internal records included unless the agency's PublicStatisticsRestrictedRecords "
                + "says LeaveOut; the area table counts only the incidents the media blotter shows with a place), and name no record. "
                + "A suppressed figure's value is null and shown says why (\"fewer than 5\", \"withheld\"); a total the "
                + "year's victim tables share is withheld in all of them or in none. 422 public-output-period-open while the period is still "
                + "being blottered: while a report of it has not left draft or was approved today, for a table of arrests while an "
                + "arrest made in it is still a draft, and for the clearance table while a report of an earlier period it counts as "
                + "cleared in it has not left draft or was approved today. Of a record you cannot open, the refusal says only that a "
                + "record of the period is not finished yet. Audited as a Report.");

        outputs.MapGet("/prepared/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetPreparedPublicOutputQuery(id), ct) is { } prepared
                    ? Results.Ok(prepared)
                    : ApiProblems.NotFound("prepared output"))
            .Produces<PreparedPublicOutputDto>()
            .WithSummary("A prepared output as it will print, to read before it is issued")
            .WithDescription("Needs reports.public and the output's reads (a blotter's: restricted.juvenile, restricted.sensitive, "
                + "incident.read, arrest.read, location.read). blotter or statistics holds it as prepared; leftOut is null here. Audited "
                + "as a view of the output naming the blotter's records.");

        outputs.MapPost("/prepared/{id:guid}/issue", (Guid id, [FromBody] IssuePublicOutputRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new IssuePublicOutputCommand(id, body.ExpectedVersion), ct))
            .Produces<IssuedPublicOutputDto>()
            .WithSummary("Issue a prepared output: it leaves the agency and cannot be recalled")
            .WithDescription("Needs reports.public and the preparer's reads, but no preparer role. expectedVersion is the version you read. "
                + "The output is built again now: 409 public-output-changed if it differs from what was prepared, 422 "
                + "public-output-held-rows while a held row is undecided, 422 public-output-period-open if a table's period is being "
                + "blottered again, 422 reports.separation if you prepared it or decided a held row under the agency's default "
                + "separation. The PDF is stored as issued, with its SHA-256, under an output number; a "
                + "later issue of the same day, or the same table and period, replaces this one. Audited as an Export naming the "
                + "prepared output (a refused issue too), the issued output and the records the blotter holds.");

        var issued = api.MapGroup("/reports/issued").WithTags("Reports");

        issued.MapGet("", (ISender sender, CancellationToken ct) => sender.Send(new GetIssuedPublicOutputsQuery(), ct))
            .Produces<IReadOnlyList<IssuedPublicOutputSummary>>()
            .WithSummary("The media blotters and public statistics issued")
            .WithDescription("Needs reports.public. Newest first, at most 200, with each one's output number, the SHA-256 of its stored file, "
                + "who prepared and who issued it, and the earlier issue it replaces.");

        // An output that does not exist, or another agency's, is the query's "Issued output not found.": a 404, audited as not
        // found and naming the output asked for, as a refused download is.
        issued.MapGet("/{id:guid}/file", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var file = await sender.Send(new GetIssuedPublicOutputFileQuery(id), ct);
                return Results.File(file.Content, Pdf, file.FileName);
            })
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("The stored PDF of an issued output, exactly as it was issued")
            .WithDescription("Needs reports.public and the read permission of each type the output holds (a blotter: incidents, arrests "
                + "and locations; a table: what it counts), as a release copy does. An output that does not exist is a 404. 422 "
                + "public-output.unconfirmed if its issue was never confirmed in the audit trail: issue it again to confirm it. "
                + "Audited as an Export naming the output and the records the blotter holds (none for statistics); a refused or "
                + "missing download names the output asked for.");

        return outputs;
    }
}

/// <summary>The body of <c>POST /reports/public-outputs/prepared/blotter</c>.</summary>
/// <param name="Date">The blotter's agency-local date.</param>
/// <param name="ConfirmedAges">The keys of held people you confirm were not under the age at the time.</param>
/// <param name="LeftOutRows">The keys of held rows to leave out.</param>
public sealed record PrepareBlotterRequest(DateOnly Date, IReadOnlyList<string>? ConfirmedAges = null, IReadOnlyList<string>? LeftOutRows = null);

/// <summary>The body of <c>POST /reports/public-outputs/prepared/statistics</c>.</summary>
public sealed record PrepareStatisticsRequest(string Table, string Period, DateOnly Start);

/// <summary>The body of <c>POST /reports/public-outputs/prepared/{id}/issue</c>.</summary>
public sealed record IssuePublicOutputRequest(Guid? ExpectedVersion);
