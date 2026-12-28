using System.Globalization;
using System.Threading.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Modules.Records.Application.Interfaces.Systems;
using Shared.Infrastructure.Interfaces.Keys;

namespace Modules.Records.UI.Api.Systems;

/// <summary>
/// The routes outside systems call, <c>/api/v1/systems</c> (roadmap 1G.0 PR 3, D25; <c>Documents/specs/1G.0-interface-engine.md</c>,
/// "Keys and the systems routes"): a group of its own beside the signed-in people's, whose only credential is a connection's
/// key (<see cref="InterfaceKeyAuthenticationHandler"/>). Nothing of a person's session is on it: the app's cookie is not
/// read, so there is no antiforgery token to ask for, no active agency to compare and no session to end or lock. Each
/// endpoint sends one MediatR request marked for outside systems, in the agency of the key's connection.
/// </summary>
/// <remarks>
/// A route under this prefix that does not exist asks for a key first, as the rest do, so that nobody learns the routes
/// without one. The group's routes are in a document of their own, not in the web app's.
/// </remarks>
public static class SystemsApi
{
    /// <summary>
    /// The limit of calls a minute for each key (D28); refused calls have theirs in <see cref="InterfaceKeyCallLog"/>. How many of one
    /// key's may be under way at once is the host's global limiter's, below: an endpoint has one policy.
    /// </summary>
    public const string KeyRateLimitPolicy = "interface-key";

    public const string DocumentName = "systems";

    /// <summary>The document's own segment is the group's, so the pattern can hold no other document.</summary>
    private const string DocumentPattern = ApiRoutes.V1 + @"/{documentName:regex(^systems\z)}/openapi.json";

    private const string BearerScheme = "key";

    /// <summary>The header a system gives its own identifier of a message in.</summary>
    public const string SourceMessageIdHeader = "Idempotency-Key";

    /// <summary>What a message may be sent as.</summary>
    private static readonly IReadOnlyList<string> MessageTypes = ["application/json", "application/xml", "text/xml"];

    public static IServiceCollection AddSystemsApi(this IServiceCollection services)
    {
        services.AddOptions<InterfaceSystemsOptions>().BindConfiguration(InterfaceSystemsOptions.SectionName);
        services.AddSingleton<InterfaceKeyAuthenticator>();
        services.AddSingleton<InterfaceKeyCallLog>();
        services.AddSingleton<InterfaceMessageVolume>();
        services.Replace(ServiceDescriptor.Scoped<IInterfaceCaller, HttpInterfaceCaller>());
        services.AddScoped<SystemsTenantProvider>();
        services.AddScoped<SystemsCurrentUserContext>();

        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, InterfaceKeyAuthenticationHandler>(InterfaceKeyAuthenticationHandler.SchemeName, null);
        // The cookie is the app's default scheme, asked on every request. On the systems routes it hands over to the key's, so
        // a browser's session is not even read there, and cannot be what lets a call in.
        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
            options.ForwardDefaultSelector = http => ApiRoutes.IsSystemsRequest(http) ? InterfaceKeyAuthenticationHandler.SchemeName : null);

        services.Configure<RateLimiterOptions>(options =>
        {
            options.AddPolicy(KeyRateLimitPolicy, http =>
                RateLimitPartition.GetFixedWindowLimiter(
                    http.Features.Get<InterfaceCall>()?.KeyId ?? Guid.Empty,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, LimitsOf(http).RequestsPerMinute),
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));
            // Asked before the policy, for every request, and nothing but a call let in with a key has one: a few messages arriving
            // slowly must not hold the host's memory and connections, however few calls a minute they are.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, Guid>(http =>
                http.Features.Get<InterfaceCall>() is { } call
                    ? RateLimitPartition.GetConcurrencyLimiter(call.KeyId, _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = Math.Max(1, LimitsOf(http).CallsAtOnce),
                        QueueLimit = 0,
                    })
                    : RateLimitPartition.GetNoLimiter(Guid.Empty));
        });

        services.AddOpenApi(DocumentName, options =>
        {
            options.ShouldInclude = description => ApiRoutes.IsSystemsPath("/" + description.RelativePath);
            options.AddSchemaTransformer((schema, _, _) =>
            {
                RecordsApi.DescribeNumbersAsNumbers(schema);
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Authority.Records API for outside systems";
                document.Info.Version = "v1";
                document.Info.Description =
                    "For a system connected to an agency's records. Send the connection's key with every call, over HTTPS, as " +
                    "'Authorization: Bearer <key>'. Never call an http:// address: it is refused, but the key has crossed the network readable " +
                    "and must then be replaced. The agency makes, replaces and revokes the key. A key that is not valid answers " +
                    "401 'key-invalid', whatever the reason. Too many calls in a minute, too many at once, or too much in a day answer 429 'rate-limited', with " +
                    "Retry-After. Errors are problem details with a 'code'.";
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    Description = "The connection's key.",
                };
                document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BearerScheme, document)] = [] }];
                SystemsContract.Describe(document);
                return Task.CompletedTask;
            });
        });
        return services;
    }

    private static InterfaceSystemsOptions LimitsOf(HttpContext http) =>
        http.RequestServices.GetRequiredService<IOptions<InterfaceSystemsOptions>>().Value;

    /// <summary>
    /// A system's call turned away at its key's limit is in the audit trail as any other refusal is, and always says when to try
    /// again; nothing for a person's.
    /// </summary>
    /// <param name="atOnce">Whether it was the limit of calls under way, not the one of calls a minute.</param>
    public static async Task OnLimitedAsync(HttpContext http, bool atOnce)
    {
        if (!ApiRoutes.IsSystemsRequest(http) || http.Features.Get<InterfaceCall>() is not { } call)
            return;
        await LimitedAsync(http, call, atOnce ? InterfaceKeyRefusalReason.TooManyAtOnce : InterfaceKeyRefusalReason.TooManyCalls);
    }

    private static async Task LimitedAsync(HttpContext http, InterfaceCall call, InterfaceKeyRefusalReason reason)
    {
        // The limit of calls at once knows no time: one ends when it ends.
        if (http.Response.Headers.RetryAfter.Count == 0)
            http.Response.Headers.RetryAfter = "1";
        await http.RequestServices.GetRequiredService<InterfaceKeyCallLog>().LimitedAsync(call, http.Connection.RemoteIpAddress, reason);
    }

    public static IEndpointRouteBuilder MapSystemsApi(this IEndpointRouteBuilder endpoints)
    {
        // The scheme is named, so nothing but a key answers for the group, the cookie's principal included.
        var withKey = new AuthorizationPolicyBuilder(InterfaceKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build();

        var systems = endpoints.MapGroup(ApiRoutes.Systems)
            .WithTags("Systems")
            .RequireAuthorization(withKey)
            .RequireRateLimiting(KeyRateLimitPolicy)
            // What any of them can answer: no key that works, a limit, and a call that could not be recorded.
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        systems.MapGet("/ping", (ISender sender, CancellationToken ct) => sender.Send(new PingInterfaceQuery(), ct))
            .Produces<InterfacePingDto>()
            .WithSummary("Ask whether the key works")
            .WithDescription("Changes nothing. Answers whether the key is for test or for live traffic, whether the connection takes "
                + "messages now (receiving is false while the agency has paused it), the message types it takes, the time here, and "
                + "when the key stops working at the latest.");

        // Its body is described in the document by SystemsContract. Declared here, routing would pass a body of another type on to
        // the route below that answers 404, and never to the 415 that says what to send.
        systems.MapPost("/messages/{type}", ReceiveAsync)
            .Produces<InterfaceMessageReceiptDto>(StatusCodes.Status202Accepted)
            .Produces<InterfaceMessageReceiptDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status408RequestTimeout)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(ReceiveInterfaceMessageCommand.MaxContentBytes + 1))
            .WithSummary("Hand in a message")
            .WithDescription("One message, of a type the connection takes (ping lists them). It is stored, and answered 202 with its id "
                + "and its address in Location, before it is read: ask that address what became of it. Send Idempotency-Key, your own identifier of the "
                + "message (up to 200 characters), and send the same message again with the same identifier when no answer came: a repeat "
                + "stores nothing and answers 200 with the first one's id. Each update of a call, and each change of a custody status, is a message of its own and needs an "
                + "identifier of its own: one used before with other content is refused, 409 message-id-reused. Do not send one again after any "
                + "other 4xx but 408 and 429 without changing something; after 403 connection-paused, keep it and send it later. A "
                + "message is at most 1 MB, in UTF-8, not compressed. With a test key it is a test: it is read and checked, and adds nothing.");

        systems.MapGet("/messages/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetReceivedMessageStatusQuery(id), ct) is { } message
                    ? Results.Ok(message)
                    : ApiProblems.ForStatus(StatusCodes.Status404NotFound))
            .Produces<InterfaceReceivedMessageDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("What became of a message")
            .WithDescription("Of a message this connection's key handed in, by the id its answer gave. Usually it is read within seconds. Held "
                + "means that it was not used: problem and detail say why, and sendAgain whether to correct it and send it again with a "
                + "new identifier, or a person at the agency mends it. Nothing here says what the agency did about it, or whether it holds the arrest a custody "
                + "status names.");

        // After every other route (its order), so an address that is none of them is refused without a key and not found with one.
        systems.Map("/{**path}", () => ApiProblems.ForStatus(StatusCodes.Status404NotFound))
            .WithOrder(int.MaxValue)
            .ExcludeFromDescription();

        endpoints.MapOpenApi(DocumentPattern).RequireAuthorization(withKey).RequireRateLimiting(KeyRateLimitPolicy);
        return endpoints;
    }

    private static async Task<IResult> ReceiveAsync(
        string type, HttpRequest http, IOptions<InterfaceSystemsOptions> options, InterfaceMessageVolume volume, IInterfaceCaller caller,
        ISender sender, CancellationToken ct)
    {
        var sourceIds = http.Headers[SourceMessageIdHeader];
        if (sourceIds.Count > 1)
            return ApiProblems.Problem(StatusCodes.Status400BadRequest, ApiProblems.BadRequestCode, "Bad request",
                $"Send one {SourceMessageIdHeader} header.");
        if (NamesAnotherCharacterSet(http))
            return WrongType("Send the message in UTF-8.");

        var allowed = TimeSpan.FromSeconds(Math.Max(1, options.Value.MessageTimeoutSeconds));
        var (content, refusal) = await InterfaceFileBody.ReadTextAsync(http, ReceiveInterfaceMessageCommand.MaxContentBytes, MessageTypes, allowed, ct);
        switch (refusal)
        {
            case TextBodyRefusal.None:
                break;
            case TextBodyRefusal.TooLarge:
                return ApiProblems.Problem(StatusCodes.Status413PayloadTooLarge, ApiProblems.MessageTooLargeCode, "Message too large",
                    "A message is at most 1 MB. Send one call, or one arrest's status, at a time.");
            case TextBodyRefusal.TookTooLong:
                return ApiProblems.Problem(StatusCodes.Status408RequestTimeout, ApiProblems.MessageTimeoutCode, "Message took too long",
                    $"The message stopped arriving, or took longer than {(int)allowed.TotalSeconds} seconds. Send it again.");
            case TextBodyRefusal.Compressed:
                return WrongType("Send the message as it is, not compressed.");
            default:
                return WrongType("Send the message as JSON or XML (application/json, application/xml).");
        }

        if (caller.Call is { } call && !volume.TryTake(call.ConnectionId, content!.Length, out var retryAfter))
        {
            http.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.Value.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            await LimitedAsync(http.HttpContext, call, InterfaceKeyRefusalReason.TooMuchSent);
            return ApiProblems.Problem(StatusCodes.Status429TooManyRequests, ApiProblems.RateLimitedCode, "Too much sent",
                "This connection has sent as much as one may in a day. Keep the message and send it again after the time in Retry-After.");
        }

        var receipt = await sender.Send(new ReceiveInterfaceMessageCommand(type, sourceIds.ToString(), content!), ct);
        return receipt.AlreadyReceived
            ? TypedResults.Ok(receipt)
            : TypedResults.Accepted($"{ApiRoutes.Systems}/messages/{receipt.Id}", receipt);
    }

    private static IResult WrongType(string detail) => ApiProblems.Problem(StatusCodes.Status415UnsupportedMediaType,
        ApiProblems.UnsupportedMediaTypeCode, "Unsupported media type", detail);

    private static bool NamesAnotherCharacterSet(HttpRequest http) =>
        http.GetTypedHeaders().ContentType?.Charset is { HasValue: true } charset
        && !charset.Value!.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase);
}
