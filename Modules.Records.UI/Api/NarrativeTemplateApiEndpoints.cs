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
/// text an administrator typed; a client shows it as text.
/// </summary>
public static class NarrativeTemplateApiEndpoints
{
    public static RouteGroupBuilder MapNarrativeTemplateApi(this RouteGroupBuilder api)
    {
        var templates = api.MapGroup("/narrative-templates").WithTags("Narrative templates");

        templates.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetNarrativeTemplatesQuery(), ct))
            .Produces<IReadOnlyList<NarrativeTemplateDto>>()
            .WithSummary("Every narrative template of the agency, switched-off ones too")
            .WithDescription("Needs admin.picklists. Each has a name, the NIBRS offense codes it is offered for (none: every report) and its text.");

        templates.MapPost("/", async (SaveNarrativeTemplateRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToCommand(null), ct)))
            .Produces<NarrativeTemplateDto>(StatusCodes.Status201Created)
            .WithSummary("Add a narrative template")
            .WithDescription("Needs admin.picklists. offenseCodes are the NIBRS offense codes an incident report can carry (at most 20, none for every report); text is 1 to 20,000 "
                + "characters of plain text: headings or prompts for the writer to replace, never facts of a record. An agency keeps at most 200.");

        templates.MapPut("/{id:guid}", (Guid id, SaveNarrativeTemplateRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToCommand(id), ct))
            .Produces<NarrativeTemplateDto>()
            .WithSummary("Change a narrative template's name, offense codes and text")
            .WithDescription("Needs admin.picklists. Narratives already written from it are not changed. Another agency's template is a 404.");

        templates.MapPut("/{id:guid}/active", (Guid id, SetActiveRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new SetNarrativeTemplateActiveCommand(id, request.IsActive), ct))
            .Produces<NarrativeTemplateDto>()
            .WithSummary("Switch a narrative template off or on")
            .WithDescription("Needs admin.picklists. A template is never deleted; one switched off is no longer offered to writers.");

        templates.MapGet("/for-report", ([FromQuery(Name = "offenseCode")] string[]? offenseCode, ISender sender, CancellationToken ct) =>
                sender.Send(new GetNarrativeTemplatesForReportQuery(offenseCode ?? []), ct))
            .Produces<IReadOnlyList<NarrativeTemplateChoiceDto>>()
            .WithSummary("The templates to offer for a new narrative on a report with these offense codes")
            .WithDescription("Needs picklist.read. Active templates that list no code, and those that list one of the offenseCode values (repeat the "
                + "parameter, at most 50). The codes are matched as sent: the answer names no record.");

        return templates;
    }

    /// <summary>The body of <c>POST</c> and <c>PUT /narrative-templates</c>.</summary>
    public sealed record SaveNarrativeTemplateRequest(string? Name, IReadOnlyList<string>? OffenseCodes, string? Text)
    {
        public SaveNarrativeTemplateCommand ToCommand(Guid? id) => new(id, Name ?? string.Empty, OffenseCodes ?? [], Text ?? string.Empty);
    }

    /// <summary>The body of <c>PUT /narrative-templates/{id}/active</c>.</summary>
    public sealed record SetActiveRequest([property: JsonRequired] bool IsActive);
}
