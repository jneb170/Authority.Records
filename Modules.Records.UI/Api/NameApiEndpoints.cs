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
using Modules.Records.Application.Names.Organizations.GetOrganizationContactRoles;
using Modules.Records.Application.Names.Organizations.GetOrganizationTypes;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Names.Queries.GetNameLastReport;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Api;

/// <summary>
/// The Master Name Index over HTTP: list and filter, read, search before create, create, and edit the name's details
/// under the record lock. Each endpoint sends the MediatR request the classic Names pages sent (removed in classic retirement), so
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
            .WithDescription($"Every filter is optional; nameContains matches a name as the search box does (each word the start of a word of the name "
                + "or an alias, \"Doe, J\" for a surname and initial, a date or year of birth beside it, digits alone the record number). "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. Names merged into another record are left out.");
        names.MapPost("/search", (NameSearchRequest? filters, ISender sender, CancellationToken ct) => SearchAsync(filters ?? new(), sender, ct))
            .WithSummary("The Names list, with its filters in the body: what to send when a filter holds a name, a date of birth or a licence")
            .WithDescription("The same filters, limits and answer as GET /names, and the licence number and state and an organization's "
                + "identifier (identifierValue), which the GET never takes (1.25 PR 12a, the Names list's licence filter; roadmap 1.13). A POST "
                + "so that a person's name, date of birth and licence and an organization's tax number never travel in a URL, which proxy "
                + "logs and browser history keep. Nothing is changed.");
        names.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<NameDto>()
            .WithSummary("One name. A name merged into another still opens and says which (mergedIntoNameId)");
        names.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<NameDto>()
            .WithSummary("One name, by its record number (the number in the Names pages' addresses)");
        names.MapGet("/{id:guid}/last-report", GetLastReportAsync).Produces<NameLastReportDto>()
            .WithSummary("The newest report of your agency, among those you may open, that names the person or organization")
            .WithDescription("An incident, an arrest or a citation, by its own date (occurred, arrested, issued); a voided incident only when there "
                + "is no other (isVoided). lastReport is null when there is none to name, and never says whether one was left out: one you may not "
                + "open, or one that shows them to you by a pseudonym. Without property.read or vehicle.read, a report that names them "
                + "only as an owner of property, or as the driver or owner of a vehicle, is left out. Needs records.read as well as "
                + "name.read (403 without either). withheldReportTypes names each report type (Incident, Arrest, Citation) you cannot "
                + "read, because your roles do not or the agency switched its module off.");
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
                + "A change of nameType is a 422 name.type.linked while a NIBRS segment links the name as the kind it is now (a person "
                + "as an individual or officer victim or an offender, an organization as any other victim), in any agency. "
                + "An edit that makes the name match another is a 409, as on create.");

        names.MapPut("/{id:guid}/organization", SaveOrganizationAsync).Produces<NameDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save an organization's type and closed date (requires the lock while someone else may hold it)")
            .WithDescription("Roadmap 1.13: both are replaced, so one left out is cleared; PUT /names/{id} never changes them. Refused "
                + "(422) on a person. With checkOrganizationFields, clearing a type the agency requires is a 400 on organizationType.");
        names.MapGet("/organization-types", (ISender sender, CancellationToken ct) => sender.Send(new GetOrganizationTypesQuery(), ct))
            .WithSummary("The organization types, with their fixed labels")
            .WithDescription("Roadmap 1.13, D2: fixed codes and labels, the same in every agency. organizationType on a name, a create, "
                + "a save and the list's filter is one of these codes.");
        names.MapGet("/organization-contact-roles", (ISender sender, CancellationToken ct) => sender.Send(new GetOrganizationContactRolesQuery(), ct))
            .WithSummary("The roles an organization's contact may hold, with their fixed labels and the types that may hold each")
            .WithDescription("Roadmap 1.13, D11 and D12: fixed codes and labels, the same in every agency. role on a contact is one of these "
                + "codes. organizationTypes lists the organization types that may hold the role, or is null when any organization may, "
                + "its type recorded or not; a save in another role is a 422 name.organization.contact-role.");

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

    private static Task<PagedResult<NameDto>> ListAsync([AsParameters] NameListParameters parameters, ISender sender, CancellationToken ct) =>
        PageAsync(parameters, parameters.ToCriteria(), sender, ct);

    private static async Task<PagedResult<NameDto>> PageAsync(
        NameListParameters parameters, NameSearchCriteria criteria, ISender sender, CancellationToken ct)
    {
        var page = await sender.Send(new GetNamesPageQuery(
            criteria,
            parameters.Sort ?? NameListSortFields.RecordNumber,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);
        return page with { Items = page.Items.Select(MaskSsn).ToList() };
    }

    private static Task<PagedResult<NameDto>> SearchAsync(NameSearchRequest search, ISender sender, CancellationToken ct) =>
        PageAsync(search.ToParameters(), search.ToParameters().ToCriteria() with
        {
            DriversLicenseNumber = string.IsNullOrWhiteSpace(search.DriversLicenseNumber) ? null : search.DriversLicenseNumber.Trim(),
            DriversLicenseStateId = search.DriversLicenseStateId,
            IdentifierValue = string.IsNullOrWhiteSpace(search.IdentifierValue) ? null : search.IdentifierValue.Trim(),
        }, sender, ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameByIdQuery(id), ct) is { } name
            ? TypedResults.Ok(MaskSsn(name))
            : ApiProblems.NotFound("name", "jurisdiction");

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameByRecordNumberQuery(recordNumber), ct) is { } name
            ? TypedResults.Ok(MaskSsn(name))
            : ApiProblems.NotFound("name", "jurisdiction");

    private static async Task<IResult> GetLastReportAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameLastReportQuery(id), ct) is { } last
            ? TypedResults.Ok(last)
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
        if (request.SocialSecurityNumberProposalId is { } proposalId)
        {
            // Applying a proposed update's SSN (1.25 PR 12a): its masked value, as the proposals answer it, and its id
            // take its number, which never leaves the server in full. Asked first, so a proposal whose last four digits
            // are the stored number's is not mistaken for keeping that number. Only a proposal waiting on this name,
            // read under the caller's own name.read; anything else is refused on the field, never quietly dropped.
            var proposed = await ProposedSsnAsync(id, proposalId, command.SocialSecurityNumber, sender, ct);
            if (proposed is null)
                return ApiProblems.Invalid(nameof(UpdateNameRequest.SocialSecurityNumber),
                    "Send the proposed update's SSN as its proposed updates show it, masked, for a proposal waiting on this name.");

            command = command with { SocialSecurityNumber = proposed };
        }
        else if (command.SocialSecurityNumber is { } sent && sent.StartsWith(MaskedSsnPrefix, StringComparison.Ordinal))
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
        }

        return await ChangeAsync(command, id, sender, users, user, ct);
    }

    /// <summary>
    /// The SSN of the proposed update <paramref name="proposalId"/>, when it is waiting on name <paramref name="id"/>
    /// (or a name merged into it) and <paramref name="sent"/> is its masked value; otherwise null. A role that may save
    /// names but not read them reads no proposals, so gets null.
    /// </summary>
    private static async Task<string?> ProposedSsnAsync(Guid id, Guid proposalId, string? sent, ISender sender, CancellationToken ct)
    {
        IReadOnlyList<NameProposedUpdateDto> proposals;
        try
        {
            proposals = await sender.Send(new GetNameProposedUpdatesQuery(id), ct);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return proposals.FirstOrDefault(p => p.Id == proposalId)?.Values.SocialSecurityNumber is { Length: > 0 } ssn
               && sent is not null && SsnMask.Mask(ssn) == sent
            ? ssn
            : null;
    }

    private static Task<IResult> SaveOrganizationAsync(
        Guid id, SaveOrganizationDetailsRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(request.ToCommand(id), id, sender, users, user, ct);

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
/// The Names list's filters, sort and page as query string values for <c>GET /names</c>. Every one is optional. The
/// list's licence number filter is left out on purpose: an identifier never travels in a URL, where proxy logs and
/// browser history keep it. It is in the body of <c>POST /names/search</c> (<see cref="NameSearchRequest"/>), which a
/// client uses when a filter holds a name, a date of birth or a licence a person typed.
/// </summary>
/// <param name="NameType"><c>Person</c> or <c>Business</c>.</param>
/// <param name="NameContains">
/// A name as the search box matches one, ignoring case and accents: every word the start of a word of the last or
/// business, first or middle name or of an alias; words before a comma the surname (<c>Doe, J</c>); a date or a year
/// of birth beside the name; digits alone the record number; and with the agency's sounds-like setting on, a person
/// whose name sounds like it.
/// </param>
/// <param name="DateOfBirthFrom">Born on or after this date (<c>1990-01-01</c>).</param>
/// <param name="DateOfBirthTo">Born on or before this date.</param>
/// <param name="OrganizationType">Organizations of this type, one of <c>GET /names/organization-types</c> (roadmap 1.13).</param>
/// <param name="OrganizationTypeNotRecorded">Organizations whose type is not recorded: the list to classify, each row with the type
/// its name suggests (<c>suggestedOrganizationType</c>), which nothing saves until a person does.</param>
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
    int? PageSize = null,
    string? OrganizationType = null,
    bool? OrganizationTypeNotRecorded = null)
{
    public NameSearchCriteria ToCriteria() => new(
        NullIfBlank(NameType), NullIfBlank(NameContains), SexId, RaceId,
        DateOfBirthFrom?.ToDateTime(TimeOnly.MinValue), DateOfBirthTo?.ToDateTime(TimeOnly.MinValue),
        HeightInchesMin, HeightInchesMax, WeightLbsMin, WeightLbsMax,
        HairColorId, EyeColorId,
        OrganizationType: NullIfBlank(OrganizationType),
        OrganizationTypeNotRecorded: OrganizationTypeNotRecorded == true);

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// The body of <c>POST /names/search</c>: every filter of <see cref="NameListParameters"/>, under the same names, and the
/// licence number and state, which only a body carries (1.25 PR 12a). Every one is optional.
/// </summary>
/// <param name="DriversLicenseNumber">The licence number, matched whole as the Names list's filter matches it.</param>
/// <param name="DriversLicenseStateId">The licence's state, a picklist item.</param>
/// <param name="IdentifierValue">An organization's identifier (roadmap 1.13, D8: a federal employer identification, state
/// taxpayer, sales tax permit or license number, or any other identifier an organization holds): the organizations holding it,
/// its letters and digits matched exactly, of any type and issuer. A number written as a Social Security Number is a 400.
/// Only a body carries it.</param>
public sealed record NameSearchRequest(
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
    int? PageSize = null,
    string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    string? OrganizationType = null,
    bool? OrganizationTypeNotRecorded = null,
    string? IdentifierValue = null)
{
    public NameListParameters ToParameters() => new(
        NameType, NameContains, SexId, RaceId, DateOfBirthFrom, DateOfBirthTo, HeightInchesMin, HeightInchesMax,
        WeightLbsMin, WeightLbsMax, HairColorId, EyeColorId, Sort, Descending, Page, PageSize,
        OrganizationType, OrganizationTypeNotRecorded);

    /// <summary>Never prints the licence number, so the request is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(NameSearchRequest)} {{ NameType = {NameType} }}";
}
