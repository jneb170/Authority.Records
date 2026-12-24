using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.References;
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
    public const string CallSchema = "CallForServiceMessage", CustodySchema = "CustodyStatusMessage";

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

    /// <summary>A made-up custody status, as a jail sends it when it has booked the person of an arrest it was sent (PR 13b).</summary>
    public static readonly IReadOnlyList<(string Field, JsonNode Value)> CustodyExample =
    [
        (CustodyStatusMessage.Record, "Arrest:5d2c9a1077f44a0e9b432f1f6b1e0c33"),
        (CustodyStatusMessage.AsOf, "2026-12-01T23:05:00-06:00"),
        (CustodyStatusMessage.BookingNumber, "26-008812"),
        (CustodyStatusMessage.Status, JailCustodyStatuses.InCustody),
    ];

    public static JsonObject ExampleJson() => JsonOf(Example);

    public static string ExampleXml() => XmlOf("call", Example);

    public static JsonObject CustodyExampleJson() => JsonOf(CustodyExample);

    public static string CustodyExampleXml() => XmlOf(CustodyStatusMessage.Key, CustodyExample);

    private static JsonObject JsonOf(IReadOnlyList<(string Field, JsonNode Value)> example) =>
        new(example.Select(e => KeyValuePair.Create<string, JsonNode?>(e.Field, e.Value.DeepClone())));

    private static string XmlOf(string root, IReadOnlyList<(string Field, JsonNode Value)> example) =>
        $"<{root}>" + string.Concat(example.Select(e => $"<{e.Field}>{System.Security.SecurityElement.Escape(e.Value.ToString())}</{e.Field}>")) + $"</{root}>";

    /// <summary>Puts the contract in the document: each message's schema, and what the message route takes: its body and the header.</summary>
    public static void Describe(OpenApiDocument document)
    {
        var schemas = document.Components!.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        schemas[CallSchema] = SchemaOfCall();
        schemas[CustodySchema] = SchemaOfCustodyStatus();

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
            Description = $"For {CallForServiceMessage.Key}: one call as {CallSchema} has it. For {CustodyStatusMessage.Key}: one arrest as {CustodySchema} "
                + "has it. As JSON, one object. As XML, a root element holding one element for each field.",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/json"] = new()
                {
                    Schema = new OpenApiSchema
                    {
                        AnyOf = [new OpenApiSchemaReference(CallSchema, document), new OpenApiSchemaReference(CustodySchema, document)],
                    },
                    Examples = Examples(ExampleJson(), CustodyExampleJson()),
                },
                ["application/xml"] = new()
                {
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                    Examples = Examples(ExampleXml(), CustodyExampleXml()),
                },
            },
        };
    }

    private static Dictionary<string, IOpenApiExample> Examples(JsonNode call, JsonNode custody) => new()
    {
        [CallForServiceMessage.Key] = new OpenApiExample { Value = call },
        [CustodyStatusMessage.Key] = new OpenApiExample { Value = custody },
    };

    private static OpenApiSchema SchemaOfCustodyStatus() => new()
    {
        Type = JsonSchemaType.Object,
        Description = "What a jail says of one arrest it was sent (message type arrest-for-booking): the booking number, where the person stands with the "
            + "jail, or both. Send one when the person is booked and one at each change. It is shown on the arrest beside the jail's name and changes nothing else. Of two, "
            + "the one with the later as-of holds, whichever comes last. A status of stored says that the message was good, not that the agency "
            + "still has the arrest. Do not put the person's name anywhere in it, nor the booking number in Idempotency-Key.",
        Required = CustodyStatusMessage.Type.Fields.Where(f => f.Required).Select(f => f.Key).ToHashSet(StringComparer.Ordinal),
        Properties = CustodyStatusMessage.Type.Fields.ToDictionary(f => f.Key, f => f.Key switch
        {
            CustodyStatusMessage.AsOf => new OpenApiSchema
            {
                Type = JsonSchemaType.String, Format = "date-time",
                Description = $"{f.Name}: ISO 8601 with its offset, which it cannot be without.",
            },
            CustodyStatusMessage.Status => new OpenApiSchema
            {
                Type = JsonSchemaType.String,
                Enum = [.. JailCustodyStatuses.All.Select(s => (JsonNode)s.Code)],
                Description = $"{f.Name}. {string.Join(". ", JailCustodyStatuses.All.Select(s => $"{s.Code}: {s.Label}"))}.",
            },
            _ => SchemaOf(f),
        }, StringComparer.Ordinal),
    };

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
