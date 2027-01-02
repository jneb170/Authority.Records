using Modules.Records.UI.Pages.Account;
using Modules.Records.UI.Services.Audit;
using Modules.Records.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Api;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Middleware;
using Modules.Records.UI.Services;
using Modules.Records.UI.Setup;
using Shared.Infrastructure;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Mugshots;
using Shared.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Committed development defaults (cross-platform SQLite paths under App_Data/, relative to the
// project directory). appsettings.Development.json is gitignored for local secrets, so these live
// in their own file. Inserted first, so it has the lowest precedence: appsettings*.json, user
// secrets, environment variables and the command line all override it. Development only, and
// excluded from publish (see the csproj), so production configuration never sees it.
if (builder.Environment.IsDevelopment())
{
    builder.Configuration.Sources.Insert(0, new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource
    {
        FileProvider = builder.Environment.ContentRootFileProvider,
        Path = "appsettings.Development.defaults.json",
        Optional = true,
    });
}

// Roadmap 1.6 (D32): started as `check-notice`, the application answers whether an installation notice covers a release and exits.
// Before anything is registered, so nothing below migrates, writes or listens.
if (CheckNoticeCommand.IsAskedFor(args))
    return await CheckNoticeCommand.RunAsync(args, builder.Configuration, Console.Out, Console.Error);

// QuestPDF runs under the Community license (free for individuals and organizations with
// annual gross revenue under $1M USD). If this product crosses that threshold, switch to a
// paid license. Must be set once at startup before any PDF is generated, or QuestPDF throws.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// What a signed-in user does in a circuit is activity too, not only their HTTP requests (see the handler).
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, Modules.Records.UI.Middleware.ActivityCircuitHandler>();

builder.Services.AddRazorPages();

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

// Persist Data Protection keys (auth cookies, antiforgery tokens) to a durable
// directory when one is configured. In the container this is a Docker volume
// (DataProtection__KeysPath=/data/keys, see Dockerfile); without it the keys live
// inside the container and every redeploy would sign all users out.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    builder.Services.AddDataProtection()
        .SetApplicationName("Authority.Records")
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}

// Demo-account abuse limits (creation rate + per-save size). Defaults live in
// DemoRateLimitOptions; override in production via Demo__RateLimit__* environment
// variables (deploy/aws/app.env on the Lightsail host).
builder.Services.AddOptions<Modules.Records.Application.Common.DemoRateLimitOptions>()
    .BindConfiguration(Modules.Records.Application.Common.DemoRateLimitOptions.SectionName);

// Per-visitor demo accounts (issues #90-#92): each "Explore the live demo" click gets its own user.
builder.Services.AddOptions<DemoVisitorOptions>().BindConfiguration(DemoVisitorOptions.SectionName);
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<DemoVisitorAccounts>();
builder.Services.AddScoped<DemoRecentRecords>();
builder.Services.AddScoped<DemoNotices>();
builder.Services.AddSingleton<DemoRoleChoice>();
builder.Services.AddScoped<DemoEntry>();
if (builder.Configuration.GetValue("Demo:Enabled", true))
{
    builder.Services.AddHostedService<DemoVisitorCleanupService>();
    // Roadmap 1G.0 PRs 10 and 15: the invented dispatch system and jail, their connectors and what plays their sides. No other host offers them.
    Shared.Infrastructure.Interfaces.InterfaceConnectorRegistration.AddInterfaceSimulators(builder.Services);
    builder.Services.AddSimulatedSystems();
}
Shared.Infrastructure.DemoVisits.DemoVisitRegistration.AddDemoVisitUpkeep(builder.Services);

// Background duplicate scan of the Master Name Index. Registered here, in the one deployed host,
// so the API host never scans at the same time.
builder.Services.Configure<Shared.Infrastructure.Names.NameDuplicateScanOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Names.NameDuplicateScanOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Names.NameDuplicateScanService>();

// The citation vehicle indexer (roadmap 1.9, D16): links each issued citation's vehicle to a vehicle record, its first pass
// the backfill. Here, in the one deployed host, so two processes never index at once.
builder.Services.Configure<Shared.Infrastructure.Vehicles.CitationVehicleIndexerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Vehicles.CitationVehicleIndexerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Vehicles.CitationVehicleIndexerService>();

// Once a day, sets aside the attachment files that no record names (roadmap 1.8, D15). Here, in the one deployed host, so two
// processes never move one file.
builder.Services.AddAttachmentOrphanSweeper(builder.Configuration);

// Roadmap 5.1 and 4.4: once a day, deletes what is past its days on the users' own lists (recently opened records and
// notifications). Here, in the one deployed host.
builder.Services.Configure<Shared.Infrastructure.OwnLists.OwnListCleanerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.OwnLists.OwnListCleanerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.OwnLists.OwnListCleaner>();

// Roadmap 1.5: ends sessions past their absolute limit and removes old session rows. Here, in the one deployed host.
builder.Services.AddHostedService<UserSessionSweeper>();
// Roadmap 1.5 PR 7a (D17): one audit row for each address and minute whose sign-in tries were refused. In the host that serves sign-in.
builder.Services.AddHostedService<SignInThrottleRecorder>();

// #134 step 3. Idempotent: fill the UTC, offset and zone columns of incidents, arrests and citations saved
// before those columns existed, in each agency's current zone. It runs in the background once the app has
// started (after migrations and the demo seeder), so a large database never delays /health. No-op once filled.
builder.Services.AddHostedService<RecordTimeBackfillService>();

// Roadmap 1.13 PR 3b (D10, A6): once, rewrite the match keys of the organizations already in the index (the organization
// form of the name, identifier and premises rows), then ask for a full duplicate scan. In the background once the app has
// started, so a large index never delays /health; until it has run the finder looks names up by both forms.
builder.Services.AddHostedService<Shared.Infrastructure.Persistence.OrganizationMatchKeyBackfillService>();

// Roadmap 1.12 PR 3 (D11): once, read the coordinate text of the locations from before the numbers into latitude and longitude. In the
// background for the same reason; until it has run, those locations are on no map.
builder.Services.AddHostedService<Shared.Infrastructure.Persistence.LocationBackfillService>();

// Report facts (roadmap 1.21, D34): the first fill of every agency, the hourly refresh and the records a save queued.
// Registered here, in the one deployed host, so two processes never work the queue at once.
builder.Services.Configure<Shared.Infrastructure.Reports.ReportFactsWorkerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Reports.ReportFactsWorkerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Reports.ReportFactsWorker>();

// The areas of locations (roadmap 1.12, D18): which beat and district each agency's map puts each shared location in, worked out again when a
// location is saved or another map comes into force. Here, in the one deployed host, so two processes never write one row at once.
builder.Services.Configure<Shared.Infrastructure.Geofile.AreaWorkerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Geofile.AreaWorkerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Geofile.AreaWorker>();

// NIBRS submissions (roadmap 1.15, D18): builds each month's submission an agency asks for, in system mode, one scope per
// submission. Here, in the one deployed host, so two processes never build one submission at once.
builder.Services.Configure<Shared.Infrastructure.Nibrs.NibrsSubmissionWorkerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Nibrs.NibrsSubmissionWorkerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Nibrs.NibrsSubmissionWorker>();

// The NIBRS re-check (roadmap 1.15 PR 5a; 1.10N D14): re-evaluates an agency's accepted reports after a change of a setting
// the projection reads, which the save queues instead of doing. Here, in the one deployed host, so two processes never
// re-check one agency at once.
builder.Services.Configure<Shared.Infrastructure.Nibrs.NibrsRecheckWorkerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Nibrs.NibrsRecheckWorkerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Nibrs.NibrsRecheckWorker>();

// Roadmap 1G.0 (D5): real traffic with outside systems, both ways. Off unless the platform operator sets
// Interfaces__LiveTraffic=true, which waits for roadmap 1.6; the demo never sets it.
builder.Services.AddOptions<Modules.Records.Application.Interfaces.InterfaceHostOptions>()
    .BindConfiguration(Modules.Records.Application.Interfaces.InterfaceHostOptions.SectionName);

// Roadmap 1G.0 PR 2 (D8, D9, D32, D4): the inbound worker processes each stored message in system mode, pinned to its
// connection's agency, and the content cleaner deletes content past the agency's period and test messages after 7 days.
// Here, in the one deployed host, so two processes never work the same message at once.
builder.Services.Configure<Shared.Infrastructure.Interfaces.InboundMessageWorkerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Interfaces.InboundMessageWorkerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Interfaces.InboundMessageWorker>();
builder.Services.Configure<Shared.Infrastructure.Interfaces.InterfaceContentCleanerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Interfaces.InterfaceContentCleanerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Interfaces.InterfaceContentCleaner>();

// Roadmap 1G.0 (D17; automatic acceptance): answers the incoming data the engine may accept itself, on the connections and kinds an agency has turned on.
builder.Services.Configure<Shared.Infrastructure.Interfaces.AcceptanceWorkerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Interfaces.AcceptanceWorkerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Interfaces.AcceptanceWorker>();

// Roadmap 1G.0 PR 12b (D21, D22): the delivery worker sends each record that is due on a live connection, by the agency's rules and the
// release decision, or holds it back. A connector that reaches a real system is sent nothing while Interfaces:LiveTraffic is off.
builder.Services.Configure<Shared.Infrastructure.Interfaces.OutboundDeliveryWorkerOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Interfaces.OutboundDeliveryWorkerOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Interfaces.OutboundDeliveryWorker>();

// Roadmap 1G.1 (D12, D28): lets go of the answers of the state system that nobody may read any more, and ends the lookups a stop of
// the host caught. It sends nothing. The answers are held in this host's memory, so it runs here, in the one deployed host.
builder.Services.AddHostedService<Shared.Infrastructure.Lookups.LookupSweeper>();

// Roadmap 1G.0 PR 3 (D29): writes the counts of outside systems' refused calls to the audit trail, and disables keys not used
// for 90 days. In the host that serves the systems routes, whose calls it counts.
builder.Services.Configure<Shared.Infrastructure.Interfaces.Keys.InterfaceKeyWatchOptions>(
    builder.Configuration.GetSection(Shared.Infrastructure.Interfaces.Keys.InterfaceKeyWatchOptions.SectionName));
builder.Services.AddHostedService<Shared.Infrastructure.Interfaces.Keys.InterfaceKeyWatch>();

// Test-data generation is refused outside demo mode (issue #125). Same default as above.
builder.Services.Configure<Modules.Records.Application.Abstractions.DemoModeOptions>(
    o => o.Enabled = builder.Configuration.GetValue("Demo:Enabled", true));

// Override ITenantProvider and ICurrentUserContext with Blazor-aware implementations for pages and circuits.
// IHttpContextAccessor.HttpContext is null during Blazor Server SignalR interactions; BlazorTenantProvider
// falls back to AuthenticationStateProvider for claims. Requests to the HTTP API (/api) get HttpTenantProvider and
// HttpCurrentUserContext instead: the jurisdiction claim and the agency the signed-in session works in, which
// SessionStateMiddleware resolves from the server's session row (roadmap 1.25; classic B0, D4).
// AddRecordsApi registers both pairs and chooses per request scope.
builder.Services.AddRecordsApi();

// Roadmap 1.4: every audit row names where its request came from (Web or Api, address, session).
builder.Services.AddScoped<CircuitClientAddress>();
builder.Services.AddScoped<Modules.Records.Application.Abstractions.Audit.IAuditOrigin, UiAuditOrigin>();
// A request still running when its circuit closes (a tab closed while the page loads) is the caller leaving, not an
// audit failure: the handler marks the circuit closed before Blazor disposes its scope (see CircuitCloseHandler).
// Roadmap 1.6D: it also waits for the circuit's running requests first, so Blazor does not dispose the records contexts
// they read through. Every ISender the host hands out counts its requests in the scope's CircuitRequests.
builder.Services.AddScoped<CircuitRequests>();
builder.Services.Replace(ServiceDescriptor.Transient<MediatR.ISender, CircuitTrackingSender>());
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, CircuitCloseHandler>();

// Re-checks open circuits so a deactivated user's live session ends without a page reload.
builder.Services.AddScoped<
    Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider,
    RevalidatingIdentityAuthenticationStateProvider>();

builder.Services.AddScoped<ICitationService, CitationService>();
builder.Services.AddScoped<IActiveAgencyContext, ActiveAgencyContext>();
builder.Services.AddScoped<IAgencyClock, AgencyClock>();
builder.Services.AddScoped<IAgencyStateService, AgencyStateService>();
builder.Services.AddScoped<IAgencyConfigurationService, AgencyConfigurationService>();
builder.Services.AddScoped<IPicklistService, PicklistService>();
// A release copy is drawn inside its issue command (roadmap 1.19).
builder.Services.AddSingleton<Modules.Records.Application.Release.Copies.IReleaseCopyRenderer, Modules.Records.UI.Printing.ReleaseCopyPdfRenderer>();
builder.Services.AddSingleton<Modules.Records.Application.Release.Letters.IReleaseLetterRenderer, Modules.Records.UI.Printing.ReleaseLetterPdfRenderer>();
builder.Services.AddSingleton<Modules.Records.Application.Arrests.Affidavits.IAffidavitRenderer, Modules.Records.UI.Printing.AffidavitPdfRenderer>();
// So is a filing packet that goes with its files (roadmap 1.8, D26).
builder.Services.AddSingleton<Modules.Records.Application.Cases.Filing.IFilingPacketRenderer, Modules.Records.UI.Printing.FilingPacketPdfRenderer>();
builder.Services.AddSingleton<Modules.Records.Application.Reports.Public.IPublicOutputRenderer, Modules.Records.UI.Printing.PublicOutputPdfRenderer>();
builder.Services.AddScoped<INameIndexReviewService, NameIndexReviewService>();
builder.Services.AddScoped<ILocationService, LocationService>();
builder.Services.AddScoped<Modules.Records.UI.Printing.ICitationTexasPrintModelBuilder, Modules.Records.UI.Printing.CitationTexasPrintModelBuilder>();
builder.Services.AddScoped<IKeyboardShortcutService, KeyboardShortcutService>();
builder.Services.AddScoped<IHotkeyConfigService, HotkeyConfigService>();
builder.Services.AddScoped<IGoogleMapsConfigService, GoogleMapsConfigService>();
builder.Services.AddScoped<IAdminService, AdminService>();
// The audit status the layout's alert banner and the Logs page's integrity panel share in a circuit (roadmap 1.4 PR 6c).
builder.Services.AddScoped<AuditStatusState>();
// Behind recording proxies: they read and write AuthDbContext without MediatR, so every call is audited here (1.4, D15).
builder.Services.AddAuditedAdminService<IJurisdictionManagementService, JurisdictionManagementService>();
builder.Services.AddAuditedAdminService<IAgencyManagementService, AgencyManagementService>();
// Agency setup goes through MediatR, so the pipeline audits it.
builder.Services.AddScoped<IAgencySetupService, AgencySetupService>();
// Its caller, read from the circuit in a circuit and from the request on /api (classic B1a).
builder.Services.AddScoped<UserAdministrationCaller>();
builder.Services.AddAuditedAdminService<IUserManagementService, UserManagementService>();
// User administration's requests (classic B1a) reach the same service, and so its rules, through this port.
builder.Services.AddScoped<Modules.Records.Application.Abstractions.IUserAccountAdministration, UserAccountAdministration>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddRecordsHealthChecks();
builder.Services.AddSecurityTxt();
builder.Services.AddOptions<SecurityHeadersOptions>().BindConfiguration(SecurityHeadersOptions.SectionName);
builder.Services.AddOptions<OfflineOptions>().BindConfiguration(OfflineOptions.SectionName);

RecordsAuthorizationPolicies.RegisterPolicies(builder.Services);

// Roadmap 1.5 PR 3a: a clock end-to-end tests can move forward, in a Development host only (scripts/run-local-demo.sh
// --test-clock); every other host keeps the system's.
builder.Services.AddTestClock(builder.Environment);

var app = builder.Build();

// Roadmap 1G.0 (D1): the connector registry is built now, so a connector whose descriptor is incomplete, or a key used twice,
// stops the host at start (and a deploy rolls back) rather than failing the first interface request.
app.Services.GetRequiredService<Modules.Records.Application.Interfaces.IInterfaceConnectorRegistry>();

// Roadmap 1.5 PR 4: a logon notice setting to correct is said at start, not first at somebody's sign-in. It stops nothing.
foreach (var problem in app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Shared.Infrastructure.Identity.SignInSecurityOptions>>()
             .Value.LogonNotice.Problems())
{
    app.Logger.LogWarning("{Problem}", problem);
}
// Roadmap 1.5 PR 7a (D18): so is each sign-in setting looser than the CJIS Security Policy. A warning, not critical: CI runs with some.
foreach (var looser in SignInHostSettings.LooserThanPolicy(app.Services))
{
    app.Logger.LogWarning("Below the CJIS Security Policy: {Setting}", looser);
}

// First, so every response (error pages, static files, redirects) carries the headers (issue #133).
app.UseMiddleware<SecurityHeadersMiddleware>();

if (!app.Environment.IsDevelopment())
{
    // Pages/Error.cshtml renders a friendly page with the request id (issue #94).
    // In a scope of its own, as the status pages below, so that RequestScopeDrainMiddleware can close the failed
    // request's scope and still let the error page run.
    app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandlingPath = "/Error", CreateScopeForErrors = true });
    app.UseHsts();
    // Never a redirect for an outside system's call (roadmap 1G.0 PR 11): it would send its key to the address again, and a client
    // that follows one from http:// has sent it readable. Its call is answered where it came, and refused over http://.
    app.UseWhen(http => !Modules.Records.UI.Api.ApiRoutes.IsSystemsRequest(http), web => web.UseMiddleware<CanonicalHostRedirectMiddleware>());
}

// Unknown URLs never reach the Blazor Router under MapRazorComponents, so without this they rendered
// as a blank, untitled 404. Re-execute empty-bodied error responses (issue #94): a 404 goes to the app's
// not-found page inside the layout (Pages/NotFound.razor, at the literal /Error/404, issue #129), every
// other status code to Pages/Error.cshtml.
// A new service scope for the re-execution, so a Blazor page can render after another one has (a record page
// that answered 404): each needs its own NavigationManager.
app.UseStatusCodePagesWithReExecute("/Error/{0}", createScopeForStatusCodePages: true);
// Next to it, so it runs in the re-executed status page's scope as well as the request's: neither scope is disposed
// while a MediatR request a page's component sent is still reading through its records context (roadmap 1.6D).
app.UseMiddleware<RequestScopeDrainMiddleware>();
// The status page is rendered as a GET, so a form posted to an unknown address gets the 404 page, not a
// 400 from the not-found page's antiforgery check.
app.UseMiddleware<StatusPageAsGetMiddleware>();

// HTTP API requests (/api) get problem details for every error, never the HTML error pages above (roadmap 1.25).
app.UseRecordsApiErrors();

app.UseWhen(http => !Modules.Records.UI.Api.ApiRoutes.IsSystemsRequest(http), web => web.UseHttpsRedirection());

app.BlockLegacyUploadPaths(); // must precede UseStaticFiles
app.UseWebAppIndexNoStore(); // likewise: /app/index.html by name is never cached
app.UseServiceWorker(); // likewise: the app's service worker and its files, whatever state the session is in (roadmap 3.10)
app.UseStaticFiles();
app.MapStaticAssets();

app.UseAuthentication();
// A person's session, on everything but the systems routes: an outside system calls with a key and has none (roadmap 1G.0, D25).
app.UseWhen(http => !Modules.Records.UI.Api.ApiRoutes.IsSystemsRequest(http), person =>
{
    // Roadmap 1.5 (D1, D2): a cookie whose session the server no longer holds open is refused before anything else reads it.
    person.UseMiddleware<SessionStateMiddleware>();
    // Roadmap 1.5 (D14): a session that must set a new password reaches only /account/set-password, before enrolment.
    person.UseMiddleware<MustChangePasswordMiddleware>();
    person.UseMiddleware<MfaEnforcementMiddleware>();
});
app.UseMiddleware<ApplicationMaintenanceMiddleware>();
app.UseAuthorization();
// Only endpoints that name a policy (such as the search's two at once per user) are limited here. Sign-in, unlock and set-password count
// wrong tries themselves, pages and API alike (SignInThrottle, roadmap 1.5 PR 7a).
app.UseRateLimiter();
app.UseAntiforgery();

app.MapRazorPages();
app.MapMugshotEndpoints();
app.MapRecordsApi();
app.MapRecordsHealthChecks();
app.MapSecurityTxt();
app.MapTestClock(app.Environment);
app.MapWebApp();
// The removed classic pages' addresses, each a redirect to its React screen with the page's policies (classic retirement A1).
app.MapClassicRedirects();
// Roadmap 1.5 (D15): the removed Blazor change-password page's address, still the header's link and in bookmarks, goes to
// the Razor page that replaced it (which asks for a signed-in user). A temporary redirect, never cached.
app.MapMethods(SetPasswordModel.OldPagePath, [HttpMethods.Get, HttpMethods.Head], (HttpContext context) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        return Results.Redirect(context.Request.PathBase + SetPasswordModel.PagePath);
    })
    .ExcludeFromDescription();
app.MapRazorComponents<Modules.Records.UI.App>()
    .AddInteractiveServerRenderMode();

var dbProvider = DatabaseProviderResolver.Resolve(app.Configuration);

bool recordsDatabaseEmpty;
if (dbProvider == DatabaseProvider.Sqlite)
{
    // For the tests only, since the 1.6D cutover (Documents/specs/1.6D-postgresql.md, section 6): the demo and every
    // deployment run PostgreSQL, and SQLite has no migration set, so its schema comes from the model, as the
    // integration tests build theirs.
    using var scope = app.Services.CreateScope();
    // A test database is created here or not at all, so "created now" is "empty".
    recordsDatabaseEmpty = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
    await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreatedAsync();
}
else
{
    // PostgreSQL, the only other provider (roadmap 1.6D, Documents/specs/1.6D-postgresql.md). Waits for the server (on
    // the demo host the app does not depend on the database container), then creates the databases if they are
    // missing and migrates both.
    recordsDatabaseEmpty = await PostgresDatabaseStartup.PrepareAsync(
        app.Services,
        app.Configuration,
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(PostgresDatabaseStartup)));
}

// Roadmap 3.10: the list of numbers in use, by which the database refuses a second use of an incident's, an arrest's or a citation's. Here, before
// anything can create a record, and at every start: an older image, run again after a rollback, writes records without it. A failure stops the start.
await RecordNumberList.RunAsync(app.Services, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(RecordNumberList)));

// Roadmap 1.4 PR 5: the audit key ring, and the epoch of the audit chain heads (a new one when the records database holds
// nothing, as after the demo's reset), before anything below writes an audit row.
await Shared.Infrastructure.Audit.Integrity.AuditIntegrityStartup.RunAsync(app.Services, recordsDatabaseEmpty);

// Roadmap 1.6 D13 (c), built by 1G.0 PR 2 (D30): the field key ring (accounts database, keys wrapped by Data Protection),
// loaded before the host serves anything, so a key that cannot be read is replaced and logged at start, not mid-request.
await app.Services.GetRequiredService<Shared.Infrastructure.Security.FieldKeyRing>().EnsureLoadedAsync();

// One-time, idempotent: point mugshots uploaded while images were public static files
// (/uploads/mugshots/...) at the authorized /mugshots/{id} endpoint. No-op once clean.
await LegacyMugshotUrlRepair.RepairAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacyMugshotUrlRepair)));

if (app.Environment.IsDevelopment())
{
    // Dev-user seeding is intentionally limited to local development.
    // Production deployments should provision real users explicitly.
    using var scope = app.Services.CreateScope();
    await SeedDevelopmentUsersAsync(scope.ServiceProvider);
}

// One-time, idempotent (roadmap 1.3): the restrictions and access grants of records from before them. Runs in system
// mode and leaves it before the host starts, so no request ever inherits it.
await Shared.Infrastructure.Persistence.RecordRestrictionBackfill.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.RecordRestrictionBackfill)));

// At every start, for as long as the old list of descriptions stands (roadmap 1.29 PR 2b-1): what it holds and the history of names does not yet.
await Shared.Infrastructure.Persistence.NameDescriptorCopy.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.NameDescriptorCopy)));

// Once (roadmap 1.4, the PR 5c follow-up, the owner's ruling of 6 December): audit.manage for each Admin role an agency
// edited before PR 5c, whose change rows the application writes and MACs, so after the audit key ring above.
await Shared.Infrastructure.Persistence.EditedAdminAuditManageGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedAdminAuditManageGrant)));

// Once each (roadmap 1.3 PR 6), writing their change rows through the application, so after the audit key ring, and before
// the demo seeder: existing agencies' unchanged roles kept on their legacy basis (D26; nothing on a records database empty at
// this start, which gets the new defaults), the permissions later added to defaults given to edited roles (the owner's
// rulings of 6 December 2026), and the contributor grants that only opening a narrative had written ended (#512).
await Shared.Infrastructure.Persistence.LegacyRoleBasis.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.LegacyRoleBasis)),
    recordsDatabaseEmpty);
await Shared.Infrastructure.Persistence.EditedRoleDefaultsGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedRoleDefaultsGrant)));
// Once (roadmap 1.11 PR 2): the evidence permissions nobody could otherwise give an edited role, written as the previous step
// writes its rows, and before the demo seeder.
await Shared.Infrastructure.Persistence.EditedRoleEvidenceGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedRoleEvidenceGrant)));
// Once (roadmap 1.15, D23): nibrs.submit for the Records and records supervisor roles an agency edited, which no one in
// such an agency could otherwise give (restricted access; D37).
await Shared.Infrastructure.Persistence.EditedRecordsRoleNibrsSubmitGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedRecordsRoleNibrsSubmitGrant)));
// Once (roadmap 1G.0 PR 1, D35): the interface engine's permissions an edited Admin role's default gained, and a call's
// remarks (restricted access) for the edited roles whose defaults hold them, which nobody could otherwise give.
await Shared.Infrastructure.Persistence.EditedRoleInterfaceGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedRoleInterfaceGrant)));
// Once (roadmap 1G.1 PR 18a, D6): the permissions of state and national lookups for the roles an agency edited, as their defaults
// hold them; nearly all are restricted access, which nobody there could otherwise give.
await Shared.Infrastructure.Persistence.EditedRoleLookupGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedRoleLookupGrant)));
// At each start (roadmap 1G.0 PR 22, automatic acceptance, A27): the checkbox "Accept incoming data automatically" as the release
// before left it, where that differs from the rules by kind this release keeps. Goes with PR 25.
await Shared.Infrastructure.Interfaces.AcceptanceCarryOver.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Interfaces.AcceptanceCarryOver)));
// Once (roadmap 1.17 PR 2, D16; the owner's answer to its open question 11): the field contact permissions given to the roles an
// agency edited, as their defaults hold them.
await Shared.Infrastructure.Persistence.EditedRoleFieldContactGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedRoleFieldContactGrant)));
// Once (roadmap 1.12 PR 5a, D27): admin.geofile for each Admin role an agency edited, which nobody there could otherwise give.
await Shared.Infrastructure.Persistence.EditedAdminGeofileGrant.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.EditedAdminGeofileGrant)));
await Shared.Infrastructure.Persistence.StrayContributorGrantCleanup.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.StrayContributorGrantCleanup)));
// Once (classic A3b, the owner's ruling of 13 December, about 15:34): the retired demo.test-data taken off the roles an agency
// edited that still store it, each with its change row written through the application, so after the audit key ring.
await Shared.Infrastructure.Persistence.RetiredPermissionCleanup.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.RetiredPermissionCleanup)));
// At every start (roadmap 1.13, D4, A1, A2): the items of the retired organization picklists switched off, each with its change
// row written through the application, so after the audit key ring and before the demo seeder; it writes only where it finds an
// item on, so one an older image switched back on during a rollback goes off again.
await Shared.Infrastructure.Persistence.RetiredOrganizationPicklists.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.RetiredOrganizationPicklists)));
// Once (roadmap 1.13, D22, A1): the organization picklist defaults (legal and trade names, premises, the organization identifier
// types) added to each existing agency that holds items of their lists, each with its change row written through the
// application, so after the audit key ring and before the demo seeder.
await Shared.Infrastructure.Persistence.OrganizationPicklistDefaults.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.OrganizationPicklistDefaults)));
// Once (roadmap 1.17 PR 2): the three field contact picklists added to each existing agency that holds none of them, each item
// with its change row written through the application, so after the audit key ring and before the demo seeder.
await Shared.Infrastructure.Persistence.FieldContactPicklistSeed.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.FieldContactPicklistSeed)));
// Once (roadmap 3.11 PR 5): the rows agencies hold under the seven settings regions had first, from before an agency could hold
// one, which nothing read, reset, so that opening the settings to agencies brings none into use. A failure stops the start: an
// agency's shortcuts, name linking or close rules would otherwise change with nobody told.
await Shared.Infrastructure.Persistence.StrayRegionSettingRows.RunAsync(
    app.Services,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Shared.Infrastructure.Persistence.StrayRegionSettingRows)));

{
    using var scope = app.Services.CreateScope();
    var maintenanceCoordinator = scope.ServiceProvider.GetRequiredService<ApplicationMaintenanceCoordinator>();
    await maintenanceCoordinator.RunStartupMaintenanceAsync(scope.ServiceProvider);
}

// First Super user + standard roles on a fresh production database (opt-in via
// Bootstrap__SuperUserEmail / Bootstrap__SuperUserPassword; no-op once a Super exists).
await Modules.Records.UI.Setup.SuperUserBootstrapper.RunAsync(
    app.Services,
    app.Configuration,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SuperUserBootstrapper"));

// Seed the public demo account if enabled (default: enabled).
// Idempotent and best-effort — failures are logged but do not block startup.
if (app.Configuration.GetValue("Demo:Enabled", true))
{
    var demoLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DemoSeeder");

    // A mistyped module key must stop the demo, not leave an unfinished module showing (roadmap 1.3).
    Modules.Records.UI.Demo.DemoModules.Parse(app.Configuration[Modules.Records.UI.Demo.DemoModules.ConfigKey]);
    // The seeder builds records across restrictions, as the system (roadmap 1.3, D19); the scope ends before the host starts.
    bool seededNow;
    using (Modules.Records.Application.Abstractions.SystemAccess.Begin())
        seededNow = await DemoSeeder.SeedAsync(app.Services, demoLogger);

    // The year of history takes minutes, longer than the deploy waits for the app to answer: it is written once the host is listening,
    // and only on a database just filled (a nightly reset's). Off unless Demo:History:Enabled is true (app.env on the demo host). It starts
    // after Demo:History:DelaySeconds (300 unless set), so the reset's visitor check has run before the history is written under it.
    if (seededNow && app.Configuration.GetValue(DemoSeeder.HistoryEnabledConfigKey, false))
    {
        var delay = TimeSpan.FromSeconds(Math.Max(0, app.Configuration.GetValue("Demo:History:DelaySeconds", 300)));
        Task? history = null;
        app.Lifetime.ApplicationStarted.Register(() => history = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, app.Lifetime.ApplicationStopping);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await DemoSeeder.SeedHistoryAsync(app.Services, demoLogger, stop: app.Lifetime.ApplicationStopping);
        }));
        // The host disposes the database contexts the history writes through: wait (briefly) for it to see the stop and finish its step.
        app.Lifetime.ApplicationStopping.Register(() => history?.Wait(TimeSpan.FromSeconds(20)));
    }
}
else
{
    // Roadmap 1.5 PR 7a (D16): with the demo off, accounts and sessions left from when it was on have no exemption.
    await DemoSeeder.RetireAsync(app.Services, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DemoSeeder"));
}

app.Run();
return 0;

static async Task SeedDevelopmentUsersAsync(IServiceProvider services)
{
    // The accounts database was prepared above, by the provider's own startup path.
    var roleMgr = services.GetRequiredService<RoleManager<IdentityRole>>();
    var userMgr = services.GetRequiredService<UserManager<ApplicationUser>>();

    // Ensure roles exist
    foreach (var role in RoleNames.All)
    {
        if (!await roleMgr.RoleExistsAsync(role))
            await roleMgr.CreateAsync(new IdentityRole(role));
    }

    // Seed Super user (no jurisdiction/agency — manages system setup only)
    const string superEmail = "super@authority.local";
    var superUser = await userMgr.FindByEmailAsync(superEmail);
    if (superUser is null)
    {
        superUser = new ApplicationUser
        {
            UserName = superEmail,
            Email = superEmail,
            EmailConfirmed = true,
            FirstName = "System",
            LastName = "Super",
            IsActive = true,
        };
        await userMgr.CreateAsync(superUser, "Birch-Harbor-Compass-6");
        superUser = await userMgr.FindByEmailAsync(superEmail);
    }
    if (superUser is not null && !await userMgr.IsInRoleAsync(superUser, RoleNames.Super))
        await userMgr.AddToRoleAsync(superUser, RoleNames.Super);

    const string email = "admin@authority.local";
    var existing = await userMgr.FindByEmailAsync(email);

    if (existing is null)
    {
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = "Dev",
            LastName = "Admin",
            IsActive = true,
            JurisdictionId = new Guid("11111111-1111-1111-1111-111111111111"),
            AgencyId = new Guid("22222222-2222-2222-2222-222222222222"),
        };

        await userMgr.CreateAsync(user, "Maple-Quarry-Beacon-9");
        existing = await userMgr.FindByEmailAsync(email);
    }

    // Ensure dev user is in Admin role
    if (existing is not null && !await userMgr.IsInRoleAsync(existing, RoleNames.Admin))
        await userMgr.AddToRoleAsync(existing, RoleNames.Admin);
}

/// <summary>Public so the API tests can start this host with <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
