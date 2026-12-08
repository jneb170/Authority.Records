using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.Evidence.Locations;

namespace Modules.Records.UI.Api;

/// <summary>
/// Property and evidence custody (roadmap 1.11, <c>Documents/specs/1.11-evidence-custody.md</c>, "HTTP API"). Thin over the
/// MediatR requests, which carry the permissions: reading the storage locations needs <c>evidence.read</c>, changing them and
/// seeding the evidence defaults <c>evidence.manage</c>. Another agency's location is not found (404). With the evidence module
/// switched off every route is refused (403, <c>module-switched-off</c>) and the data is kept. Later parts of 1.11 add the items,
/// their chains, holds, dispositions and audits here.
/// </summary>
public static class EvidenceApiEndpoints
{
    public static RouteGroupBuilder MapEvidenceApi(this RouteGroupBuilder api)
    {
        var locations = api.MapGroup("/evidence-locations").WithTags("Evidence");
        locations.MapGet("/", (bool? includeInactive, ISender sender, CancellationToken ct) =>
                sender.Send(new GetEvidenceLocationsQuery(includeInactive ?? false), ct))
            .WithSummary("The agency's evidence storage locations, parents before children")
            .WithDescription("Each level by its order, then code. depth is 0 at the top; labelBarcode is what the location's label "
                + "encodes (LOC: and the code). Inactive locations only with includeInactive=true.");
        locations.MapPost("/", async (CreateEvidenceLocationRequest body, ISender sender, CancellationToken ct) =>
            {
                var id = await sender.Send(new CreateEvidenceLocationCommand(
                    body.Code ?? "", body.Name ?? "", Required(body.Kind, "kind"), body.IsTemporary ?? false, body.Address,
                    body.SortOrder ?? 0, body.ParentId), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(id));
            })
            .WithSummary("Add a storage location, under a parent or at the top")
            .WithDescription("code: 1 to 20 letters, digits and dashes, stored upper-cased and unique among the agency's locations, active or not. An "
                + "address only for a facility. At most six levels.");
        locations.MapPut("/{id:guid}", async (Guid id, UpdateEvidenceLocationRequest body, ISender sender, CancellationToken ct) =>
                new VersionResponse(await sender.Send(new UpdateEvidenceLocationCommand(
                    id, body.Code ?? "", body.Name ?? "", Required(body.Kind, "kind"), Required(body.IsTemporary, "isTemporary"), body.Address,
                    Required(body.SortOrder, "sortOrder"), body.ExpectedVersion), ct)))
            .WithSummary("Change a storage location's code, name, kind, temporary flag, address or order")
            .WithDescription("Replaces every field but the parent: kind, isTemporary and sortOrder are required, and a missing address "
                + "clears it. Send back the version the list returned.");
        locations.MapPost("/{id:guid}/move", async (Guid id, MoveEvidenceLocationRequest body, ISender sender, CancellationToken ct) =>
                new VersionResponse(await sender.Send(new MoveEvidenceLocationCommand(id, body.ParentId, body.ExpectedVersion), ct)))
            .WithSummary("Move a storage location, with the locations beneath it, under another or to the top")
            .WithDescription("A parentId of null moves it to the top. Refused while it or a location beneath it holds items.");
        locations.MapPost("/{id:guid}/deactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeactivateEvidenceLocationCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Deactivate a storage location (refused while it holds items or a location beneath it is active)");
        locations.MapPost("/{id:guid}/reactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ReactivateEvidenceLocationCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Reactivate a storage location (refused while the location above it is inactive)");

        api.MapPost("/evidence-defaults", (ISender sender, CancellationToken ct) => sender.Send(new SeedEvidenceDefaultsCommand(), ct))
            .WithTags("Evidence")
            .WithSummary("Give the agency the starter storage locations and the evidence picklists' default items it has none of");

        return locations;
    }

    // A value the body must carry: left out, it would bind as its default (the first kind) and be taken as given.
    private static T Required<T>(T? value, string field) where T : struct =>
        value ?? throw new ValidationException([new ValidationFailure(field, $"Give {field}.")]);
}
