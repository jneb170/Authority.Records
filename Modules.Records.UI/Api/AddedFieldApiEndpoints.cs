using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Configurations.AddedFields;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The fields an agency adds to its incident reports, over HTTP (roadmap 4.11): the administrator's list, add, change, order, switch on
/// or off and delete, and the check a preview makes (<c>admin.config</c>). Definitions alone: no route here takes or answers what a
/// report holds. Each endpoint sends one MediatR request and decides nothing: the agency is the caller's own (the query filter), so
/// another agency's field is a 404. A name and a line of help are plain text somebody typed; a client shows them as text.
/// </summary>
public static class AddedFieldApiEndpoints
{
    private const string Needs = "Needs admin.config. 404 added-fields.unavailable for an agency that cannot add fields yet (every one but the demo's, until a public copy of a report can hold them). ";

    /// <summary>Said by each route that changes a field.</summary>
    private const string EditionRule = "edition is the one the change was made from: 400 without it, 409 concurrency when somebody changed the field in between. Another agency's field is a 404. ";

    private const string FieldRules = "recordType is Incident. name is 1 to 60 characters and help at most 200, on one line: never a person's name. kind is YesNo, Number, Date, IpAddress or ReferenceNumber. "
        + "aboutRole is the code of a role on a report that is switched on in the agency's list (roles in the answer of GET), when the answer tells something about the people in it; null for the event itself. "
        + "locked: only people allowed to change locked fields change its answer. restricted: only people allowed to see restricted fields see it. required (from now on) is a 400 with either. "
        + "A name the agency has already, switched on or off, case and spacing ignored, is a 400 under errors.Name; one the report has a field of its own for is a 422 added-field.built-in-name, "
        + "whose detail says which and where, until confirmBuiltInName is true. ";

    public static RouteGroupBuilder MapAddedFieldApi(this RouteGroupBuilder api)
    {
        var fields = api.MapGroup("/admin/added-fields").WithTags("Added fields");

        fields.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetAddedFieldsQuery(), ct))
            .Produces<AddedFieldsDto>()
            .WithSummary("Every field the agency added to its incident reports, in the order they show, switched-off ones too")
            .WithDescription(Needs + "No answer of any report is part of it. aboutRoleName is what the agency calls the role now; aboutRoleActive is false when the role has been switched off since. "
                + "roles are the agency's active roles on a report, for a field about a person. maxActive and maxFields are the most an agency has switched on, and in all.");

        fields.MapPost("/", async (SaveAddedFieldRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToCommand(null), ct)))
            .Produces<AddedFieldDto>(StatusCodes.Status201Created)
            .WithSummary("Add a field to the agency's incident reports, switched off")
            .WithDescription(Needs + FieldRules + "It is added after the others and shows on no report until it is switched on. Audited.");

        fields.MapPut("/order", (SetAddedFieldOrderRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new SetAddedFieldOrderCommand(request.FieldIds ?? []), ct))
            .Produces<AddedFieldsDto>()
            .WithSummary("Put the agency's fields in another order")
            .WithDescription(Needs + "fieldIds names every field of the agency once, switched-off ones too, in the order they should show; 409 concurrency when one was added or deleted since the list was read. "
                + "Audited, for the fields that moved.");

        fields.MapPost("/check", (CheckAddedFieldValueRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new CheckAddedFieldValueQuery(request.Kind, request.Value), ct))
            .Produces<AddedFieldCheckDto>()
            .WithSummary("Check what was typed into a field's preview, as an answer on a report is checked")
            .WithDescription(Needs + "A 200 whether or not the value is an answer: stored is the form it would be kept in, problem says what is wrong with it, and both are null when nothing was typed. 400 on Value for one longer than any answer (200 characters). "
                + "The value is kept nowhere, the audit log included.");

        fields.MapPut("/{id:guid}", (Guid id, SaveAddedFieldRequest request, ISender sender, CancellationToken ct) => sender.Send(request.ToCommand(id), ct))
            .Produces<AddedFieldDto>()
            .WithSummary("Change a field's name, help, kind and rules")
            .WithDescription(Needs + FieldRules + EditionRule + "It stays switched on or off as it was. A role switched off since may stay. Audited.");

        fields.MapPut("/{id:guid}/active", (Guid id, SetAddedFieldActiveRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new SetAddedFieldActiveCommand(id, request.IsActive, request.Edition), ct))
            .Produces<AddedFieldDto>()
            .WithSummary("Switch a field on, or off")
            .WithDescription(Needs + EditionRule + "An agency has at most 40 switched on at once: 400 under errors.IsActive. Audited.");

        fields.MapDelete("/{id:guid}", async (Guid id, long? edition, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteAddedFieldCommand(id, edition), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a field for good")
            .WithDescription(Needs + EditionRule + "Nothing restores it, and its name can be used again. No report holds an answer yet, so none is lost. Audited.");

        return fields;
    }

    /// <summary>The kinds of answer as strings, for HTTP only.</summary>
    public static void AddJsonConverters(System.Text.Json.JsonSerializerOptions options) =>
        options.Converters.Add(new JsonStringEnumConverter<AddedFieldKind>());

    /// <summary>
    /// The body of a save. What decides who can change, see and must fill in the field is always said: one left out would read as
    /// "anyone", and a change would loosen the field without anybody having chosen that.
    /// </summary>
    public sealed record SaveAddedFieldRequest(
        string? Name, string? Help, AddedFieldKind? Kind, string? AboutRole,
        [property: JsonRequired] bool Locked, [property: JsonRequired] bool Restricted, [property: JsonRequired] bool Required, [property: JsonRequired] bool Prints,
        string RecordType = AddedFieldLimits.IncidentRecordType, bool ConfirmBuiltInName = false, long? Edition = null)
    {
        public SaveAddedFieldCommand ToCommand(Guid? id) =>
            new(id, RecordType, Name ?? string.Empty, Help, Kind, AboutRole, Locked, Restricted, Required, Prints, ConfirmBuiltInName, Edition);
    }

    /// <summary>The body of <c>PUT /admin/added-fields/{id}/active</c>.</summary>
    public sealed record SetAddedFieldActiveRequest([property: JsonRequired] bool IsActive, long? Edition);

    /// <summary>The body of <c>PUT /admin/added-fields/order</c>.</summary>
    public sealed record SetAddedFieldOrderRequest(IReadOnlyList<Guid>? FieldIds);

    /// <summary>The body of <c>POST /admin/added-fields/check</c>: <paramref name="Value"/> as it was typed.</summary>
    public sealed record CheckAddedFieldValueRequest(AddedFieldKind? Kind, string? Value);
}
