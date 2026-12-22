using System.Threading.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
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
    /// <summary>The limit of calls for each key (D28); refused calls have theirs in <see cref="InterfaceKeyCallLog"/>.</summary>
    public const string KeyRateLimitPolicy = "interface-key";

    public const string DocumentName = "systems";

    /// <summary>The document's own segment is the group's, so the pattern can hold no other document.</summary>
    private const string DocumentPattern = ApiRoutes.V1 + @"/{documentName:regex(^systems\z)}/openapi.json";

    private const string BearerScheme = "key";

    public static IServiceCollection AddSystemsApi(this IServiceCollection services)
    {
        services.AddOptions<InterfaceSystemsOptions>().BindConfiguration(InterfaceSystemsOptions.SectionName);
        services.AddSingleton<InterfaceKeyAuthenticator>();
        services.AddSingleton<InterfaceKeyCallLog>();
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
            options.AddPolicy(KeyRateLimitPolicy, http =>
            {
                var limits = http.RequestServices.GetRequiredService<IOptions<InterfaceSystemsOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(
                    http.Features.Get<InterfaceCall>()?.KeyId ?? Guid.Empty,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, limits.RequestsPerMinute),
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    });
            }));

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
                    "'Authorization: Bearer <key>'. Never call an http:// address and follow its redirect: the key would have crossed the " +
                    "network readable, and must then be replaced. The agency makes, replaces and revokes the key. A key that is not valid answers " +
                    "401 'key-invalid', whatever the reason; too many calls in a minute 429 'rate-limited', with Retry-After. " +
                    "Errors are problem details with a 'code'.";
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    Description = "The connection's key.",
                };
                document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BearerScheme, document)] = [] }];
                return Task.CompletedTask;
            });
        });
        return services;
    }

    /// <summary>A system's call turned away at its key's limit is in the audit trail as any other refusal is; nothing for a person's.</summary>
    public static Task RecordLimitedAsync(HttpContext http) =>
        ApiRoutes.IsSystemsRequest(http) && http.Features.Get<InterfaceCall>() is { } call
            ? http.RequestServices.GetRequiredService<InterfaceKeyCallLog>().LimitedAsync(call, http.Connection.RemoteIpAddress)
            : Task.CompletedTask;

    public static IEndpointRouteBuilder MapSystemsApi(this IEndpointRouteBuilder endpoints)
    {
        // The scheme is named, so nothing but a key answers for the group, the cookie's principal included.
        var withKey = new AuthorizationPolicyBuilder(InterfaceKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build();

        var systems = endpoints.MapGroup(ApiRoutes.Systems)
            .WithTags("Systems")
            .RequireAuthorization(withKey)
            .RequireRateLimiting(KeyRateLimitPolicy);

        systems.MapGet("/ping", (ISender sender, CancellationToken ct) => sender.Send(new PingInterfaceQuery(), ct))
            .Produces<InterfacePingDto>()
            .WithSummary("Ask whether the key works")
            .WithDescription("Changes nothing. Answers whether the key is for test or for live traffic, whether the connection takes "
                + "messages now (receiving is false while the agency has paused it), the message types it takes, the time here, and "
                + "when the key stops working at the latest.");

        // After every other route (its order), so an address that is none of them is refused without a key and not found with one.
        systems.Map("/{**path}", () => ApiProblems.ForStatus(StatusCodes.Status404NotFound))
            .WithOrder(int.MaxValue)
            .ExcludeFromDescription();

        endpoints.MapOpenApi(DocumentPattern).RequireAuthorization(withKey).RequireRateLimiting(KeyRateLimitPolicy);
        return endpoints;
    }
}
