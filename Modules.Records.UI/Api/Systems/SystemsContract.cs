using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api.Systems;

/// <summary>
/// The published contract of a message a system hands in (roadmap 1G.0 PR 11, item 1G.2), as the systems routes' API document shows
/// it: made from the message type's own fields, so the document cannot say one thing and "suggest matches" and the mapping another.
/// </summary>
/// <remarks>
/// The fields only a crosswalk makes are left out: they are the agency's answers about the codes sent, never the sender's to give.
/// In their place are the two a crosswalk needs as one code each (<see cref="PrimaryUnit"/>, <see cref="PrimaryOfficer"/>): the units
/// and officers of a call are lists, and no two calls' lists are the same code. A system may send fields of its own beside or instead of
/// these, which the agency then maps by hand.
/// </remarks>
internal static class SystemsContract
{
    public const string CallSchema = "CallForServiceMessage";

    /// <summary>One code, which the agency matches to its own unit and officer: other names of the call's, so "suggest matches" pairs them.</summary>
    public const string PrimaryUnit = "primary-unit", PrimaryOfficer = "primary-officer";

    /// <summary>The fields a system may send, in the order the document lists them.</summary>
    public static IReadOnlyList<InterfaceMessageField> CallFields { get; } =
    [
        .. InterfaceMessageTypes.CallForService.Fields.Where(f => !f.CrosswalkOnly),
        new(PrimaryUnit, "The one unit the call belongs to, by the code dispatch gives it", InterfaceFieldKind.Text,
            MaxLength: InterfaceCrosswalkEntry.TheirValueMaxLength),
        new(PrimaryOfficer, "The one officer the call belongs to, by badge or id", InterfaceFieldKind.Text,
            MaxLength: InterfaceCrosswalkEntry.TheirValueMaxLength),
    ];

    /// <summary>A made-up call, as an update of it would be sent.</summary>
    public static readonly IReadOnlyList<(string Field, JsonNode Value)> Example =
    [
        (CallForServiceMessage.CallNumber, "26-104533"),
        (CallForServiceMessage.CallId, "8f41c2"),
        (CallForServiceMessage.UpdateSequence, 3),
        (CallForServiceMessage.UpdatedAt, "2026-12-01T21:14:09-06:00"),
        (CallForServiceMessage.ReceivedAt, "2026-12-01T20:41:55-06:00"),
        (CallForServiceMessage.DispatchedAt, "2026-12-01T20:43:10-06:00"),
        (CallForServiceMessage.ArrivedAt, "2026-12-01T20:51:32-06:00"),
        (CallForServiceMessage.TypeReceived, "THEFT"),
        (CallForServiceMessage.Priority, "3"),
        (CallForServiceMessage.Address, "1200 EXAMPLE AVE"),
        (CallForServiceMessage.PlaceName, "EXAMPLE HARDWARE"),
        (CallForServiceMessage.City, "SAMPLETON"),
        (CallForServiceMessage.Units, "214, 216"),
        (CallForServiceMessage.Officers, "4471, 4480"),
        (CallForServiceMessage.CallerName, "PAT EXAMPLE"),
        (CallForServiceMessage.CallerPhone, "555-0142"),
        (CallForServiceMessage.Remarks, "CALLER SAYS A DRILL WAS TAKEN FROM THE DISPLAY"),
        (PrimaryUnit, "214"),
        (PrimaryOfficer, "4471"),
    ];

    public static JsonObject ExampleJson() => new(Example.Select(e => KeyValuePair.Create<string, JsonNode?>(e.Field, e.Value.DeepClone())));

    public static string ExampleXml() =>
        "<call>" + string.Concat(Example.Select(e => $"<{e.Field}>{System.Security.SecurityElement.Escape(e.Value.ToString())}</{e.Field}>")) + "</call>";

    /// <summary>Puts the contract in the document: the message's schema, and what the message route takes: its body and the header.</summary>
    public static void Describe(OpenApiDocument document)
    {
        var schemas = document.Components!.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        schemas[CallSchema] = SchemaOfCall();

        if (document.Paths.FirstOrDefault(p => p.Key.EndsWith("/messages/{type}", StringComparison.Ordinal)).Value
                ?.Operations?.GetValueOrDefault(HttpMethod.Post) is not { } receive)
            throw new InvalidOperationException("The systems document has no message route to describe.");
        // Read from the request by hand, so the document would not have it: a client made from it must send it.
        (receive.Parameters ??= []).Add(new OpenApiParameter
        {
            Name = SystemsApi.SourceMessageIdHeader,
            In = ParameterLocation.Header,
            Required = false,
            Description = "Your own identifier of this message. The same message sent again with the same one, when no answer came, is "
                + "stored once. Without it, each time it is sent is a new message.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = InterfaceMessage.SourceMessageIdMaxLength },
        });
        receive.RequestBody = new OpenApiRequestBody
        {
            Required = true,
            Description = $"For call-for-service: one call as {CallSchema} has it. As JSON, one object. As XML, a root element holding one "
                + "element for each field.",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/json"] = new() { Schema = new OpenApiSchemaReference(CallSchema, document), Example = ExampleJson() },
                ["application/xml"] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String }, Example = ExampleXml() },
            },
        };
    }

    private static OpenApiSchema SchemaOfCall() => new()
    {
        Type = JsonSchemaType.Object,
        Description = "One call for service as the dispatch system keeps it now. Each message holds the whole call: a newer one replaces every "
            + "field, and a field it leaves out is emptied. Send one when the call is received and one at each change. Give update-sequence, a "
            + "number that rises with each change, or updated-at: without either the last to arrive is taken as the newest. With these names "
            + "the agency matches the fields in one step; it can match other names by hand. Send the dispatch center's own words "
            + "and codes: the agency says what each means to it.",
        Required = CallFields.Where(f => f.Required).Select(f => f.Key).ToHashSet(StringComparer.Ordinal),
        Properties = CallFields.ToDictionary(f => f.Key, SchemaOf, StringComparer.Ordinal),
    };

    private static IOpenApiSchema SchemaOf(InterfaceMessageField field) => field.Kind switch
    {
        InterfaceFieldKind.Instant => new OpenApiSchema
        {
            Type = JsonSchemaType.String, Format = "date-time",
            Description = $"{field.Name}: ISO 8601 with its offset. Without one it is read as the agency's own time.",
        },
        InterfaceFieldKind.WholeNumber => new OpenApiSchema
        {
            Type = JsonSchemaType.Integer, Description = $"{field.Name}.",
            Minimum = field.Minimum?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Maximum = field.Maximum?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        },
        InterfaceFieldKind.Text => new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = field.MaxLength, Description = $"{field.Name}." },
        _ => throw new InvalidOperationException($"The field {field.Key} is a code, which a system does not send."),
    };
}
