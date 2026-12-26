using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Api.Systems;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Api;

/// <summary>
/// Wires the authenticated HTTP API (roadmap 1.25) into the UI host: <see cref="AddRecordsApi"/> for services,
/// <see cref="UseRecordsApiErrors"/> early in the pipeline, <see cref="MapRecordsApi"/> for the routes.
/// </summary>
public static class RecordsApi
{
    /// <summary>Response fields that carry the time on the clock in the record's zone (#134), with no offset.</summary>
    private static readonly HashSet<(Type, string)> WallClockResponseFields =
    [
        (typeof(Modules.Records.Application.DTOs.ArrestDto), "arrestedAt"),
        (typeof(Modules.Records.Application.DTOs.CitationDto), "issueDate"),
        (typeof(Modules.Records.Application.DTOs.CitationOffenseDetailsDto), "courtAppearanceDateTime"),
    ];

    /// <summary>Response fields that carry the time on the clock in the agency's zone, with no offset: a report's window.</summary>
    private static readonly HashSet<(Type, string)> AgencyWallClockResponseFields =
    [
        (typeof(Modules.Records.Application.Reports.Queries.DailyActivityDto), "from"),
        (typeof(Modules.Records.Application.Reports.Queries.DailyActivityDto), "to"),
    ];

    public static IServiceCollection AddRecordsApi(this IServiceCollection services)
    {
        services.AddOptions<ApiOptions>().BindConfiguration(ApiOptions.SectionName);

        AddPrincipalOnlyTenancy(services);
        ConfigureCookieForApi(services);
        services.AddSystemsApi();

        services.Configure<AntiforgeryOptions>(o => o.HeaderName = AntiforgeryHeader.Name);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                // A limit of calls under way knows no time to wait, and only it does not.
                var timed = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter);
                if (timed)
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                await SystemsApi.OnLimitedAsync(context.HttpContext, atOnce: !timed);
                await RateLimitRefusal(context.HttpContext).ExecuteAsync(context.HttpContext);
            };
            // One partition per client address. Behind Caddy that is the visitor's address: the container trusts
            // the proxy's X-Forwarded-For (ASPNETCORE_FORWARDEDHEADERS_ENABLED in deploy/aws/docker-compose.yml).
            options.AddPolicy(AuthApiEndpoints.SignInRateLimitPolicy, http =>
            {
                var limits = http.RequestServices.GetRequiredService<IOptions<ApiOptions>>().Value.SignIn;
                return RateLimitPartition.GetFixedWindowLimiter(
                    ClientAddressKey(http.Connection.RemoteIpAddress),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, limits.PermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, limits.WindowSeconds)),
                        QueueLimit = 0,
                    });
            });
            // Roadmap 1.14, A6: one user runs at most two searches at once, whatever sessions or tabs they come from, and a
            // third is refused at once (no queue) until one ends. The route requires a signed-in user, whom the
            // authorization middleware has already established.
            options.AddPolicy(SearchApiEndpoints.ConcurrencyPolicy, http =>
                RateLimitPartition.GetConcurrencyLimiter(
                    http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
                    _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = SearchApiEndpoints.SearchesAtOncePerUser,
                        QueueLimit = 0,
                    }));
            // Roadmap 1.8, A6: one user's attachment uploads, two at once, chained to the host's (Attachments:MaxConcurrentUploads),
            // since every demo visitor has an account of their own; past either, upload-busy at once.
            options.AddPolicy<string, AttachmentApiEndpoints.UploadLimiterPolicy>(AttachmentApiEndpoints.UploadConcurrencyPolicy);
            // Roadmap 1.8, D26: a filing packet with its files, one at a time for a user and a few for the host.
            options.AddPolicy<string, OutputApiEndpoints.FilingBundleLimiterPolicy>(OutputApiEndpoints.FilingBundleConcurrencyPolicy);
        });

        // Enumerations that first reach the API as strings (the API skill, "Enums"), in bodies, reads and the document.
        services.ConfigureHttpJsonOptions(options =>
        {
            ProtectionOrderApiEndpoints.AddJsonConverters(options.SerializerOptions);
            WarrantApiEndpoints.AddJsonConverters(options.SerializerOptions);
            NibrsApiEndpoints.AddJsonConverters(options.SerializerOptions);
            InterfaceApiEndpoints.AddJsonConverters(options.SerializerOptions);
            CallApiEndpoints.AddJsonConverters(options.SerializerOptions);
            SuggestionApiEndpoints.AddJsonConverters(options.SerializerOptions);
            NibrsSubmissionApiEndpoints.AddJsonConverters(options.SerializerOptions);
            EvidenceApiEndpoints.AddJsonConverters(options.SerializerOptions);
            FieldContactApiEndpoints.AddJsonConverters(options.SerializerOptions);
            AddedFieldApiEndpoints.AddJsonConverters(options.SerializerOptions);
        });

        services.AddOpenApi(ApiRoutes.DocumentName, options =>
        {
            options.ShouldInclude = description =>
                description.RelativePath?.StartsWith(ApiRoutes.V1.TrimStart('/') + "/", StringComparison.OrdinalIgnoreCase) == true
                // The routes outside systems call have a document of their own (roadmap 1G.0, D25).
                && !ApiRoutes.IsSystemsPath("/" + description.RelativePath);
            // A property read by CalendarDateJsonConverter is a date ("1990-05-01"). The schema generator cannot see
            // through a custom converter and would describe it as anything, so say so here.
            options.AddSchemaTransformer((schema, context, _) =>
            {
                if (context.JsonPropertyInfo?.CustomConverter is CalendarDateJsonConverter)
                {
                    schema.Type = Microsoft.OpenApi.JsonSchemaType.String | Microsoft.OpenApi.JsonSchemaType.Null;
                    schema.Format = "date";
                }
                // An instant (InstantJsonConverter): an RFC 3339 date-time, which always has its zone.
                if (context.JsonPropertyInfo?.CustomConverter is InstantJsonConverter)
                {
                    schema.Type = Microsoft.OpenApi.JsonSchemaType.String;
                    schema.Format = "date-time";
                }
                // A time on the clock (WallClockDateTimeJsonConverter, and the DTO fields that answer one): no offset,
                // so not an RFC 3339 date-time, which a client would read in its own zone.
                if (context.JsonPropertyInfo is { } property
                    && (property.CustomConverter is WallClockDateTimeJsonConverter or NullableWallClockDateTimeJsonConverter
                        || WallClockResponseFields.Contains((property.DeclaringType, property.Name))
                        || AgencyWallClockResponseFields.Contains((property.DeclaringType, property.Name))))
                {
                    var nullable = property.PropertyType == typeof(DateTime?);
                    schema.Type = nullable
                        ? Microsoft.OpenApi.JsonSchemaType.String | Microsoft.OpenApi.JsonSchemaType.Null
                        : Microsoft.OpenApi.JsonSchemaType.String;
                    schema.Format = null;
                    schema.Pattern = WallClockDateTimeJsonConverter.Pattern;
                    schema.Description = property.CustomConverter is WallClockDateTimeJsonConverter or NullableWallClockDateTimeJsonConverter
                        ? "The time on the clock, with no offset or Z (2026-11-26T14:30:00), in the zone named by entryTimeZoneId."
                        : AgencyWallClockResponseFields.Contains((property.DeclaringType, property.Name))
                            ? "The time on the clock, with no offset (2026-11-30T22:00:00), in the agency's time zone."
                            : "The time on the clock, with no offset (2026-11-26T14:30:00), in the zone the record was entered in, which its zone label names.";
                }
                DescribeNumbersAsNumbers(schema);
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer((document, _, _) =>
            {
                ReportApiEndpoints.DropNullFromReportEnums(document);
                document.Info.Title = "Authority.Records API";
                document.Info.Version = "v1";
                document.Info.Description =
                    "Sign in with POST /api/v1/auth/sign-in (and /sign-in/mfa), using the web app's accounts and second factor. " +
                    "The session is the web app's cookie. Send the token from GET /api/v1/auth/antiforgery in the " +
                    $"{AntiforgeryHeader.Name} header on every POST, PUT and DELETE. Errors are problem details with a 'code'.";
                return Task.CompletedTask;
            });
        });

        return services;
    }

    /// <summary>
    /// The web JSON defaults also read a number sent as a string, so the generator describes every number as "integer or
    /// string" with a digits pattern. The API always writes numbers, and a client should send them: describe them as numbers
    /// only, so generated client types are numbers (frontend-shell).
    /// </summary>
    internal static void DescribeNumbersAsNumbers(Microsoft.OpenApi.OpenApiSchema schema)
    {
        const Microsoft.OpenApi.JsonSchemaType numeric = Microsoft.OpenApi.JsonSchemaType.Integer | Microsoft.OpenApi.JsonSchemaType.Number;
        if (schema.Type is { } type && (type & numeric) != 0 && type.HasFlag(Microsoft.OpenApi.JsonSchemaType.String))
        {
            schema.Type = type & ~Microsoft.OpenApi.JsonSchemaType.String;
            schema.Pattern = null;
        }
    }

    /// <summary>
    /// The answer to a request a rate limit refused, by the policy that refused it (roadmap 1.14, A6): sign-in keeps its
    /// own words, a search is <c>search-busy</c>, an attachment upload <c>upload-busy</c> (roadmap 1.8, A6), a filing packet
    /// with its files <c>download-busy</c> (1.8, D26), and any other limit says only that there were too many requests.
    /// </summary>
    internal static IResult RateLimitRefusal(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName switch
        {
            AuthApiEndpoints.SignInRateLimitPolicy => ApiProblems.Problem(StatusCodes.Status429TooManyRequests, ApiProblems.RateLimitedCode,
                "Too many sign-in attempts", "Wait a minute before trying to sign in again."),
            SearchApiEndpoints.ConcurrencyPolicy => ApiProblems.SearchBusy(),
            AttachmentApiEndpoints.UploadConcurrencyPolicy => ApiProblems.UploadBusy(),
            OutputApiEndpoints.FilingBundleConcurrencyPolicy => ApiProblems.DownloadBusy(),
            _ => ApiProblems.ForStatus(StatusCodes.Status429TooManyRequests),
        };

    /// <summary>One key per client: an IPv4 address and its IPv4-mapped IPv6 form are the same client.</summary>
    internal static string ClientAddressKey(System.Net.IPAddress? address) =>
        address is null ? "unknown"
        : address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString()
        : address.ToString();

    /// <summary>
    /// For API requests the tenant and the user come from the signed-in session alone: <see cref="HttpTenantProvider"/> and
    /// <see cref="HttpCurrentUserContext"/>, which read the jurisdiction claim and the agency the session works in
    /// (<see cref="ActiveAgencyFeature"/>, classic B0, D4), resolved by <c>SessionStateMiddleware</c> from the server's
    /// record of the session and checked against the account's agencies on every request. Nothing in a header, the query
    /// string or the body can choose them. Everything else (pages, the Blazor circuit) keeps the Blazor-aware providers,
    /// which follow the same session's agency through the classic header's context (D19).
    /// </summary>
    /// <remarks>
    /// The choice is made when a request's scope first asks for the service. A circuit's scope is created by the
    /// <c>/_blazor</c> connection, never by an API request, so a circuit never gets the API providers. A user who
    /// belongs to several agencies chooses one for the session with <c>PUT /api/v1/auth/active-agency</c>; a page states
    /// the agency it was loaded for in <c>X-Active-Agency</c> (<see cref="ApiActiveAgencyFilter"/>), which can only cause
    /// a refusal.
    /// <para>
    /// A request on the systems routes (roadmap 1G.0, D25) has no person: its agency is its key's
    /// (<see cref="SystemsTenantProvider"/>) and it holds nothing (<see cref="SystemsCurrentUserContext"/>). It is asked first,
    /// because it is an API request too.
    /// </para>
    /// </remarks>
    private static void AddPrincipalOnlyTenancy(IServiceCollection services)
    {
        services.AddScoped<BlazorTenantProvider>();
        services.AddScoped<HttpTenantProvider>();
        services.AddScoped<ITenantProvider>(sp =>
            IsSystems(sp) ? sp.GetRequiredService<SystemsTenantProvider>()
            : IsApi(sp) ? sp.GetRequiredService<HttpTenantProvider>()
            : sp.GetRequiredService<BlazorTenantProvider>());

        services.AddScoped<BlazorCurrentUserContext>();
        services.AddScoped<HttpCurrentUserContext>();
        services.AddScoped<ICurrentUserContext>(sp =>
            IsSystems(sp) ? sp.GetRequiredService<SystemsCurrentUserContext>()
            : IsApi(sp) ? sp.GetRequiredService<HttpCurrentUserContext>()
            : sp.GetRequiredService<BlazorCurrentUserContext>());

        static bool IsSystems(IServiceProvider sp) =>
            ApiRoutes.IsSystemsRequest(sp.GetRequiredService<IHttpContextAccessor>().HttpContext);

        static bool IsApi(IServiceProvider sp) =>
            ApiRoutes.IsApiRequest(sp.GetRequiredService<IHttpContextAccessor>().HttpContext);
    }

    /// <summary>
    /// The Identity application cookie answers an API request with 401 or 403 rather than a redirect to the
    /// sign-in or access-denied page. The cookie's flags are set explicitly: HttpOnly, SameSite=Lax (a link from
    /// another site still opens the app signed in; a cross-site POST does not carry it). Its name and Secure flag are
    /// <see cref="SessionCookies"/>'s (roadmap 1.5, D3): a <c>__Host-</c> cookie, Secure on every host but a loopback
    /// one that allows insecure cookies.
    /// </summary>
    private static void ConfigureCookieForApi(IServiceCollection services)
    {
        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
        {
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

            var toLogin = options.Events.OnRedirectToLogin;
            var toAccessDenied = options.Events.OnRedirectToAccessDenied;
            options.Events.OnRedirectToLogin = context =>
            {
                if (!ApiRoutes.IsApiRequest(context.HttpContext))
                    return toLogin(context);
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                if (!ApiRoutes.IsApiRequest(context.HttpContext))
                    return toAccessDenied(context);
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });
    }

    /// <summary>Problem details for every API error. Call after the status code pages middleware and before authentication.</summary>
    public static IApplicationBuilder UseRecordsApiErrors(this IApplicationBuilder app) =>
        app.UseWhen(ApiRoutes.IsApiRequest, api => api.UseMiddleware<ApiErrorMiddleware>());

    public static IEndpointRouteBuilder MapRecordsApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(ApiRoutes.V1)
            .RequireAuthorization()
            // In this order (classic B0, D13): a page loaded for another agency is refused as such, never as a stale token.
            .AddEndpointFilter<ApiActiveAgencyFilter>()
            .AddEndpointFilter<ApiAntiforgeryFilter>();

        api.MapAuthApi();
        api.MapIncidentApi();
        api.MapNarrativeApi();
        api.MapNarrativeTemplateApi();
        api.MapAddedFieldApi();
        api.MapArrestApi();
        api.MapCitationApi();
        api.MapCaseApi();
        api.MapNameApi();
        api.MapNameProfileApi();
        api.MapMugshotApi();
        api.MapAttachmentApi();
        api.MapNameIndexApi();
        api.MapLocationApi();
        api.MapAreaApi();
        api.MapPropertyApi();
        api.MapEvidenceApi();
        api.MapVehicleApi();
        api.MapReportPersonApi();
        api.MapRelationshipApi();
        api.MapProtectionOrderApi();
        api.MapWarrantApi();
        api.MapFieldContactApi();
        api.MapLookupApi();
        api.MapChargeAdminApi();
        api.MapPicklistAdminApi();
        api.MapNicknameApi();
        api.MapMaintenanceApi();
        api.MapUserApi();
        api.MapModuleApi();
        api.MapRoleApi();
        api.MapRoleAssignmentApi();
        api.MapAccessReviewApi();
        api.MapPermissionApi();
        api.MapSeparationApi();
        api.MapOrganizationApi();
        api.MapRestrictionApi();
        api.MapAgencyApi();
        api.MapInstallationApi();
        api.MapConfigurationApi();
        api.MapAgencySetupApi();
        api.MapRegionApi();
        api.MapOutputApi();
        api.MapNibrsApi();
        api.MapNibrsSubmissionApi();
        api.MapMyWorkApi();
        api.MapReportApi();
        api.MapPublicOutputApi();
        api.MapReleaseApi();
        api.MapCourtOrderApi();
        api.MapAuditApi();
        api.MapSearchApi();
        api.MapInterfaceApi();
        api.MapCallApi();
        api.MapSuggestionApi();

        var document = endpoints.MapOpenApi(ApiRoutes.OpenApiDocumentPattern);
        if (!endpoints.ServiceProvider.GetRequiredService<IOptions<ApiOptions>>().Value.OpenApiAnonymous)
            document.RequireAuthorization();

        // Outside the group above, with none of its filters: the caller is a system with a key (roadmap 1G.0, D25).
        endpoints.MapSystemsApi();
        return endpoints;
    }
}
