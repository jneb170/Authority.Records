using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.UI.Api;

/// <summary>
/// Protection orders (roadmap 1.18, <c>Documents/specs/1.18-protection-orders.md</c>) over HTTP: list and filter by
/// status, read by id or record number, the confidential details apart, the orders on a person's name record, enter,
/// correct under the record lock, delete and restore, and the order's history (service, court modifications, expiry
/// changes, custody notices, termination, related orders, the incident and arrest it arose from). Each endpoint sends
/// the application's own request, so permissions, validation, the state's rules, the demo quota, the audit and lock
/// ownership are the server's.
/// </summary>
/// <remarks>
/// <para>An order is its agency's only: another agency's order or a deleted one is a 404. With the module switched off
/// the module's permissions are gone, so every route answers 403 as for a role without them (the API skill, "A switched-off
/// module").</para>
/// <para>Nothing about a person travels in a URL: the list filters by record number or the court's case number
/// (<c>search</c>), a name id, a type, dates and status, never a person's name.</para>
/// <para>The order's enumerations are strings (<see cref="AddJsonConverters"/>): they reach the API first here.</para>
/// <para>The request bodies live here, not in <c>ApiContracts.cs</c>, so this item does not edit the API track's shared
/// contracts file.</para>
/// </remarks>
public static class ProtectionOrderApiEndpoints
{
    public static RouteGroupBuilder MapProtectionOrderApi(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/protection-orders").WithTags("Protection orders");

        orders.MapGet("/", ListAsync).Produces<PagedResult<ProtectionOrderListItemDto>>()
            .WithSummary("One page of the agency's protection orders, filtered and sorted")
            .WithDescription("Every filter is optional. status may be given more than once (any of them), worked out on today's date in "
                + "the agency's calendar. search matches the record number or the court's case number, ignoring case. nameId lists the "
                + "orders naming that person on either side. served=false lists the orders not served as they now stand. sort is expires (the default), issued, received or num. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        orders.MapGet("/options", GetOptionsAsync).Produces<ProtectionOrderOptionsDto>()
            .WithSummary("The lists an order form offers the agency (types for its state, conditions, relationships, service methods) and the expiring-soon window");
        orders.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<ProtectionOrderDto>()
            .WithSummary("One protection order, without its confidential details")
            .WithDescription("status and statusSentence are worked out from the facts and today's date in the agency's calendar. The "
                + "restrained person's address is withheld (restrainedAddressWithheld) when it is a protected person's, and a place of "
                + "service that names a protected address is withheld (placeWithheld): both are read with the confidential details. "
                + "linkedIncident and linkedArrest are null when none is recorded or your roles may not read that kind of record.");
        orders.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<ProtectionOrderDto>()
            .WithSummary("One protection order by its record number");
        orders.MapGet("/{id:guid}/confidential", GetConfidentialAsync).Produces<ProtectionOrderConfidentialDetailsDto>()
            .WithSummary("The order's confidential details: the protected people's contact details and the protected places' descriptions")
            .WithDescription("Needs protection-order.confidential. Each read is its own audit entry.");
        orders.MapPut("/{id:guid}/confidential", SaveConfidentialAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the confidential details (requires the lock while someone else may hold it)")
            .WithDescription("Needs protection-order.confidential and protection-order.write. Replaces every contact and description: "
                + "both lists are required (send [] to clear one; a list left out is a 400, so a misspelt body clears nothing). Each contact names a protected party of the order, each description a place of the order. "
                + "Not checked against the order's version: the details are kept apart from the order's facts.");

        // One 201 schema: a second .Produces for the same status would replace it in the document, and the React types
        // would lack the new order's id.
        orders.MapPost("/", CreateAsync).Produces<CreateProtectionOrderResult>(StatusCodes.Status201Created)
            .WithSummary("Enter a protection order (201 with its id, record number and the state rule's advisories)")
            .WithDescription("details.typeId is an item of the agency's ProtectionOrderType picklist offered for its state; the parties' "
                + "nameIds are names in the jurisdiction. The confidential details are saved afterwards with PUT .../confidential. "
                + "Advisories are things to check, never a refusal. A role that may enter orders but not read them gets { recordNumber } "
                + "only, with no id or advisories.");
        orders.MapPut("/{id:guid}", SaveAsync).Produces<ProtectionOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Correct the order's facts, parties, conditions and places (requires the lock while someone else may hold it); 200 with the order")
            .WithDescription("Replaces every field in details; a field left out is cleared. Keeps the expiry (POST .../expiry changes it) and "
                + "every confidential detail of a party or place that remains (name it by partyId or placeId). A party cannot become another "
                + "person. expectedVersion is the version you read; a save over a newer one is a 409 (concurrency). A role that may "
                + "correct orders but not read them gets a 204.");
        orders.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete an order entered in error, with the reason (it can be restored)")
            .WithDescription("Refused while another user is editing it. It leaves every list and name record.");
        orders.MapPost("/{id:guid}/restore", RestoreAsync).Produces<ProtectionOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted order; 200 with the order");

        orders.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The order's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        orders.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the order's edit lock")
            .WithDescription("Needs protection-order.write or protection-order.serve.");
        orders.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        orders.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        orders.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the order, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may correct orders.");

        orders.MapPost("/{id:guid}/service", RecordServiceAsync).Produces<ProtectionOrderEntryResponse>(StatusCodes.Status201Created)
            .WithSummary("Record that the order was served, or an attempt to serve it; 201 with the entry's id")
            .WithDescription("Needs protection-order.serve. entry.modificationId names the court modification served; null is the original "
                + "order. entry.servedByUserId is a user of the agency (you, usually), or servedByText names another agency or person. "
                + "Refused only while another user is editing the order.");
        orders.MapPost("/{id:guid}/service/{entryId:guid}/withdraw", WithdrawServiceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a service entry recorded in error, with the reason (it stays on the order, marked)");
        orders.MapPost("/{id:guid}/modifications", RecordModificationAsync).Produces<ProtectionOrderEntryResponse>(StatusCodes.Status201Created)
            .WithSummary("Record a court modification of the order; 201 with its id")
            .WithDescription("A modification changes the order's terms; correct the facts with PUT, and record its service as its own entry.");
        orders.MapPost("/{id:guid}/modifications/{modificationId:guid}/withdraw", WithdrawModificationAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a modification recorded in error, with the reason")
            .WithDescription("Refused while a service entry of that modification stands: withdraw it first.");
        orders.MapPost("/{id:guid}/expiry", ChangeExpiryAsync).Produces<IReadOnlyList<ProtectionOrderAdvisoryDto>>()
            .WithSummary("Change the order's expiry, with why and when the agency learned of it; 200 with the state rule's advisories")
            .WithDescription("The only way the expiry moves. Each change is kept in the order's history; a change recorded in error is "
                + "corrected by another change.");
        orders.MapPost("/{id:guid}/custody-notices", RecordCustodyNoticeAsync).Produces<ProtectionOrderEntryResponse>(StatusCodes.Status201Created)
            .WithSummary("Record that the restrained person was confined or released on a date; 201 with the notice's id")
            .WithDescription("Where the state's law moves an expiry for confinement, the order's advisories say so; the expiry itself changes "
                + "only through POST .../expiry.");
        orders.MapPost("/{id:guid}/custody-notices/{noticeId:guid}/withdraw", WithdrawCustodyNoticeAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a custody notice recorded in error, with the reason");
        orders.MapPost("/{id:guid}/terminations", TerminateAsync).Produces<ProtectionOrderEntryResponse>(StatusCodes.Status201Created)
            .WithSummary("Record how and from when the court ended the order; 201 with the termination's id")
            .WithDescription("One standing termination at a time. termination.supersedingOrderId names another order of the agency, only "
                + "when the order was superseded; one you cannot see is a 422.");
        orders.MapPost("/{id:guid}/terminations/{terminationId:guid}/withdraw", WithdrawTerminationAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a termination recorded in error, with the reason");
        orders.MapPost("/{id:guid}/related", LinkRelatedAsync).Produces<ProtectionOrderEntryResponse>(StatusCodes.Status201Created)
            .WithSummary("Link another order of the agency that bears on this one; 201 with the link's id")
            .WithDescription("link.otherOrderId is another order of the agency; one you cannot see is a 422. The other order shows the link "
                + "as incoming.");
        orders.MapDelete("/{id:guid}/related/{linkId:guid}", UnlinkRelatedAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove a link to another order");
        orders.MapPut("/{id:guid}/links", LinkRecordsAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Set the incident and the arrest the order arose from, either one or neither")
            .WithDescription("Replaces both links; one left out is cleared. Each is a record of the agency you may read; one that is not "
                + "there is a 422. Naming one of a kind your roles may not read is a 403, and its link, if any, is kept. A link to a record "
                + "the order does not show you (linkedIncident or linkedArrest null: restricted from you, or deleted) is kept whether you "
                + "send null or its id, and naming another record in its place is a 422.");

        var onName = api.MapGroup("/names/{id:guid}/protection-orders").WithTags("Protection orders");
        onName.MapGet("/", ListForNameAsync).Produces<IReadOnlyList<ProtectionOrderOnNameDto>>()
            .WithSummary("The agency's orders naming the person, for their name record: in force first, with their side of each")
            .WithDescription("Needs protection-order.read and name.read. Follows the person's merges. Nothing confidential. A name not in "
                + "your jurisdiction is a 404, as is a deleted one, unless you may see deleted names and orders name it.");

        return orders;
    }

    /// <summary>
    /// The order's enumerations as strings over HTTP, in reads, bodies and the OpenAPI document. They first reach the API
    /// here, so they may be strings from the start (the API skill, "Enums"); the domain, the audit trail and the outbox
    /// keep their own serialization.
    /// </summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderExpiryKind>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderPartyRole>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderSource>());
        options.Converters.Add(new JsonStringEnumConverter<BradyIndicator>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderPlaceKind>());
        options.Converters.Add(new JsonStringEnumConverter<DistanceUnit>());
        options.Converters.Add(new JsonStringEnumConverter<ConditionAppliesTo>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderStatus>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderStatusFilter>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderServiceOutcome>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderServiceState>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderExpiryChangeReason>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderCustodyKind>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderTerminationKind>());
        options.Converters.Add(new JsonStringEnumConverter<ProtectionOrderRelationKind>());
    }

    private const string GetRouteName = "api.v1.protection-orders.get";

    private static Task<PagedResult<ProtectionOrderListItemDto>> ListAsync(
        [AsParameters] ProtectionOrderListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetProtectionOrdersPageQuery(
            parameters.Status is { Length: > 0 } statuses ? statuses : null,
            parameters.TypeId,
            parameters.ReceivedFrom,
            parameters.NameId,
            parameters.IssuedFrom,
            parameters.IssuedTo,
            parameters.ReceivedFromDate,
            parameters.ReceivedToDate,
            string.IsNullOrWhiteSpace(parameters.Search) ? null : parameters.Search,
            parameters.Sort ?? ProtectionOrderSortFields.Expires,
            parameters.Descending ?? false,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize,
            parameters.Served), ct);

    private static Task<ProtectionOrderOptionsDto> GetOptionsAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new GetProtectionOrderOptionsQuery(), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetProtectionOrderByIdQuery(id), ct) is { } order ? TypedResults.Ok(order) : NotFound();

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetProtectionOrderByRecordNumberQuery(recordNumber), ct) is { } order ? TypedResults.Ok(order) : NotFound();

    private static async Task<IResult> GetConfidentialAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetProtectionOrderConfidentialDetailsQuery(id), ct) is { } details ? TypedResults.Ok(details) : NotFound();

    private static Task<IResult> SaveConfidentialAsync(
        Guid id, ProtectionOrderConfidentialDetailsRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(request.ToCommand(id), Locked(id, sender), sender, users, user, ct);

    private static async Task<IResult> CreateAsync(
        CreateProtectionOrderCommand command, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        CreateProtectionOrderResult result;
        try
        {
            result = await sender.Send(command, ct);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is { } referenced)
        {
            return referenced; // a party's name, named in the body, that is not in the jurisdiction
        }

        // A role that may enter orders but not read them gets the record number only, as the other areas answer.
        return await ReadAsync(result.Id, sender, ct) is not null
            ? TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = result.Id }), result)
            : TypedResults.Created((string?)null, new CreatedRecordResponse(result.RecordNumber));
    }

    private static Task<IResult> SaveAsync(
        Guid id, UpdateProtectionOrderRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> DeleteAsync(
        Guid id, [FromBody] ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteProtectionOrderCommand(id, request.Reason ?? string.Empty), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, () => sender.Send(new RestoreProtectionOrderCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireProtectionOrderLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewProtectionOrderLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseProtectionOrderLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(
        Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverProtectionOrderLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId),
            Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RecordServiceAsync(
        Guid id, RecordProtectionOrderServiceRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(new RecordProtectionOrderServiceCommand(id, request.Entry!), ct), sender, users, user, ct);

    private static Task<IResult> WithdrawServiceAsync(
        Guid id, Guid entryId, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new WithdrawProtectionOrderServiceCommand(id, entryId, request.Reason ?? string.Empty), ct),
            sender, users, user, ct);

    private static Task<IResult> RecordModificationAsync(
        Guid id, RecordProtectionOrderModificationRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(new RecordProtectionOrderModificationCommand(id, request.Modification!), ct), sender, users, user, ct);

    private static Task<IResult> WithdrawModificationAsync(
        Guid id, Guid modificationId, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new WithdrawProtectionOrderModificationCommand(id, modificationId, request.Reason ?? string.Empty), ct),
            sender, users, user, ct);

    private static Task<IResult> ChangeExpiryAsync(
        Guid id, ChangeProtectionOrderExpiryRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () => TypedResults.Ok(await sender.Send(new ChangeProtectionOrderExpiryCommand(id, request.Change!), ct)),
            sender, users, user, ct);

    private static Task<IResult> RecordCustodyNoticeAsync(
        Guid id, RecordProtectionOrderCustodyNoticeRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(new RecordProtectionOrderCustodyNoticeCommand(id, request.Notice!), ct), sender, users, user, ct);

    private static Task<IResult> WithdrawCustodyNoticeAsync(
        Guid id, Guid noticeId, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new WithdrawProtectionOrderCustodyNoticeCommand(id, noticeId, request.Reason ?? string.Empty), ct),
            sender, users, user, ct);

    private static Task<IResult> TerminateAsync(
        Guid id, TerminateProtectionOrderRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(new TerminateProtectionOrderCommand(id, request.Termination!), ct), sender, users, user, ct);

    private static Task<IResult> WithdrawTerminationAsync(
        Guid id, Guid terminationId, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new WithdrawProtectionOrderTerminationCommand(id, terminationId, request.Reason ?? string.Empty), ct),
            sender, users, user, ct);

    private static Task<IResult> LinkRelatedAsync(
        Guid id, LinkRelatedProtectionOrderRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(new LinkRelatedProtectionOrderCommand(id, request.Link!), ct), sender, users, user, ct);

    private static Task<IResult> UnlinkRelatedAsync(
        Guid id, Guid linkId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new UnlinkRelatedProtectionOrderCommand(id, linkId), ct), sender, users, user, ct);

    private static Task<IResult> LinkRecordsAsync(
        Guid id, LinkProtectionOrderRecordsRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new LinkProtectionOrderRecordsCommand(id, request.IncidentId, request.ArrestId), ct),
            sender, users, user, ct);

    /// <summary>
    /// The agency's orders naming that person (and the names merged into them). When there are none, the query itself
    /// tells a name that is not there (another jurisdiction's, deleted, or none) apart, null and a 404, without reading the
    /// name: a read here would add a View of the person to the access trail for every empty section (as for warrants).
    /// </summary>
    private static async Task<IResult> ListForNameAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetProtectionOrdersForNameQuery(id), ct) is { } orders
            ? TypedResults.Ok(orders)
            : ApiProblems.NotFound("name", "jurisdiction");

    /// <summary>
    /// The order read back after a write, or null when the caller's roles may write orders but not read them
    /// (agencies edit their roles).
    /// </summary>
    private static Task<ProtectionOrderDto?> ReadAsync(Guid id, ISender sender, CancellationToken ct) =>
        ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetProtectionOrderByIdQuery(id), ct));

    /// <summary>A save or a restore: 200 with the order read back (its advisories and new version), 204 when the caller may not read it.</summary>
    private static Task<IResult> ChangeAsync(
        Guid id, Func<Task> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () =>
        {
            await send();
            return await ReadAsync(id, sender, ct) is { } order ? TypedResults.Ok(order) : TypedResults.NoContent();
        }, sender, users, user, ct);

    /// <summary>A history entry recorded: 201 with its id. No route reads one entry: it is in the order's history.</summary>
    private static Task<IResult> EntryAsync(
        Guid id, Func<Task<Guid>> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () => TypedResults.Created((string?)null, new ProtectionOrderEntryResponse(await send())), sender, users, user, ct);

    private static Task<IResult> WithoutAnswerAsync(
        Guid id, Func<Task> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () =>
        {
            await send();
            return TypedResults.NoContent();
        }, sender, users, user, ct);

    /// <summary>
    /// Sends a write to the order: a lock refusal is the 409 naming the holder (<see cref="ApiRecordWrites.LockConflictAsync"/>),
    /// an entry id in the route that is not on the order (<see cref="ProtectionOrder.EntryNotFoundCode"/>) is a 404, as a
    /// child the route names under its parent is, and a record the body names that is not there a 422
    /// (<see cref="ReferencedRecord"/>). Any other refusal is mapped by <see cref="ApiProblems"/>.
    /// </summary>
    private static async Task<IResult> LockedAsync(
        Guid id, Func<Task<IResult>> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return await send();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, Locked(id, sender), sender, users, user, ct);
        }
        catch (DomainException ex) when (ex.Code == ProtectionOrder.EntryNotFoundCode)
        {
            return ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found", ex.Message);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
    }

    /// <summary>
    /// A record the body names that is not there (a party's name, outside the jurisdiction or gone): a 422, so a client
    /// does not take the route's order for gone. The route's own order not found stays the 404 <see cref="ApiProblems"/>
    /// gives it.
    /// </summary>
    private static IResult? ReferencedRecord(InvalidOperationException exception) =>
        RequestExceptionClassifier.NotFoundRecordType(exception.Message) == "protection order"
            ? null
            : ApiProblems.ForReferencedRecord(exception);

    private static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.ProtectionOrder, id, async ct =>
        await sender.Send(new GetProtectionOrderByIdQuery(id), ct) is { } order
            ? new LockState(order.IsLocked, order.LockedByUserId)
            : null);

    private static IResult NotFound() => ApiProblems.NotFound("protection order");
}

/// <summary>
/// The protection order list's filters, sort and page as query string values. Every one is optional. Nothing about a
/// person is a filter but their name id: search a person's name in the name index, then list by <paramref name="NameId"/>.
/// </summary>
/// <param name="Status">Any of these statuses, on today's date in the agency's calendar; repeat the parameter for more than one.</param>
/// <param name="TypeId">An item of the agency's ProtectionOrderType picklist.</param>
/// <param name="ReceivedFrom">Who the agency received the order from.</param>
/// <param name="NameId">Orders naming this person, on either side (a name id).</param>
/// <param name="IssuedFrom">Issued on or after this date.</param>
/// <param name="IssuedTo">Issued on or before this date.</param>
/// <param name="ReceivedFromDate">Received on or after this date.</param>
/// <param name="ReceivedToDate">Received on or before this date.</param>
/// <param name="Search">The record number or the court's case number, ignoring case.</param>
/// <param name="Served">True: served as the order now stands (its latest version); false: not served (nothing recorded, attempts only, or the latest modification not served).</param>
/// <param name="Sort">One of <see cref="ProtectionOrderSortFields"/>: expires (the default), issued, received, num.</param>
/// <param name="Descending">False (the default) puts the soonest expiry, or the oldest date, first.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record ProtectionOrderListParameters(
    ProtectionOrderStatusFilter[]? Status = null,
    Guid? TypeId = null,
    ProtectionOrderSource? ReceivedFrom = null,
    Guid? NameId = null,
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    DateOnly? ReceivedFromDate = null,
    DateOnly? ReceivedToDate = null,
    string? Search = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null,
    bool? Served = null);

/// <summary>Correcting an order: every field of its details (a field left out is cleared), and the version the edit began with.</summary>
public sealed record UpdateProtectionOrderRequest(ProtectionOrderDetails? Details, Guid? ExpectedVersion = null)
{
    public UpdateProtectionOrderCommand ToCommand(Guid id) => new(id, Details!, ExpectedVersion);
}

/// <summary>
/// The confidential details: every contact and description, each list required (send <c>[]</c> to clear one), so a body
/// that misspells or leaves out a list is a 400 rather than a save that wipes the details.
/// </summary>
public sealed record ProtectionOrderConfidentialDetailsRequest(
    IReadOnlyList<ProtectedContactInput>? Contacts, IReadOnlyList<ProtectedPlaceDescriptionInput>? Places)
{
    public UpdateProtectionOrderConfidentialDetailsCommand ToCommand(Guid id) => new(id, Contacts!, Places!);
}

/// <summary>A service entry or attempt, as the command takes it.</summary>
public sealed record RecordProtectionOrderServiceRequest(ProtectionOrderServiceInput? Entry);

/// <summary>A court modification, as the command takes it.</summary>
public sealed record RecordProtectionOrderModificationRequest(ProtectionOrderModificationInput? Modification);

/// <summary>An expiry change, as the command takes it.</summary>
public sealed record ChangeProtectionOrderExpiryRequest(ProtectionOrderExpiryChangeInput? Change);

/// <summary>A custody notice, as the command takes it.</summary>
public sealed record RecordProtectionOrderCustodyNoticeRequest(ProtectionOrderCustodyNoticeInput? Notice);

/// <summary>A termination, as the command takes it.</summary>
public sealed record TerminateProtectionOrderRequest(ProtectionOrderTerminationInput? Termination);

/// <summary>A link to another order of the agency, as the command takes it.</summary>
public sealed record LinkRelatedProtectionOrderRequest(ProtectionOrderRelatedOrderInput? Link);

/// <summary>The incident and the arrest the order arose from: both are replaced, and one left out is cleared.</summary>
public sealed record LinkProtectionOrderRecordsRequest(Guid? IncidentId, Guid? ArrestId);

/// <summary>The id of a history entry just recorded.</summary>
public sealed record ProtectionOrderEntryResponse(Guid Id);
