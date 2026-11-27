using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.RenewNameLock;
using Modules.Records.Application.Names.Commands.RestoreName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Commands.TakeOverNameLock;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Api;

/// <summary>
/// The Master Name Index over HTTP: list and filter, read, search before create, create, and edit the name's details
/// under the record lock. Each endpoint sends the MediatR request the Names pages send (see <c>NameService</c>), so
/// permissions, validation, the duplicate check (issue #128), the demo quota and lock ownership are the server's.
/// Names are shared by every agency in the jurisdiction (issue #118); a name in another jurisdiction is a 404.
/// </summary>
/// <remarks>
/// Creating or editing a name that matches an existing one is a 409 with the candidates (see
/// <see cref="ApiProblems"/>). The aliases, identifiers, addresses, scars and the other profile items, the dated
/// description and the proposed updates are <see cref="NameProfileApiEndpoints"/>'s; merging and mugshots are later
/// parts of slice E. A name can be deleted and restored, and its lock taken over.
/// <para>A stored SSN is never sent in full (issue #121): every name in a response carries it masked
/// (<c>***-**-1234</c>), as the Names pages show it. A save that sends that masked value back keeps the stored
/// number, as the page's SSN field does until the user replaces it.</para>
/// </remarks>
public static class NameApiEndpoints
{
    public static RouteGroupBuilder MapNameApi(this RouteGroupBuilder api)
    {
        var names = api.MapGroup("/names").WithTags("Names");

        names.MapGet("/", ListAsync)
            .WithSummary("One page of the jurisdiction's names, filtered and sorted as on the Names list")
            .WithDescription($"Every filter is optional; nameContains matches the last or business, first and middle names. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. Names merged into another record are left out.");
        names.MapPost("/search", (NameListParameters? filters, ISender sender, CancellationToken ct) => ListAsync(filters ?? new(), sender, ct))
            .WithSummary("The Names list, with its filters in the body: what to send when a filter holds a name or a date of birth")
            .WithDescription("The same filters, limits and answer as GET /names. A POST so that a person's name and date of birth never travel in a URL, "
                + "which proxy logs and browser history keep. Nothing is changed.");
        names.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<NameDto>()
            .WithSummary("One name. A name merged into another still opens and says which (mergedIntoNameId)");
        names.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<NameDto>()
            .WithSummary("One name, by its record number (the number in the Names pages' addresses)");
        names.MapPost("/matches", FindMatchesAsync)
            .WithSummary("Search before create: existing names that may be this person or business, best first, with the evidence")
            .WithDescription("A POST so that an SSN or licence number never travels in a URL. Nothing is created or changed.");
        names.MapPost("/", CreateAsync).Produces<CreateNameResponse>(StatusCodes.Status201Created).Produces<CreateNameResponse>()
            .WithSummary("Create a name (201), or answer with the existing record automatic linking used (200)")
            .WithDescription("A strong match with an existing name is a 409 (name.possible-duplicate) listing the candidates; "
                + "send again with reviewedMatchNameIds, and notDuplicateReason when reasonRequired. "
                + "name.duplicate-blocked means the existing record has to be used.");
        names.MapPut("/{id:guid}", SaveAsync).Produces<NameDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the name's details (requires the lock while someone else may hold it)")
            .WithDescription("Replaces every field in the body; a field left out is cleared. Send back the masked SSN a read returned "
                + "(***-**-1234) to keep the stored number; leaving socialSecurityNumber out clears it. A business holds no person-only details. "
                + "An edit that makes the name match another is a 409, as on create.");

        names.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the name (it can be restored)");
        names.MapPost("/{id:guid}/restore", RestoreAsync).Produces<NameDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted name");

        names.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The name's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        names.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the name's edit lock");
        names.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        names.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        names.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the name, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may edit names.");

        return names;
    }

    private const string GetRouteName = "api.v1.names.get";

    private static async Task<PagedResult<NameDto>> ListAsync([AsParameters] NameListParameters parameters, ISender sender, CancellationToken ct)
    {
        var page = await sender.Send(new GetNamesPageQuery(
            parameters.ToCriteria(),
            parameters.Sort ?? NameListSortFields.RecordNumber,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);
        return page with { Items = page.Items.Select(MaskSsn).ToList() };
    }

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameByIdQuery(id), ct) is { } name
            ? TypedResults.Ok(MaskSsn(name))
            : ApiProblems.NotFound("name", "jurisdiction");

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameByRecordNumberQuery(recordNumber), ct) is { } name
            ? TypedResults.Ok(MaskSsn(name))
            : ApiProblems.NotFound("name", "jurisdiction");

    private static Task<IReadOnlyList<NameMatchCandidateDto>> FindMatchesAsync(FindNameMatchesRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(request.ToQuery(), ct);

    private static async Task<IResult> CreateAsync(CreateNameRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var result = await sender.Send(request.ToCommand(), ct);

        // The create (or the link) has happened: whatever the read-back says, answer success so a client does not repeat it.
        var name = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetNameByRecordNumberQuery(result.RecordNumber), ct));
        var body = new CreateNameResponse(result.RecordNumber, result.LinkedToExisting, result.DetailsProposed ?? [], name is null ? null : MaskSsn(name));
        if (result.LinkedToExisting)
            return TypedResults.Ok(body);

        return TypedResults.Created(name is null ? null : links.GetPathByName(http, GetRouteName, new { id = name.Id }), body);
    }

    private static async Task<IResult> SaveAsync(Guid id, UpdateNameRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var command = request.ToCommand(id);
        if (command.SocialSecurityNumber is { } sent && sent.StartsWith(MaskedSsnPrefix, StringComparison.Ordinal))
        {
            // The masked value a read returned, sent back unchanged: keep the stored number. A masked value that is
            // not this name's goes on as it is, and the validator refuses it as not an SSN. A role that may save but
            // not read cannot use the mask: nothing is kept for it.
            NameDto? stored;
            try
            {
                stored = await sender.Send(new GetNameByIdQuery(id), ct);
                if (stored is null)
                    return ApiProblems.NotFound("name", "jurisdiction"); // as the save itself would answer
            }
            catch (UnauthorizedAccessException)
            {
                stored = null;
            }

            if (!string.IsNullOrWhiteSpace(stored?.SocialSecurityNumber) && SsnMask.Mask(stored.SocialSecurityNumber) == sent)
                command = command with { SocialSecurityNumber = stored.SocialSecurityNumber };
            // Applying a proposed update (1.25 PR 12a): the masked SSN it was answered with, and its id, take its
            // number. Only a proposal waiting on this name, read under the caller's own name.read.
            else if (request.SocialSecurityNumberProposalId is { } proposalId && stored is not null
                     && (await sender.Send(new GetNameProposedUpdatesQuery(id), ct)).FirstOrDefault(p => p.Id == proposalId) is { } proposal
                     && !string.IsNullOrWhiteSpace(proposal.Values.SocialSecurityNumber)
                     && SsnMask.Mask(proposal.Values.SocialSecurityNumber) == sent)
                command = command with { SocialSecurityNumber = proposal.Values.SocialSecurityNumber };
        }

        return await ChangeAsync(command, id, sender, users, user, ct);
    }

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new RestoreNameCommand(id), id, sender, users, user, ct);

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteNameCommand(id), Locked(id, sender), sender, users, user, ct);

    /// <summary>A change, then the name read back with its SSN masked (204 for a role that may change names but not read them).</summary>
    private static Task<IResult> ChangeAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(command, Locked(id, sender), c => sender.Send(new GetNameByIdQuery(id), c), sender, users, user, ct, MaskSsn);

    private const string MaskedSsnPrefix = "***-**-";

    /// <summary>The name as a response carries it: the SSN masked as the pages show it, never the full number.</summary>
    private static NameDto MaskSsn(NameDto name) => string.IsNullOrWhiteSpace(name.SocialSecurityNumber)
        ? name with { SocialSecurityNumber = null }
        : name with { SocialSecurityNumber = SsnMask.Mask(name.SocialSecurityNumber) };

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireNameLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewNameLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseNameLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverNameLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Name, id, async ct =>
        await sender.Send(new GetNameByIdQuery(id), ct) is { } name
            ? new LockState(name.IsLocked, name.LockedByUserId)
            : null, "jurisdiction");
}

/// <summary>
/// The Names list's filters, sort and page: query string values for <c>GET /names</c>, or the JSON body of
/// <c>POST /names/search</c>, which a client uses when a filter holds a name or a date of birth a person typed. Every
/// one is optional. The list's licence number filter is left out on purpose, as the GET takes these too: an identifier
/// never travels in a URL, where proxy logs and browser history keep it. Look a licence up with
/// <c>POST /api/v1/names/matches</c>.
/// </summary>
/// <param name="NameType"><c>Person</c> or <c>Business</c>.</param>
/// <param name="NameContains">Contained in the last or business, first or middle name, ignoring case.</param>
/// <param name="DateOfBirthFrom">Born on or after this date (<c>1990-01-01</c>).</param>
/// <param name="DateOfBirthTo">Born on or before this date.</param>
/// <param name="Sort">One of <see cref="NameListSortFields"/>: num (the default), type, lastname, firstname, dob, age.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record NameListParameters(
    string? NameType = null,
    string? NameContains = null,
    Guid? SexId = null,
    Guid? RaceId = null,
    DateOnly? DateOfBirthFrom = null,
    DateOnly? DateOfBirthTo = null,
    int? HeightInchesMin = null,
    int? HeightInchesMax = null,
    int? WeightLbsMin = null,
    int? WeightLbsMax = null,
    Guid? HairColorId = null,
    Guid? EyeColorId = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null)
{
    public NameSearchCriteria ToCriteria() => new(
        NullIfBlank(NameType), NullIfBlank(NameContains), SexId, RaceId,
        DateOfBirthFrom?.ToDateTime(TimeOnly.MinValue), DateOfBirthTo?.ToDateTime(TimeOnly.MinValue),
        HeightInchesMin, HeightInchesMax, WeightLbsMin, WeightLbsMax,
        HairColorId, EyeColorId);

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
