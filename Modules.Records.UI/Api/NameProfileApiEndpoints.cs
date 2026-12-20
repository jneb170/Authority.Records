using System.Security.Claims;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Common.Text;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.ResolveNameProposedUpdate;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Api;

/// <summary>
/// A name's profile over HTTP (1.25 PR 12a, slice E): the repeating detail (aliases, other dates of birth, identifiers,
/// scars, marks and tattoos, addresses, e-mail addresses, employers, and an organization's contacts and people, roadmap
/// 1.13), the dated description, and the proposed updates
/// other records left on the name. Each route sends the request the name page's profile panel and proposed-updates
/// card send (<c>NameProfileService</c>, <c>NameService</c>), so the name's edit rules, the duplicate check on a state
/// identification number and the SSN refusal are the commands'.
/// </summary>
/// <remarks>
/// <para>A detail is added with <c>POST /names/{id}/{kind}</c>, corrected with <c>PUT /names/{id}/{kind}/{itemId}</c>
/// and removed with <c>DELETE /names/{id}/{kind}/{itemId}</c>. An add or correction answers the item's id and the
/// profile read back; adding one the name already has answers that one's id. An item id that is not on the name, or was
/// removed, is a 404, as the record is.</para>
/// <para>The name's lock: as for the name's own save, a name nobody is editing takes a detail without it, and one
/// another user is editing refuses it with the lock conflict (409 <c>record.lock.ownership</c>, naming the holder). The
/// profile panel offers its edits only while the user edits the name, so a client takes the lock first.</para>
/// <para>What the page fixes, the routes fix: no detail is recorded from a source report (the panel records none), and
/// a proposed update is marked applied only by a user who holds the name's lock, after saving its details through
/// <c>PUT /names/{id}</c>.</para>
/// </remarks>
internal static class NameProfileApiEndpoints
{
    public static RouteGroupBuilder MapNameProfileApi(this RouteGroupBuilder api)
    {
        var names = api.MapGroup("/names").WithTags("Names");

        names.MapGet("/{id:guid}/profile", GetProfileAsync).Produces<NameProfileDto>()
            .WithSummary("The name's aliases, other dates of birth, identifiers, scars, marks and tattoos, addresses, e-mail addresses, employers and dated description")
            .WithDescription("An address's text and record number are left out for a reader who may not read locations, and a source report "
                + "another agency's or another type's reader may not see shows its type only. organizations lists the parts the name "
                + "plays for organizations you may see (roadmap 1.13), each with its own recorder only for your agency's rows; an "
                + "organization's own contacts are never here (GET /names/{id}/people).");

        Item<NameAliasRequest>(names, "aliases", NameProfileItemKinds.Alias, "an alias",
            (id, itemId, r) => new SaveNameAliasCommand(id, itemId, r.AliasTypeId, r.LastOrBusinessName ?? string.Empty, r.FirstName, r.MiddleName,
                Dates: r.Dates),
            "fromDate and toDate are the dates the name was used (roadmap 1.13): a body carrying either replaces both, one carrying "
            + "neither keeps the stored dates.");
        Item<NameDateOfBirthRequest>(names, "dates-of-birth", NameProfileItemKinds.AdditionalDateOfBirth, "another date of birth",
            (id, itemId, r) => new SaveNameAdditionalDateOfBirthCommand(id, itemId, r.DateOfBirth ?? default));
        Item<NameIdentifierRequest>(names, "identifiers", NameProfileItemKinds.Identifier, "an identifier other than the name's own",
            (id, itemId, r) => new SaveNameIdentifierCommand(id, itemId, r.IdentifierTypeId ?? Guid.Empty, r.Value ?? string.Empty, r.IssuingAuthority,
                ReviewedMatchNameIds: r.ReviewedMatchNameIds, NotDuplicateReason: r.NotDuplicateReason),
            "A Social Security Number is refused: it goes in the name's own SSN field. A state identification number, and an "
            + "organization's identifier (roadmap 1.13), is checked for duplicates as a create is (409 name.possible-duplicate, then "
            + "send reviewedMatchNameIds and, when asked, notDuplicateReason).");
        Item<NameScarMarkTattooRequest>(names, "scars-marks-tattoos", NameProfileItemKinds.ScarMarkTattoo, "a scar, mark or tattoo",
            (id, itemId, r) => new SaveNameScarMarkTattooCommand(id, itemId, r.TypeId, r.BodyLocationId, r.Description ?? string.Empty));
        Item<NameAddressRequest>(names, "addresses", NameProfileItemKinds.Address, "an address",
            (id, itemId, r) => new SaveNameAddressCommand(id, itemId, r.LocationId ?? Guid.Empty, r.AddressTypeId, r.FromDate, r.ToDate,
                ReviewedMatchNameIds: r.ReviewedMatchNameIds, NotDuplicateReason: r.NotDuplicateReason),
            "The address is a location in the Master Location Index; choosing a new one needs location.read. An organization's "
            + "premises (an address of the Premises type) is checked for duplicates as a create is (roadmap 1.13): 409 "
            + "name.possible-duplicate, then send reviewedMatchNameIds and, when asked, notDuplicateReason.");
        Item<NameEmailRequest>(names, "emails", NameProfileItemKinds.Email, "an e-mail address",
            (id, itemId, r) => new SaveNameEmailCommand(id, itemId, r.Address ?? string.Empty));
        Item<NameEmployerRequest>(names, "employers", NameProfileItemKinds.Employer, "an employer",
            (id, itemId, r) => new SaveNameEmployerCommand(id, itemId, r.EmployerName ?? string.Empty, r.EmployerNameId, r.Occupation, r.FromDate, r.ToDate),
            "employerNameId links a business in the Master Name Index; choosing a new one needs name.read.");
        Item<NameOrganizationContactRequest>(names, "contacts", NameProfileItemKinds.OrganizationContact, "a contact to the organization",
            (id, itemId, r) => new SaveNameOrganizationContactCommand(id, itemId, r.ContactNameId ?? Guid.Empty, r.Role ?? string.Empty,
                r.FromDate, r.ToDate, r.Phone),
            "Organizations only (roadmap 1.13). contactNameId is a person or another organization in the Master Name Index; "
            + "choosing a new one needs name.read. role is one of Owner, Officer, Manager, Employee, KeyHolder, EmergencyContact, "
            + "RegisteredAgent or SecurityOrAlarm; a religious organization, nonprofit, school, other or unclassified one takes "
            + "only KeyHolder, EmergencyContact, SecurityOrAlarm and RegisteredAgent (422 name.organization.contact-role). The same "
            + "name in the same role with other dates or phone is refused (422 name.profile.duplicate): correct that row. phone is "
            + "the after-hours number when it differs from the contact's own. The profile answered never lists the organization's "
            + "contacts: read them with GET /names/{id}/people.");
        names.MapPost("/{id:guid}/contacts/{itemId:guid}/review", ReviewContactAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Mark an organization's contact reviewed today")
            .WithDescription("A contact is due for review the agency's OrganizationContactReviewMonths after it was last reviewed, "
                + "or recorded when never reviewed (roadmap 1.13). Under the organization's lock rules, as every detail.");
        names.MapGet("/{id:guid}/people", GetPeopleAsync).Produces<PagedResult<OrganizationPersonDto>>()
            .WithSummary("The organization's people: its contacts, current and past, then the names whose employer is it")
            .WithDescription("Roadmap 1.13. A name you may not see is left out with its row, and one merged into another record shows as that "
                + "record. A source report shows its type only when you may not see it, and not at all when its type is not yours to read "
                + "or the person is a victim with a pseudonym there. recordedByUserId is null for a contact another agency recorded, "
                + "and for every employer row. Employers are listed only for a business, financial institution, government body, "
                + "law enforcement agency or health care organization. An empty page for a person. "
                + $"page is 1-based; pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        names.MapPut("/{id:guid}/descriptors", RecordDescriptorsAsync).Produces<NameDescriptorsResponse>()
            .WithSummary("Record the name's description (height, weight, hair, eyes, skin tone) as of a date")
            .WithDescription("The newest entry is the name's current description; an older date is kept as history. entryId is null when nothing changed.");

        names.MapPost("/licence-scan", ReadLicenceAsync).Produces<DriversLicenseScanDto>()
            .WithSummary("Read a driver licence or ID card's barcode (AAMVA PDF417) to fill in a new name; nothing is saved")
            .WithDescription("The scanner's text in the body, never a URL. success false with an error when it cannot be read. The card's codes "
                + "come back as the agency's picklist items, and its names and address in ordinary case, as the page fills them in (the card "
                + "prints capitals). Needs name.write.");
        names.MapPost("/{id:guid}/licence-address", AddLicenceAddressAsync).Produces<LicenceAddressResponse>()
            .WithSummary("Add the address a scanned card printed to the name, from the card's issue date")
            .WithDescription("A location already in the index with that street, unit, city and ZIP is used; otherwise one is created "
                + "(locationCreated), so it needs location.read and location.write too. State and country are the agency's picklist items, as the scan answers them.");

        names.MapGet("/{id:guid}/proposed-updates", GetProposedUpdatesAsync).Produces<IReadOnlyList<NameProposedUpdateDto>>()
            .WithSummary("Details other records proposed for the name, waiting to be applied or dismissed, oldest first")
            .WithDescription("A proposed SSN is masked (***-**-1234). To apply it, send that masked value as the save's socialSecurityNumber "
                + "with the proposal's id as socialSecurityNumberProposalId.");
        api.MapPost("/name-proposed-updates/{proposalId:guid}/resolve", ResolveProposedUpdateAsync).Produces(StatusCodes.Status204NoContent)
            .WithTags("Names")
            .WithSummary("Mark a proposed update applied (its details saved through PUT /names/{id}, under the name's lock) or dismiss it");

        return api;
    }

    /// <summary>The add, correct and remove routes of one kind of detail.</summary>
    private static void Item<TRequest>(
        RouteGroupBuilder names, string route, string kind, string what, Func<Guid, Guid?, TRequest, IRequest<Guid>> command, string? more = null)
        where TRequest : class
    {
        names.MapPost($"/{{id:guid}}/{route}",
                (Guid id, TRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                    SaveItemAsync(command(id, null, request), id, sender, users, user, ct))
            .Produces<NameProfileItemResponse>()
            .WithSummary($"Add {what} to the name")
            .WithDescription("Answers the detail's id and the profile. A detail the name already has is not added again: its id comes back."
                + (more is null ? string.Empty : " " + more));
        names.MapPut($"/{{id:guid}}/{route}/{{itemId:guid}}",
                (Guid id, Guid itemId, TRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                    SaveItemAsync(command(id, itemId, request), id, sender, users, user, ct))
            .Produces<NameProfileItemResponse>()
            .WithSummary($"Correct {what} on the name")
            .WithDescription("Replaces every field of the detail. An item id that is not on the name, or was removed, is a 404."
                + (more is null ? string.Empty : " " + more));
        names.MapDelete($"/{{id:guid}}/{route}/{{itemId:guid}}",
                (Guid id, Guid itemId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                    WriteAsync(new RemoveNameProfileItemCommand(id, kind, itemId), id, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary($"Remove {what} from the name")
            .WithDescription("The detail is kept in the name's history as removed. Removing one already removed changes nothing.");
    }

    private static async Task<IResult> GetProfileAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNameProfileQuery(id), ct) is { } profile
            ? TypedResults.Ok(profile)
            : ApiProblems.NotFound("name", "jurisdiction");

    private static async Task<IResult> ReviewContactAsync(
        Guid id, Guid itemId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        await WriteAsync(c => sender.Send(new ReviewOrganizationContactCommand(id, itemId), c), id, sender, users, user, ct)
        ?? TypedResults.NoContent();

    private static async Task<IResult> GetPeopleAsync(Guid id, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetOrganizationPeopleQuery(id, page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct) is { } people
            ? TypedResults.Ok(people)
            : ApiProblems.NotFound("name", "jurisdiction");

    private static async Task<IResult> SaveItemAsync(
        IRequest<Guid> command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var itemId = Guid.Empty;
        if (await WriteAsync(async c => itemId = await sender.Send(command, c), id, sender, users, user, ct) is { } refused)
            return refused;

        return TypedResults.Ok(new NameProfileItemResponse(itemId, await ReadProfileAsync(id, sender, ct)));
    }

    private static async Task<IResult> RecordDescriptorsAsync(
        Guid id, NameDescriptorsRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        Guid? entryId = null;
        var command = new RecordNameDescriptorsCommand(id, request.EffectiveDate ?? default, request.HeightInches, request.WeightLbs,
            request.HairColorId, request.EyeColorId, request.SkinToneId);
        if (await WriteAsync(async c => entryId = await sender.Send(command, c), id, sender, users, user, ct) is { } refused)
            return refused;

        return TypedResults.Ok(new NameDescriptorsResponse(entryId, await ReadProfileAsync(id, sender, ct)));
    }

    private static async Task<DriversLicenseScanDto> ReadLicenceAsync(LicenceScanRequest request, ISender sender, CancellationToken ct)
    {
        var scan = await sender.Send(new ReadDriversLicenseScanQuery(request.Payload), ct);
        // Cased as the name form shows them when it fills itself in from the scan, so a client does not repeat the rules.
        return scan with
        {
            LastName = NameCaseConverter.ToNameCase(scan.LastName),
            FirstName = NameCaseConverter.ToNameCase(scan.FirstName),
            MiddleName = NameCaseConverter.ToNameCase(scan.MiddleName),
            Address = scan.Address is { } address
                ? address with
                {
                    Street1 = NameCaseConverter.ToNameCase(address.Street1),
                    Street2 = NameCaseConverter.ToNameCase(address.Street2),
                    City = NameCaseConverter.ToNameCase(address.City),
                }
                : null,
        };
    }

    private static async Task<IResult> AddLicenceAddressAsync(
        Guid id, LicenceAddressRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        AddLicenseAddressResult? result = null;
        var command = new AddLicenseAddressToNameCommand(id, request.Street1 ?? string.Empty, request.Street2, request.City ?? string.Empty,
            request.StateId, request.PostalCode, request.CountryId, request.AsOf);
        if (await WriteAsync(async c => result = await sender.Send(command, c), id, sender, users, user, ct) is { } refused)
            return refused;

        return TypedResults.Ok(new LicenceAddressResponse(result!.AddressId, result.LocationRecordNumber, result.LocationCreated,
            await ReadProfileAsync(id, sender, ct)));
    }

    private static async Task<IResult> GetProposedUpdatesAsync(Guid id, ISender sender, CancellationToken ct)
    {
        // The query answers an empty list for a name the caller cannot see; the API says 404.
        if (await sender.Send(new GetNameByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("name", "jurisdiction");

        var proposals = await sender.Send(new GetNameProposedUpdatesQuery(id), ct);
        return TypedResults.Ok(proposals.Select(MaskSsn).ToList());
    }

    private static async Task<IResult> ResolveProposedUpdateAsync(Guid proposalId, ResolveProposedUpdateRequest request, ISender sender, CancellationToken ct)
    {
        // A dismissal cannot be undone, so it is never what a body that says nothing gets.
        if (request.Applied is not { } applied)
            return ApiProblems.Invalid(nameof(ResolveProposedUpdateRequest.Applied),
                "Say whether the update was applied (true) or is dismissed (false).");

        try
        {
            await sender.Send(new ResolveNameProposedUpdateCommand(proposalId, applied), ct);
        }
        catch (InvalidOperationException ex) when (ex.Message == ResolveNameProposedUpdateHandler.NotFoundMessage)
        {
            // The route's own record, as a name not found is (the message is two words, which the classifier's
            // "Name record not found." pattern does not read as a record).
            return ApiProblems.NotFound("proposed update", "jurisdiction");
        }

        return TypedResults.NoContent();
    }


    /// <summary>A proposal as a response carries it: its SSN masked, as every name answer carries the name's own (issue #121).</summary>
    internal static NameProposedUpdateDto MaskSsn(NameProposedUpdateDto proposal) =>
        string.IsNullOrWhiteSpace(proposal.Values.SocialSecurityNumber)
            ? proposal with { Values = proposal.Values with { SocialSecurityNumber = null } }
            : proposal with { Values = proposal.Values with { SocialSecurityNumber = SsnMask.Mask(proposal.Values.SocialSecurityNumber) } };

    /// <summary>
    /// The 204 for a removal, or the refusal: the lock conflict with the holder for a lock refusal, and a 404 for an
    /// item that is not on the name.
    /// </summary>
    private static async Task<IResult> WriteAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        await WriteAsync(c => sender.Send(command, c), id, sender, users, user, ct) ?? TypedResults.NoContent();

    /// <summary>Runs a write; null when it went through, else the answer for its refusal (see the other overload).</summary>
    private static async Task<IResult?> WriteAsync(
        Func<CancellationToken, Task> write, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await write(ct);
            return null;
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, NameApiEndpoints.Locked(id, sender), sender, users, user, ct);
        }
        catch (DomainException ex) when (ex.Code == ProfileItemNotFoundCode)
        {
            return ApiProblems.NotFound("detail on this name", "name");
        }
        // A location in the body that is not there, or not the caller's to choose: the name is, so a 422, not a 404.
        catch (InvalidOperationException ex) when (RequestExceptionClassifier.IsNotFound(ex.Message)
                                                   && RequestExceptionClassifier.NotFoundRecordType(ex.Message) != "name"
                                                   && ApiProblems.ForReferencedRecord(ex) is not null)
        {
            return ApiProblems.ForReferencedRecord(ex)!;
        }
    }

    /// <summary>The domain's refusal of an item id that is not on the name, or was removed (<c>Name.Current</c>).</summary>
    private const string ProfileItemNotFoundCode = "name.profile.notfound";

    /// <summary>The profile after a write, or null for a role that may change names but not read them.</summary>
    private static Task<NameProfileDto?> ReadProfileAsync(Guid id, ISender sender, CancellationToken ct) =>
        ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetNameProfileQuery(id), ct));
}

/// <summary>A detail's id after an add or correction, and the name's profile read back (null for a role that may change names but not read them).</summary>
public sealed record NameProfileItemResponse(Guid ItemId, NameProfileDto? Profile);

/// <summary>The description entry recorded (null when nothing changed), and the profile read back.</summary>
public sealed record NameDescriptorsResponse(Guid? EntryId, NameProfileDto? Profile);

/// <summary>The scanner's text: the barcode's contents as the scanner types them.</summary>
public sealed record LicenceScanRequest(string? Payload)
{
    /// <summary>Never prints the scan, which holds the licence number and the person's details.</summary>
    public override string ToString() => $"{nameof(LicenceScanRequest)} {{ Length = {Payload?.Length ?? 0} }}";
}

/// <summary>The card's address, as the scan answered it (or as the user corrected it), and its issue date.</summary>
public sealed record LicenceAddressRequest(
    string? Street1,
    string? Street2,
    string? City,
    Guid? StateId,
    string? PostalCode,
    Guid? CountryId,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? AsOf = null)
{
    /// <summary>Never prints the address.</summary>
    public override string ToString() => nameof(LicenceAddressRequest);
}

/// <summary>The address added, the location it is at (created or found), and the name's profile read back.</summary>
public sealed record LicenceAddressResponse(Guid AddressId, long LocationRecordNumber, bool LocationCreated, NameProfileDto? Profile);

/// <summary>
/// An alias: a name the person or organization also goes by (for an organization, its legal name, a trade name or a name it
/// had before), and the dates it was used (roadmap 1.13, D6).
/// </summary>
/// <remarks>
/// A body that carries <c>fromDate</c> or <c>toDate</c>, even as null, replaces both dates (one left out or null is cleared); a
/// body that carries neither keeps the stored dates, so a client that knows nothing of them clears nothing.
/// </remarks>
public sealed record NameAliasRequest(Guid? AliasTypeId, string? LastOrBusinessName, string? FirstName = null, string? MiddleName = null)
{
    private readonly DateTime? _fromDate;
    private readonly DateTime? _toDate;
    private readonly bool _datesSent;

    /// <summary>The date the name was first used (<c>2019-03-01</c>), not after today in the agency's time zone.</summary>
    [JsonConverter(typeof(CalendarDateJsonConverter))]
    public DateTime? FromDate
    {
        get => _fromDate;
        init { _fromDate = value; _datesSent = true; }
    }

    /// <summary>The date it was last used, not before <c>fromDate</c>: a prior name ends on the day it was replaced.</summary>
    [JsonConverter(typeof(CalendarDateJsonConverter))]
    public DateTime? ToDate
    {
        get => _toDate;
        init { _toDate = value; _datesSent = true; }
    }

    /// <summary>Both dates when the body carried either, else null, which keeps the stored ones.</summary>
    [JsonIgnore]
    public AliasDates? Dates => _datesSent ? new AliasDates(_fromDate, _toDate) : null;
}

/// <summary>Another date of birth the person has given, besides the name's own.</summary>
public sealed record NameDateOfBirthRequest([property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? DateOfBirth)
{
    /// <summary>Never prints the date of birth, so the request is safe in a log or exception message.</summary>
    public override string ToString() => nameof(NameDateOfBirthRequest);
}

/// <summary>
/// An identifier other than the name's own fields (a state identification number, a second licence, a passport, an
/// organization's employer or tax number). A state identification number, or an organization's identifier (roadmap 1.13),
/// that matches another name is a 409 as on create; send the reviewed candidates and, when asked, a reason.
/// </summary>
public sealed record NameIdentifierRequest(
    Guid? IdentifierTypeId,
    string? Value,
    string? IssuingAuthority = null,
    IReadOnlyList<Guid>? ReviewedMatchNameIds = null,
    string? NotDuplicateReason = null)
{
    /// <summary>Never prints the identifier, so the request is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(NameIdentifierRequest)} {{ IdentifierTypeId = {IdentifierTypeId} }}";
}

/// <summary>A scar, mark or tattoo, and where it is.</summary>
public sealed record NameScarMarkTattooRequest(Guid? TypeId, Guid? BodyLocationId, string? Description);

/// <summary>
/// An address of the name: a location in the Master Location Index, with its type and when it applied. An organization's
/// premises that makes it match another organization is a 409 as on create; send the reviewed candidates and, when asked,
/// a reason.
/// </summary>
public sealed record NameAddressRequest(
    Guid? LocationId,
    Guid? AddressTypeId = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? FromDate = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? ToDate = null,
    IReadOnlyList<Guid>? ReviewedMatchNameIds = null,
    string? NotDuplicateReason = null);

/// <summary>An e-mail address.</summary>
public sealed record NameEmailRequest(string? Address)
{
    public override string ToString() => nameof(NameEmailRequest);
}

/// <summary>An employer: by name, or a business in the Master Name Index (<see cref="EmployerNameId"/>).</summary>
public sealed record NameEmployerRequest(
    string? EmployerName,
    Guid? EmployerNameId = null,
    string? Occupation = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? FromDate = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? ToDate = null);

/// <summary>
/// A contact of an organization (roadmap 1.13): a name in the Master Name Index, its role, the dates it held it, and the
/// after-hours phone when it differs from the name's own.
/// </summary>
public sealed record NameOrganizationContactRequest(
    Guid? ContactNameId,
    string? Role,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? FromDate = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? ToDate = null,
    string? Phone = null)
{
    /// <summary>Never prints the phone.</summary>
    public override string ToString() =>
        $"{nameof(NameOrganizationContactRequest)} {{ ContactNameId = {ContactNameId}, Role = {Role} }}";
}

/// <summary>The name's description as of <see cref="EffectiveDate"/>; at least one descriptor.</summary>
public sealed record NameDescriptorsRequest(
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? EffectiveDate,
    int? HeightInches = null,
    int? WeightLbs = null,
    Guid? HairColorId = null,
    Guid? EyeColorId = null,
    Guid? SkinToneId = null);

/// <summary><see cref="Applied"/> true: its details were saved through the name's save; false: dismiss it. Required.</summary>
public sealed record ResolveProposedUpdateRequest(bool? Applied);
