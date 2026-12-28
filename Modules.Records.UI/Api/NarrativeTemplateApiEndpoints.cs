using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Narratives.Templates;

namespace Modules.Records.UI.Api;

/// <summary>
/// An agency's narrative templates over HTTP (roadmap 2.4): the administrator's list, add, change and switch on or off
/// (<c>admin.picklists</c>, as picklist items are managed), and the read a narrative editor makes to offer the templates
/// for a report's offense codes (<c>picklist.read</c>). Each endpoint sends one MediatR request and decides nothing: the
/// agency is the caller's own (the query filter), so another agency's template is a 404. A template's text is plain
/// text somebody typed; a client shows it as text.
/// <para>
/// Roadmap 3.11 (D32) gives the region, a role and a person theirs too: a role's are managed here beside the agency's, the
/// region's under <c>/region/narrative-templates</c> (<c>jurisdiction.settings</c>) and a person's own under
/// <c>/me/narrative-templates</c> (<c>records.write</c>: whoever writes narratives).
/// </para>
/// </summary>
public static class NarrativeTemplateApiEndpoints
{
    /// <summary>Said by each route that changes a template.</summary>
    private const string EditionRule = "edition is the one the change was made from: 400 without it, 409 concurrency when somebody saved the template in between. ";

    public static RouteGroupBuilder MapNarrativeTemplateApi(this RouteGroupBuilder api)
    {
        var templates = api.MapGroup("/narrative-templates").WithTags("Narrative templates");

        templates.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetNarrativeTemplatesQuery(), ct))
            .Produces<IReadOnlyList<NarrativeTemplateDto>>()
            .WithSummary("Every narrative template of the agency and of its roles, switched-off ones too, and those its region offers")
            .WithDescription("Needs admin.picklists. Each has a name, the NIBRS offense codes it is offered for (none: every report) and its text. from says whose it is: "
                + "Agency, Role (role is the role's key, roleName its name) or Region, whose templates the agency can hide and not change. hidden is true when the agency hides a "
                + "region's from its writers; hiddenForRoles lists the keys of the active roles that hide a region's or the agency's. roleRetired is true for a role's when the role is "
                + "retired: nobody is offered it, and a change is a 422 role-retired until the role is reinstated. What people keep for themselves is not listed.");

        templates.MapPost("/", async (SaveNarrativeTemplateRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToCommand(null), ct)))
            .Produces<NarrativeTemplateDto>(StatusCodes.Status201Created)
            .WithSummary("Add a narrative template")
            .WithDescription("Needs admin.picklists. role is the key of the role it is for; without it, it is for everybody in the agency. offenseCodes are the NIBRS offense codes an incident report can carry (at most 20, none for every report); text is 1 to 20,000 "
                + "characters of plain text: headings or prompts for the writer to replace, never facts of a record. An agency keeps at most 200, a role 50. "
                + "A key that is not a role of the agency is a 404, a retired role a 422 role-retired.");

        templates.MapPut("/{id:guid}", (Guid id, SaveNarrativeTemplateRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToCommand(id), ct))
            .Produces<NarrativeTemplateDto>()
            .WithSummary("Change a narrative template's name, offense codes and text")
            .WithDescription("Needs admin.picklists. The agency's own or one of a role's; who it is for never changes, so role is refused here. Narratives already written from it are "
                + "not changed. " + EditionRule + "Another agency's template is a 404, and so is the region's.");

        templates.MapPut("/{id:guid}/active", (Guid id, SetActiveRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new SetNarrativeTemplateActiveCommand(id, request.IsActive), ct))
            .Produces<NarrativeTemplateDto>()
            .WithSummary("Switch a narrative template off or on")
            .WithDescription("Needs admin.picklists. A template is never deleted; one switched off is no longer offered to writers. The region's is hidden instead.");

        templates.MapPut("/{id:guid}/hidden", async (Guid id, SetHiddenForRequest request, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new SetNarrativeTemplateHiddenCommand(id, request.Hidden, request.Role), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Hide a narrative template from the agency's writers or from one role, or show it again")
            .WithDescription("Needs admin.picklists. Without role, the agency hides a region's template; its own is switched off instead (400 under errors.Id). With role, the key of one of "
                + "the agency's roles, a region's or the agency's is hidden from its people: somebody with another role that does not hide it is still offered it. The template itself does not change.");

        templates.MapGet("/roles", (ISender sender, CancellationToken ct) => sender.Send(new GetNarrativeTemplateRolesQuery(), ct))
            .Produces<IReadOnlyList<NarrativeTemplateRoleDto>>()
            .WithSummary("The agency's active roles, by key and name, a template can be for or be hidden from")
            .WithDescription("Needs admin.picklists. What a role grants is not said: that is GET /roles, with admin.roles.");

        templates.MapGet("/for-report", ([FromQuery(Name = "offenseCode")] string[]? offenseCode, ISender sender, CancellationToken ct) =>
                sender.Send(new GetNarrativeTemplatesForReportQuery(offenseCode ?? []), ct))
            .Produces<IReadOnlyList<NarrativeTemplateChoiceDto>>()
            .WithSummary("The templates to offer for a new narrative on a report with these offense codes")
            .WithDescription("Needs picklist.read. Active templates that list no code, and those that list one of the offenseCode values (repeat the "
                + "parameter, at most 50). The codes are matched as sent: the answer names no record. from says whose each is, and they come in that order: User (the caller's own, while "
                + "the agency lets people keep them), Role (of every role the caller holds; roleName says which), Agency, Region. One hidden from the caller by the agency, by every "
                + "role they hold or by themselves is left out.");

        MapRegion(api.MapGroup("/region/narrative-templates").WithTags("Region"));
        MapMine(api.MapGroup("/me/narrative-templates").WithTags("Narrative templates"));
        return templates;
    }

    /// <summary>The templates a region gives its agencies (roadmap 3.11, D32), held by a jurisdiction administrator as its settings are.</summary>
    private static void MapRegion(RouteGroupBuilder templates)
    {
        templates.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetRegionNarrativeTemplatesQuery(), ct))
            .Produces<IReadOnlyList<RegionNarrativeTemplateDto>>()
            .WithSummary("Every narrative template of the region, switched-off ones too")
            .WithDescription("Needs jurisdiction.settings. hiddenBy names the active agencies that hide each from their writers; what their roles and people hide is not said.");

        templates.MapPost("/", async (SaveTemplateRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToRegionCommand(null), ct)))
            .Produces<RegionNarrativeTemplateDto>(StatusCodes.Status201Created)
            .WithSummary("Add a narrative template for every agency of the region")
            .WithDescription("Needs jurisdiction.settings. The rules are those of an agency's own; a region keeps at most 100. Every agency's writers are offered it at once, until their "
                + "agency hides it. Audited, for every agency of the region to see.");

        templates.MapPut("/{id:guid}", (Guid id, SaveTemplateRequest request, ISender sender, CancellationToken ct) => sender.Send(request.ToRegionCommand(id), ct))
            .Produces<RegionNarrativeTemplateDto>()
            .WithSummary("Change a narrative template of the region")
            .WithDescription("Needs jurisdiction.settings. Every agency offers it as it now is; narratives already written from it are not changed. " + EditionRule
                + "Audited, for every agency to see.");

        templates.MapPut("/{id:guid}/active", (Guid id, SetActiveRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new SetRegionNarrativeTemplateActiveCommand(id, request.IsActive), ct))
            .Produces<RegionNarrativeTemplateDto>()
            .WithSummary("Switch a narrative template of the region off or on")
            .WithDescription("Needs jurisdiction.settings. It is never deleted. Which agencies hide it is kept while it is off. Audited, for every agency to see.");
    }

    /// <summary>A person's own templates and which of the others they hide from themselves (roadmap 3.11, D32). No request names a user.</summary>
    private static void MapMine(RouteGroupBuilder templates)
    {
        templates.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetMyNarrativeTemplatesQuery(), ct))
            .Produces<MyNarrativeTemplatesDto>()
            .WithSummary("The signed-in user's own narrative templates, and the others they are offered")
            .WithDescription("Needs records.write. from is User for their own, which nobody else can read; the others are the active ones of their roles, their agency and its region, with "
                + "hidden true for those they took off their own list, and are left out for somebody without picklist.read. ownAllowed is false where the agency lets nobody keep their own (setting OwnNarrativeTemplates): theirs are "
                + "still listed, and offered to nobody. canSave is false for the shared demo account.");

        templates.MapPost("/", async (SaveTemplateRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToOwnCommand(null), ct)))
            .Produces<MyNarrativeTemplateDto>(StatusCodes.Status201Created)
            .WithSummary("Add a narrative template of one's own")
            .WithDescription("Needs records.write. The rules are those of an agency's; a person keeps at most 50, the same ones in every agency they work in. "
                + "422 narrative-template.own-not-allowed where the agency lets nobody keep their own, own-settings.shared-demo-account for the shared demo account.");

        templates.MapPut("/{id:guid}", (Guid id, SaveTemplateRequest request, ISender sender, CancellationToken ct) => sender.Send(request.ToOwnCommand(id), ct))
            .Produces<MyNarrativeTemplateDto>()
            .WithSummary("Change a narrative template of one's own")
            .WithDescription("Needs records.write. Refused as adding one is. " + EditionRule + "Anybody else's template is a 404.");

        templates.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteMyNarrativeTemplateCommand(id), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a narrative template of one's own for good")
            .WithDescription("Needs records.write. Also where the agency no longer lets people keep their own. Narratives already written from it are not changed.");

        templates.MapPut("/{id:guid}/hidden", async (Guid id, SetHiddenRequest request, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new HideNarrativeTemplateFromMeCommand(id, request.Hidden), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a narrative template of the region's, the agency's or a role's off one's own list, or put it back")
            .WithDescription("Needs records.write. Nobody else's list changes. One the caller does not have, or their own, is a 404.");
    }

    /// <summary>The body of <c>POST</c> and <c>PUT /narrative-templates</c>; a change names the edition it was made from.</summary>
    /// <param name="Kind">The kind of narrative the template starts, by the code (<c>value</c>) of an item of the Narrative Kind list; left out, none.</param>
    public sealed record SaveNarrativeTemplateRequest(
        string? Name, IReadOnlyList<string>? OffenseCodes, string? Text, string? Role = null, long? Edition = null, string? Kind = null)
    {
        public SaveNarrativeTemplateCommand ToCommand(Guid? id) => new(id, Name ?? string.Empty, OffenseCodes ?? [], Text ?? string.Empty, Role, Edition, Kind);
    }

    /// <summary>The body of a save of a region's template or of one's own; a change names the edition it was made from.</summary>
    /// <param name="Kind">The kind of narrative the template starts, by the code (<c>value</c>) of an item of the Narrative Kind list; left out, none.</param>
    public sealed record SaveTemplateRequest(string? Name, IReadOnlyList<string>? OffenseCodes, string? Text, long? Edition = null, string? Kind = null)
    {
        public SaveRegionNarrativeTemplateCommand ToRegionCommand(Guid? id) => new(id, Name ?? string.Empty, OffenseCodes ?? [], Text ?? string.Empty, Edition, Kind);

        public SaveMyNarrativeTemplateCommand ToOwnCommand(Guid? id) => new(id, Name ?? string.Empty, OffenseCodes ?? [], Text ?? string.Empty, Edition, Kind);
    }

    /// <summary>The body of <c>PUT /narrative-templates/{id}/hidden</c>.</summary>
    public sealed record SetHiddenForRequest([property: JsonRequired] bool Hidden, string? Role = null);

    /// <summary>The body of <c>PUT /me/narrative-templates/{id}/hidden</c>.</summary>
    public sealed record SetHiddenRequest([property: JsonRequired] bool Hidden);

    /// <summary>The body of <c>PUT /narrative-templates/{id}/active</c>.</summary>
    public sealed record SetActiveRequest([property: JsonRequired] bool IsActive);
}
