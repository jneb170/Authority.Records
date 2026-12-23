using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Picklists.Commands.ActivatePicklistItem;
using Modules.Records.Application.Picklists.Commands.AddMissingPicklistDefaults;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Application.Picklists.Commands.ImportNcicCodeTable;
using Modules.Records.Application.Picklists.Commands.SetPicklistSetting;
using Modules.Records.Application.Picklists.Queries.GetPicklistLists;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Picklists.Region;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's picklists as an administrator keeps them (roadmap 1.25 PR 14, slice G; the Picklists screen since classic
/// retirement B5): the picklist types with their names and groups, a list with its inactive items,
/// adding an item, its label and place, switching it off and on, whether the record pages require a value, adding
/// the default items it lacks, and loading an NCIC code table. Each route sends the request the classic Picklists page sent, so its permission (<c>admin.picklists</c>,
/// <c>admin.code-tables</c> for the NCIC table), validation and audit apply unchanged. An item is the caller's agency's:
/// another agency's, in the same jurisdiction or not, is a 404. The lookups under <c>/picklists</c> stay the pickers'.
/// </summary>
public static class PicklistAdminApiEndpoints
{
    public static RouteGroupBuilder MapPicklistAdminApi(this RouteGroupBuilder api)
    {
        var lists = api.MapGroup("/admin/picklists").WithTags("Picklist administration");

        lists.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetPicklistListsQuery(), ct))
            .Produces<IReadOnlyList<PicklistListDto>>()
            .WithSummary("Every picklist type, with its name, description and group, as the Picklists screen lists them")
            .WithDescription("In group order, then by name. ncicTable names the NCIC code table that can be loaded into the list "
                + "(POST /admin/picklists/{type}/ncic-import), or is null. fromRegion says the agency's region publishes the list, regionLocked that it has locked its items. missingDefaults "
                + "holds the default items the agency's list lacks and can be given (POST /admin/picklists/{type}/missing-defaults). Needs picklist.read, as the lookups do.");

        lists.MapGet("/{type}/items", (string type, ISender sender, CancellationToken ct) =>
                sender.Send(new GetPicklistItemsQuery(type, ActiveOnly: false), ct))
            .Produces<IReadOnlyList<PicklistItemDto>>()
            .WithSummary("Every item in one of the agency's picklists, inactive ones included, in display order")
            .WithDescription("As the Picklists screen lists them. A list the agency has never used gets the system defaults first. "
                + "Needs picklist.read, as the lookups do.");

        lists.MapGet("/{type}/region", async (string type, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetAgencyRegionPicklistQuery(type), ct) is { } region ? TypedResults.Ok(region) : ApiProblems.NotFound("picklist"))
            .Produces<AgencyRegionPicklistDto>()
            .WithSummary("What the agency's region gave this picklist, and whether the region has locked it")
            .WithDescription("published is false where the region publishes no such list, and items is then empty. Each item is one the region gave, by the agency's item id: label and isActive are the "
                + "region's, which the agency's own may differ from; ownLabel is the agency's label a lock keeps out of use, back when it is lifted. While locked is true, adding, "
                + "changing, switching on or off an item of the list is a 422 with the code picklist.region-locked. Needs picklist.read, as the lookups do.");

        lists.MapPost("/{type}/items", async (string type, CreatePicklistItemRequest body, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, new CreatedIdResponse(await sender.Send(body.ToCommand(type), ct))))
            .Produces<CreatedIdResponse>(StatusCodes.Status201Created)
            .WithSummary("Add an item to one of the agency's picklists")
            .WithDescription("value is the code stored on records (at most 100 characters, unique in the list: one already there, "
                + "active or not, is a 422), label what the pickers show (at most 200). A type that is not a picklist is a 400 under "
                + "errors.PicklistType. Needs admin.picklists; audited.");

        lists.MapPut("/{type}/setting", async (string type, SetPicklistSettingRequest body, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new SetPicklistSettingCommand(type, body.IsRequired), ct);
                    return TypedResults.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Make a value from this picklist required, or optional, on the record pages that use it")
            .WithDescription("GET /picklists/{type}/setting reads it. Needs admin.picklists; audited.");

        lists.MapPost("/{type}/ncic-import", (string type, ISender sender, CancellationToken ct) =>
                sender.Send(new ImportNcicCodeTableCommand(type), ct))
            .Produces<NcicCodeTableImportResult>()
            .WithSummary("Load the NCIC code table into one of the agency's picklists")
            .WithDescription("The table is built in, so nothing is uploaded. Every NCIC code the list does not hold, active or not, is "
                + "added after the existing items; nothing is removed or relabelled, so repeating it adds nothing. notInTable lists the "
                + "list's codes NCIC does not have, for review. A list with no NCIC table is a 400. Needs admin.code-tables; audited.");

        lists.MapPost("/{type}/missing-defaults", (string type, ISender sender, CancellationToken ct) =>
                sender.Send(new AddMissingPicklistDefaultsCommand(type), ct))
            .Produces<AddMissingPicklistDefaultsResult>()
            .WithSummary("Add the default items one of the agency's picklists lacks")
            .WithDescription("Those GET /admin/picklists names in missingDefaults, after the existing items. An item the list has, switched off or not, "
                + "is left as it is, so repeating it adds nothing. For ArrestType; any other list is a 400 under errors.PicklistType. One the region has "
                + "locked is a 422 with the code picklist.region-locked. Needs admin.picklists; audited.");

        var items = api.MapGroup("/admin/picklist-items").WithTags("Picklist administration");

        items.MapPut("/{id:guid}", async (Guid id, UpdatePicklistItemRequest body, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(body.ToCommand(id), ct);
                    return TypedResults.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Change a picklist item's label and its place in the list")
            .WithDescription("Its code never changes: the records that hold it keep it. Needs admin.picklists; audited.");

        items.MapPost("/{id:guid}/activate", async (Guid id, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new ActivatePicklistItemCommand(id), ct);
                    return TypedResults.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Switch a picklist item on, so the pickers offer it again")
            .WithDescription("Needs admin.picklists; audited.");

        items.MapPost("/{id:guid}/deactivate", async (Guid id, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new DeactivatePicklistItemCommand(id), ct);
                    return TypedResults.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Switch a picklist item off: the pickers stop offering it, and the records that hold it keep it")
            .WithDescription("Items are never deleted. Needs admin.picklists; audited.");

        return lists;
    }
}
