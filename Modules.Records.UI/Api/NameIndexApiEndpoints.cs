using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Api;

/// <summary>
/// The name index's tools over HTTP (1.25 PR 12c, slice E): the merge preview, merging two names and undoing a merge,
/// a name's merges and the records that point at it, moving one record to another name, and the possible-duplicate
/// queue. The React name screens, the duplicate queue and the merge screen use them (the classic pages they replaced
/// sent the same requests); the <c>name.merge</c> permission, the locks a merge takes, and the rules on what can be
/// moved are the commands'.
/// </summary>
/// <remarks>
/// <para>A merge moves every record that points at the retired name, in every agency of the jurisdiction, and keeps the
/// retired name read only; its number then opens the survivor. An unmerge undoes it while the survivor has not been
/// merged on. Both need a reason, kept with the merge.</para>
/// <para>A record a body names that is not there (a name of a merge, the record or name of a move, a possible duplicate
/// a merge resolves) is a 422; a merge or possible duplicate in the route that is not there is a 404.</para>
/// </remarks>
internal static class NameIndexApiEndpoints
{
    private const string MergesHeld = "422 name.merge.pseudonym while a pseudonym hides any victim's name in your agency from you, whichever names are sent.";

    public static RouteGroupBuilder MapNameIndexApi(this RouteGroupBuilder api)
    {
        var names = api.MapGroup("/names").WithTags("Names");

        names.MapGet("/{id:guid}/merges", MergesAsync).Produces<IReadOnlyList<NameMergeSummaryDto>>()
            .WithSummary("The merges the name took part in, as survivor or as the retired record, newest first")
            .WithDescription("canUndo says whether the merge can still be undone (POST /name-merges/{mergeId}/unmerge).");
        names.MapGet("/{id:guid}/links", LinksAsync).Produces<IReadOnlyList<NameLinkDto>>()
            .WithSummary("Your agency's records that point at the name and can be moved to another name")
            .WithDescription("Arrests, citations, prosecutor filings, report involvements, NIBRS victims and offenders, property owners and "
                + "protection order parties, warrants' subjects, people of field contacts and the recipients of evidence, each of a type you may read. isFixed says that one cannot be moved any more. Needs name.read (the name is read first) and name.merge.");

        names.MapPost("/merge-preview", MergePreviewAsync).Produces<NameMergePreviewDto>()
            .WithSummary("Two names, by record number, compared for a merge")
            .WithDescription("Who they are, what is linked to each in your agency, the fields where they differ, the match evidence, "
                + "and anything that stops the merge. The SSN is masked. Both numbers are required (400); 404 when either is not a name "
                + "in your jurisdiction. " + MergesHeld);
        names.MapPost("/merge", MergeAsync).Produces<MergeNamesResult>()
            .WithSummary("Merge the retired name into the survivor, with a reason")
            .WithDescription("Every record that points at the retired name moves to the survivor, in every agency of the jurisdiction; "
                + "the retired name is kept read only. fieldsFromRetired lists the fields (the preview's differences) where the retired "
                + "name's value is kept. duplicateCandidateId closes the possible duplicate the merge resolves. " + MergesHeld);
        api.MapPost("/name-merges/{mergeId:guid}/unmerge", UnmergeAsync).Produces<UnmergeNameResult>()
            .WithTags("Names")
            .WithSummary("Undo a merge, with a reason")
            .WithDescription("The retired name returns with what the merge moved from it; what changed since stays where it is, and the "
                + "result says how much. " + MergesHeld);
        names.MapPost("/relink", RelinkAsync).Produces<RelinkNameRecordResult>()
            .WithSummary("Move one of your agency's records from one name to another, with a reason")
            .WithDescription("recordType is one of the links' recordType values (Arrest, Citation, CaseFiling, Involvement, "
                + "IncidentVictim, IncidentOffender, PropertyOwner, ProtectionOrderParty, WarrantSubject, FieldContactPerson, EvidenceRecipient; "
                + "the last four also need protection-order.write, warrant.write, field-contact.write and evidence.custody). An EvidenceRecipient is moved on its disposition request: "
                + "new terms, signed off and approved again (422 evidence.disposition.unseen without sight of all of it, evidence.disposition.terms-fixed once part was carried out). "
                + "Needs name.read. The report's snapshot of the person is kept; a NIBRS victim's or offender's age, sex, race and "
                + "ethnicity become the new person's. A business, financial institution, government, religious organization or other "
                + "NIBRS victim moves only to another organization and takes nothing from it (422 name.link.organization); an "
                + "individual or officer victim and an offender only to a person (422 name.link.person). Not from a retired name "
                + "(422 name.merged), nor anything on an incident with a victim whose name is hidden from you by a pseudonym (422 name.link.pseudonym), "
                + "nor an arrest or a citation that something kept from you is recorded with (422 name.link.withheld).");

        names.MapGet("/duplicates", DuplicatesAsync).Produces<NameDuplicatePageDto>()
            .WithSummary("A page of the possible duplicate queue, strongest first, with when the scan last ran")
            .WithDescription($"status is Open (the default), Dismissed, Closed or Merged. page is 1-based; pageSize defaults to "
                + $"{GetNameDuplicateCandidatesQuery.DefaultPageSize}, at most {GetNameDuplicateCandidatesQuery.MaxPageSize}. "
                + "The evidence says what matched, never the values.");
        names.MapPost("/duplicates/{candidateId:guid}/dismiss", DismissAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Mark a possible duplicate as two different people or businesses");
        names.MapPost("/duplicates/{candidateId:guid}/reopen", ReopenAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Put a pair marked as different back on the queue, scored again");
        names.MapPost("/duplicates/scan", ScanAsync).Produces<NameDuplicateScanResult>()
            .WithSummary("Scan the names changed since the last scan for possible duplicates now")
            .WithDescription("As the queue page's Scan now: the names created or changed since the previous scan started. "
                + "alreadyRunning is true when another scan was running, so this one did nothing.");

        return api;
    }

    /// <summary>The name first, so a name not in the jurisdiction is a 404 rather than an empty list.</summary>
    private static async Task<IResult> MergesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("name", "jurisdiction")
            : TypedResults.Ok(await sender.Send(new GetNameMergesQuery(id), ct));

    private static async Task<IResult> LinksAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("name", "jurisdiction")
            : TypedResults.Ok(await sender.Send(new GetNameLinksQuery(id), ct));

    private static async Task<IResult> MergePreviewAsync(NameMergePreviewRequest request, ISender sender, CancellationToken ct)
    {
        if (request.FirstRecordNumber is not { } first)
            return ApiProblems.Invalid("firstRecordNumber", "Give the record number of the first name.");
        if (request.SecondRecordNumber is not { } second)
            return ApiProblems.Invalid("secondRecordNumber", "Give the record number of the second name.");

        return await sender.Send(new GetNameMergePreviewQuery(first, second), ct) is { } preview
            ? TypedResults.Ok(preview)
            : ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found",
                "One of the record numbers is not a name in your jurisdiction.");
    }

    private static async Task<IResult> MergeAsync(MergeNamesRequest request, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new MergeNamesCommand(
            request.SurvivorNameId ?? Guid.Empty,
            request.RetiredNameId ?? Guid.Empty,
            request.FieldsFromRetired ?? [],
            request.Reason ?? string.Empty,
            request.DuplicateCandidateId), ct));

    private static async Task<IResult> UnmergeAsync(Guid mergeId, UnmergeNameRequest request, ISender sender, CancellationToken ct)
    {
        try
        {
            return TypedResults.Ok(await sender.Send(new UnmergeNameCommand(mergeId, request.Reason ?? string.Empty), ct));
        }
        // Only the merge itself: a name of the merge not found (one since deleted) is the 422 the command answers.
        catch (DomainException ex) when (ex.Message == UnmergeNameHandler.MergeNotFoundMessage)
        {
            return ApiProblems.NotFound("merge", "jurisdiction");
        }
    }

    private static async Task<IResult> RelinkAsync(RelinkNameRecordRequest request, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new RelinkNameRecordCommand(
            request.RecordType ?? string.Empty,
            request.RecordId ?? Guid.Empty,
            request.FromNameId ?? Guid.Empty,
            request.ToNameId ?? Guid.Empty,
            request.Reason ?? string.Empty), ct));

    /// <summary>The queue page reads by skip and take; the API pages by page and pageSize, refused as other lists refuse them.</summary>
    private static async Task<IResult> DuplicatesAsync([AsParameters] NameDuplicateParameters parameters, ISender sender, CancellationToken ct)
    {
        var page = parameters.Page ?? 1;
        var pageSize = parameters.PageSize ?? GetNameDuplicateCandidatesQuery.DefaultPageSize;
        if (page < 1)
            return ApiProblems.Invalid("page", "The page is 1 or more.");
        if (pageSize is < 1 or > GetNameDuplicateCandidatesQuery.MaxPageSize)
            return ApiProblems.Invalid("pageSize", $"The page size is between 1 and {GetNameDuplicateCandidatesQuery.MaxPageSize}.");
        var skip = (long)(page - 1) * pageSize;
        if (skip > int.MaxValue)
            return ApiProblems.Invalid("page", "There is no page that far.");

        return TypedResults.Ok(await sender.Send(
            new GetNameDuplicateCandidatesQuery(parameters.Status ?? NameDuplicateStatuses.Open, (int)skip, pageSize), ct));
    }

    private static Task<IResult> DismissAsync(Guid candidateId, ISender sender, CancellationToken ct) =>
        DuplicateStepAsync(c => sender.Send(new DismissNameDuplicateCommand(candidateId), c), ct);

    private static Task<IResult> ReopenAsync(Guid candidateId, ISender sender, CancellationToken ct) =>
        DuplicateStepAsync(c => sender.Send(new ReopenNameDuplicateCommand(candidateId), c), ct);

    private static async Task<IResult> DuplicateStepAsync(Func<CancellationToken, Task> step, CancellationToken ct)
    {
        try
        {
            await step(ct);
            return TypedResults.NoContent();
        }
        catch (DomainException ex) when (ex.Code == DuplicateNotFoundCode)
        {
            return ApiProblems.NotFound("possible duplicate", "jurisdiction");
        }
    }

    // What the page fixes, the endpoint fixes (the spec's decision 3): the queue page's Scan now looks at what changed.
    private static async Task<NameDuplicateScanResult> ScanAsync(ISender sender, CancellationToken ct) =>
        await sender.Send(new ScanNameDuplicatesCommand(FullScan: false), ct);

    private const string DuplicateNotFoundCode = "duplicate.not-found";
}

/// <summary>The two names to compare, by record number.</summary>
public sealed record NameMergePreviewRequest(long? FirstRecordNumber, long? SecondRecordNumber);

/// <summary>A merge: the reason is typed by the reviewer and kept with the merge.</summary>
public sealed record MergeNamesRequest(
    Guid? SurvivorNameId, Guid? RetiredNameId, IReadOnlyList<string>? FieldsFromRetired, string? Reason, Guid? DuplicateCandidateId)
{
    public override string ToString() => $"MergeNamesRequest {{ SurvivorNameId = {SurvivorNameId}, RetiredNameId = {RetiredNameId} }}";
}

public sealed record UnmergeNameRequest(string? Reason)
{
    public override string ToString() => "UnmergeNameRequest";
}

/// <summary>One record moved from one name to another.</summary>
public sealed record RelinkNameRecordRequest(string? RecordType, Guid? RecordId, Guid? FromNameId, Guid? ToNameId, string? Reason)
{
    public override string ToString() =>
        $"RelinkNameRecordRequest {{ RecordType = {RecordType}, RecordId = {RecordId}, FromNameId = {FromNameId}, ToNameId = {ToNameId} }}";
}

public sealed record NameDuplicateParameters(string? Status, int? Page, int? PageSize);
