using Modules.Records.Application.Abstractions.Audit;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The real UI host (<c>Program</c>), started in the Production environment over in-memory SQLite. Everything is the
/// production wiring: Identity and its cookie, the MFA middleware, the MediatR pipeline with its authorization,
/// validation, lock-expiry and demo-quota behaviors, the tenant query filters and the migrations. Only the databases
/// (named shared-cache in-memory SQLite, kept alive by one open connection each) and the background services
/// (removed, so nothing races the test) differ. The demo seeder is off; each test class seeds its own users.
/// </summary>
public class ApiTestHost : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "Api-Test-Pass-1!";

    public static readonly Guid JurisdictionId = Guid.NewGuid();
    public static readonly Guid AgencyA = Guid.NewGuid();
    public static readonly Guid AgencyB = Guid.NewGuid();

    private readonly string _name = Guid.NewGuid().ToString("N");
    private SqliteConnection? _appKeepAlive;
    private SqliteConnection? _authKeepAlive;

    /// <summary>The demo quota the visitor test meets: records per window for a demo account.</summary>
    public const int DemoCreatesPerWindow = 2;

    private readonly string _photoDirectory = Directory.CreateTempSubdirectory("api-test-photos-").FullName;

    /// <summary>The attachments' files (roadmap 1.8): a temporary directory holding the store and its upload buffer.</summary>
    private readonly string _attachmentDirectory = Directory.CreateTempSubdirectory("api-test-attachments-").FullName;

    /// <summary>The attachment store's root, where a stored file is at its storage key.</summary>
    public string AttachmentStoreRoot => Path.Combine(_attachmentDirectory, "store");

    private string AppConnection => $"Data Source=api-app-{_name};Mode=Memory;Cache=Shared;Foreign Keys=True";
    private string AuthConnection => $"Data Source=api-auth-{_name};Mode=Memory;Cache=Shared;Foreign Keys=True";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Held open for the host's lifetime: a shared-cache in-memory database lives while any connection is open.
        _appKeepAlive ??= Open(AppConnection);
        _authKeepAlive ??= Open(AuthConnection);

        builder.UseEnvironment(Environments.Production);
        builder.UseSetting("DefaultDatabaseProvider", "Sqlite");
        builder.UseSetting("ConnectionStrings:SqliteAppConnection", AppConnection);
        builder.UseSetting("ConnectionStrings:SqliteAuthConnection", AuthConnection);
        builder.UseSetting("Demo:Enabled", "false");
        // Photos a test host saves (the demo seed's) go to a temporary directory, not the source tree's App_Data.
        builder.UseSetting("Mugshots:StoragePath", _photoDirectory);
        builder.UseSetting("Attachments:StoragePath", AttachmentStoreRoot);
        builder.UseSetting("Demo:RateLimit:MaxCreatesPerWindow", DemoCreatesPerWindow.ToString());
        builder.UseSetting("About:Enabled", "false");

        builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());

        // A test's accounts are made and signed in by the thousand, and nothing here is about what a password hash costs
        // to compute: at Identity's own count (100,000 rounds of PBKDF2) hashing was about a sixth of these tests'
        // processor time. The format, and everything else about sign-in, is the host's own.
        builder.ConfigureTestServices(services => services.Configure<PasswordHasherOptions>(options => options.IterationCount = 1));
    }

    private static SqliteConnection Open(string connectionString)
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    public async Task InitializeAsync()
    {
        // Starts the host: migrations run in Program, as on a first deploy.
        _ = Services;

        using var scope = Services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in RoleNames.All)
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));
        }

        // The test agencies' rows in the accounts database, as agency setup writes them: a session works only in an agency
        // the database holds, active and in its account's jurisdiction (classic B0, D4).
        await EnsureAgencyAsync(AgencyA, name: "Test Agency A", code: "TAA");
        await EnsureAgencyAsync(AgencyB, name: "Test Agency B", code: "TAB");
        await EnsureAgencyAsync(NewAgency, name: "Test New Agency", code: "TNA");

        // The test agencies open incident reports without review (roadmap 1.1); see SetAgencySettingAsync.
        foreach (var agency in new[] { AgencyA, AgencyB })
            await SetAgencySettingAsync(agency, Modules.Records.Domain.Common.ConfigurationKeys.ReportApprovalRequired,
                Modules.Records.Domain.Common.ReportApprovalTypes.None);

        // The test agencies had data before the default role set (roadmap 1.3 PR 6, D26): their eight older roles are kept on
        // their legacy basis, as the upgrade keeps an existing agency's, so these tests of the routes start from every grant
        // agency-wide. A test of the new defaults uses an agency of its own (NewAgency).
        foreach (var agency in new[] { AgencyA, AgencyB })
            await KeepRolesOnLegacyBasisAsync(agency);
    }

    /// <summary>An agency with no stored roles: it holds the default role set of 1.3 PR 6, with its scopes.</summary>
    public static readonly Guid NewAgency = Guid.NewGuid();

    /// <summary>
    /// Test arrangement only: the accounts database's row for <paramref name="agencyId"/>, active and in
    /// <paramref name="jurisdictionId"/> (the test jurisdiction unless named), as agency setup writes one, unless it has one.
    /// A session works only in an agency the database holds (classic B0, D4), so every account's agency needs its row.
    /// </summary>
    public async Task EnsureAgencyAsync(Guid agencyId, Guid? jurisdictionId = null, string name = "Test agency", string code = "TST")
    {
        if (agencyId == Guid.Empty)
            return;
        using var scope = Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        if (await accounts.Agencies.AnyAsync(a => a.Id == agencyId))
            return;
        accounts.Agencies.Add(Agency.CreateWithId(agencyId, jurisdictionId ?? JurisdictionId, name, code));
        await accounts.SaveChangesAsync();
    }

    /// <summary>Test arrangement only: keeps <paramref name="agencyId"/>'s eight older roles on their legacy basis (D26).</summary>
    public async Task KeepRolesOnLegacyBasisAsync(Guid agencyId)
    {
        await using (var connection = new SqliteConnection(AppConnection))
        {
            await connection.OpenAsync();
            await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
                new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                    .UseSqlite(connection).Options,
                new FixedTenant(JurisdictionId, agencyId),
                new NoDispatch());
            var stored = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                System.Linq.Queryable.Select(System.Linq.Queryable.Where(db.AgencyRoles, r => r.AgencyId == agencyId), r => r.RoleName));
            // A role the test already stored keeps its own list.
            foreach (var role in RoleNames.BeforeDefaultRoleSet.Except(stored))
            {
                var row = Modules.Records.Domain.Entities.AgencyRole.Create(JurisdictionId, agencyId, role);
                row.KeepOnLegacyBasis([]);
                row.ClearDomainEvents();
                db.AgencyRoles.Add(row);
            }
            await db.SaveChangesAsync();
        }
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
    }

    /// <summary>
    /// A new account in <paramref name="agencyId"/>, in <see cref="JurisdictionId"/> unless <paramref name="jurisdictionId"/>
    /// names another. With an authenticator key unless <paramref name="enrolMfa"/> is false.
    /// </summary>
    public async Task<TestAccount> CreateUserAsync(string role, Guid? agencyId = null, bool enrolMfa = true, bool demoVisitor = false, bool active = true,
        Guid? jurisdictionId = null, string? email = null)
    {
        await EnsureAgencyAsync(agencyId ?? AgencyA, jurisdictionId);
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        email ??= $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@api-tests.example";
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = role,
            LastName = "Tester",
            IsActive = active,
            JurisdictionId = jurisdictionId ?? JurisdictionId,
            AgencyId = agencyId ?? AgencyA,
        };
        Check(await users.CreateAsync(user, Password));
        Check(await users.AddToRoleAsync(user, role));
        if (demoVisitor)
            Check(await users.AddClaimAsync(user, new System.Security.Claims.Claim(DemoUserMatching.DemoVisitorClaimType, "true")));

        string? key = null;
        if (enrolMfa)
        {
            Check(await users.ResetAuthenticatorKeyAsync(user));
            key = await users.GetAuthenticatorKeyAsync(user);
            Check(await users.SetTwoFactorEnabledAsync(user, true));
        }

        return new TestAccount(Guid.Parse(user.Id), email, $"{role} Tester", key);
    }

    /// <summary>A client on HTTPS with its own cookie jar, so the Secure session cookie is kept and sent.</summary>
    public ApiClient NewClient() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true,
    }), NextCodeAsync);

    /// <summary>
    /// <paramref name="account"/>'s authenticator code, as if its last one had been used a while ago: a code works once (roadmap
    /// 1.5 PR 5a), and a test signs one account in many times within the half minute a code is shown.
    /// </summary>
    public async Task<string> NextCodeAsync(TestAccount account)
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>().Users
            .Where(u => u.Id == account.UserId.ToString())
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)null));
        return Totp.Code(account.AuthenticatorKey!);
    }

    /// <summary>A client signed in as <paramref name="account"/>, second factor included, holding a fresh antiforgery token.</summary>
    public async Task<ApiClient> SignedInAsync(TestAccount account)
    {
        var client = NewClient();
        var response = await client.SignInAsync(account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    /// <summary>
    /// Test arrangement only: moves an incident out of Draft in the incident table. Opening goes through the agency's
    /// required fields and is not part of this API slice; the lock rule under test applies to every status but Draft.
    /// </summary>
    public async Task SetIncidentStatusAsync(Guid incidentId, Modules.Records.Domain.Common.RecordStatus status)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Incidents SET Status = $status WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$status", (int)status);
        command.Parameters.AddWithValue("$id", incidentId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>
    /// Test arrangement only: sets a (deleted) arrest's status as stored, for an arrest deleted before only a draft could be
    /// (the owner's rule of 26 November 2026), which a restore still brings back.
    /// </summary>
    public async Task SetArrestStatusAsync(Guid arrestId, Modules.Records.Domain.Common.RecordStatus status)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Arrests SET Status = $status WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$status", (int)status);
        command.Parameters.AddWithValue("$id", arrestId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>
    /// Test arrangement only: two arrests with one number, from before a second use was refused (roadmap 3.10), as a start of the server then lists them. The first
    /// keeps its number and is first.
    /// </summary>
    public async Task ShareArrestNumberAsync(Guid first, Guid second)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        const string number = "(SELECT a.ArrestNum FROM Arrests a WHERE upper(a.Id) = upper($first))";
        command.CommandText = $"UPDATE Arrests SET ArrestNum = {number} WHERE upper(Id) = upper($second); "
            + $"UPDATE ArrestReadModels SET ArrestNum = {number} WHERE upper(Id) = upper($second); "
            + "UPDATE RecordNumbersInUse SET Occurrence = 2, Number = (SELECT n.Number FROM RecordNumbersInUse n WHERE upper(n.RecordId) = upper($first)) "
            + "WHERE upper(RecordId) = upper($second);";
        command.Parameters.AddWithValue("$first", first.ToString());
        command.Parameters.AddWithValue("$second", second.ToString());
        Assert.Equal(3, await command.ExecuteNonQueryAsync());
    }

    /// <summary>
    /// Changes what <paramref name="role"/> holds in <paramref name="agencyId"/>, as an agency does on its Roles page;
    /// <paramref name="unseen"/> are permissions its default did not hold yet, so they are pending (roadmap 1.3R, R9).
    /// </summary>
    public async Task SetAgencyRolePermissionsAsync(Guid agencyId, string role, IReadOnlyCollection<string> permissions,
        Guid? jurisdictionId = null, params string[] unseen)
    {
        var jurisdiction = jurisdictionId ?? JurisdictionId;
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(jurisdiction, agencyId),
            new NoDispatch());
        var agencyRole = await db.AgencyRoles.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == role);
        if (agencyRole is null)
        {
            agencyRole = Modules.Records.Domain.Entities.AgencyRole.Create(jurisdiction, agencyId, role);
            db.AgencyRoles.Add(agencyRole);
        }
        // Against the default grants as stored (1.3 PR 6 narrows some) and what a legacy role holds: a list of names is the
        // role held agency-wide.
        agencyRole.SetPermissions(permissions,
            [.. Modules.Records.Application.Roles.RoleGrants.StoredDefaults(role)
                .Where(g => !unseen.Contains(Modules.Records.Domain.Entities.AgencyRole.PermissionOf(g)))],
            Modules.Records.Application.Roles.RoleGrants.StoredFallback(agencyRole), savedByEditor: unseen.Length > 0);
        await db.SaveChangesAsync();

        // Written around the roles command, so drop the agency's cached roles as it does.
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
    }

    /// <summary>
    /// Test arrangement only: a field contact (roadmap 1.17) <paramref name="author"/> recorded in <paramref name="agencyId"/>,
    /// saved directly, so that a test decides its author and its people without the entry's rules.
    /// </summary>
    public async Task<Guid> AddFieldContactAsync(Guid agencyId, Guid author, params Modules.Records.Domain.Entities.FieldContactPersonInput[] persons)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        var place = new LocationFactory().Create(JurisdictionId, "Main " + Guid.NewGuid().ToString("N")[..6], "Austin");
        db.Locations.Add(place);
        await db.SaveChangesAsync();
        var contact = TestFieldContacts.New(JurisdictionId, agencyId, place.Id, author, persons);
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        return contact.Id;
    }

    /// <summary>
    /// Test arrangement only: a call for service (roadmap 1G.0) dispatch sent <paramref name="agencyId"/>, saved directly, of a type its
    /// crosswalk does not answer: taken as about a child, so hidden from patrol.
    /// </summary>
    public async Task<(Guid Id, string Number)> AddCallAsync(Guid agencyId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        var received = new DateTime(2026, 12, 20, 20, 5, 0, DateTimeKind.Utc);
        var dispatch = Modules.Records.Domain.Entities.Interfaces.InterfaceConnection.Create(
            JurisdictionId, agencyId, "loopback", "Dispatch " + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid(), received);
        var call = Modules.Records.Domain.Entities.Interfaces.CallForService.Receive(JurisdictionId, agencyId, dispatch.Id, 1,
            new Modules.Records.Domain.Entities.Interfaces.CallForServiceDetails
            {
                CallNumber = "26-" + Guid.NewGuid().ToString("N")[..8], CallReceivedUtc = received, TypeReceived = "RUNAWAY", TypeReceivedKey = "RUNAWAY",
            },
            new Modules.Records.Domain.Entities.Interfaces.CallUpdateStamp(null, null, received, 0), received);
        db.AddRange(dispatch, call);
        await db.SaveChangesAsync();
        return (call.Id, call.CallNumber);
    }

    /// <summary>
    /// Test check only: the audit rows written for a user (roadmap 1.4), oldest first, once the refusal drain has decided
    /// every refused attempt queued so far (#505), as the host's background service does within seconds.
    /// </summary>
    public async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> AuditRowsForAsync(Guid userId)
    {
        await Services.GetRequiredService<Modules.Records.Application.Common.Audit.RestrictedRefusalProcessor>().DrainAsync(CancellationToken.None);
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, AgencyA),
            new NoDispatch());
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            db.AuditLogReadModels.Where(a => a.UserId == userId).OrderBy(a => a.OccurredOnUtc));
    }

    /// <summary>Test check only: how many audit rows, of any user or agency, carry <paramref name="text"/> in their message or payload.</summary>
    public async Task<long> AuditRowsContainingAsync(string text)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM AuditTrailEntries WHERE instr(Message, $text) > 0 OR instr(Payload, $text) > 0";
        command.Parameters.AddWithValue("$text", text);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// The same, but for the old and new values a change's row keeps beside its event (1.4, "Old and new values"): how many rows
    /// say <paramref name="text"/> to a reader who is shown no values.
    /// </summary>
    public async Task<int> AuditRowsSayingAsync(string text)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Message, Payload FROM AuditTrailEntries WHERE instr(Message, $text) > 0 OR instr(Payload, $text) > 0";
        command.Parameters.AddWithValue("$text", text);
        await using var rows = await command.ExecuteReaderAsync();
        var saying = 0;
        while (await rows.ReadAsync())
            if ((rows.GetString(0) + AuditLogValues.WithoutValues(rows.GetString(1))).Contains(text, StringComparison.Ordinal))
                saying++;
        return saying;
    }

    /// <summary>
    /// Test arrangement only: sends a MediatR request as <paramref name="account"/> would through <c>/api</c>, for a step
    /// no route sends yet (a NIBRS offense or an arrest's NIBRS fields, whose routes come with roadmap 1.2 PR 6b): in a
    /// request scope of its own whose HTTP context is an API request carrying the account's principal (from the app's
    /// claims factory), so the tenant, the user and the whole pipeline (permissions, validation, audit) are those of an
    /// API request. The context is set before anything resolves the tenant provider, which is chosen per scope by path, and
    /// carries the agency a new session of the account works in.
    /// </summary>
    public Task<T> SendAsAsync<T>(TestAccount account, MediatR.IRequest<T> request) => InApiScopeAsync(account, sender => sender.Send(request));

    /// <inheritdoc cref="SendAsAsync{T}(TestAccount, MediatR.IRequest{T})"/>
    public Task SendAsAsync(TestAccount account, MediatR.IRequest request) => InApiScopeAsync(account, async sender =>
    {
        await sender.Send(request);
        return true;
    });

    private Task<T> InApiScopeAsync<T>(TestAccount account, Func<MediatR.ISender, Task<T>> send) =>
        InApiScopeAsync(account, services => send(services.GetRequiredService<MediatR.ISender>()));

    /// <summary>
    /// Test arrangement only: runs <paramref name="act"/> with the services of a request scope that is
    /// <paramref name="account"/>'s API request, as <see cref="SendAsAsync{T}(TestAccount, MediatR.IRequest{T})"/> makes it.
    /// </summary>
    public async Task<T> InApiScopeAsync<T>(TestAccount account, Func<IServiceProvider, Task<T>> act)
    {
        using var scope = Services.CreateScope();
        var services = scope.ServiceProvider;
        var accessor = services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        http.Request.Host = new Microsoft.AspNetCore.Http.HostString("localhost");
        http.Request.Path = Modules.Records.UI.Api.ApiRoutes.V1 + "/test-arrangement";
        accessor.HttpContext = http;
        try
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(account.Email) ?? throw new InvalidOperationException($"No account {account.Email}.");
            // In the account's session, as a browser's request is: the session gate refuses a browser's user without one.
            http.User = WithSession(
                await services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user),
                await OpenSessionAsync(account));
            // The agency a new session of the account works in (classic B0, D3, D4), as SessionStateMiddleware would put it.
            if (await services.GetRequiredService<ActiveAgencySwitcher>().NewSessionAsync(user, http.User, CancellationToken.None) is { } active)
                http.Features.Set(active);
            return await act(services);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    /// <summary>Test arrangement only: makes <paramref name="userId"/> a member of <paramref name="agencyId"/> as well.</summary>
    public async Task AddMembershipAsync(Guid userId, Guid agencyId)
    {
        using var scope = Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        accounts.UserAgencies.Add(ApplicationUserAgency.Create(userId.ToString(), agencyId));
        await accounts.SaveChangesAsync();
    }

    /// <summary>
    /// Test arrangement only: takes <paramref name="agencyId"/> from <paramref name="userId"/>'s memberships straight in the
    /// database, without the security stamp the user administration rotates, so the session lives on and only the
    /// request's own check of its agencies can notice (classic B0, D4, D5).
    /// </summary>
    public async Task RemoveMembershipAsync(Guid userId, Guid agencyId)
    {
        using var scope = Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var user = userId.ToString();
        await accounts.UserAgencies.Where(m => m.UserId == user && m.AgencyId == agencyId).ExecuteDeleteAsync();
    }

    /// <summary>Test arrangement only: deactivates or reactivates an agency, as the Super pages do.</summary>
    public async Task SetAgencyActiveAsync(Guid agencyId, bool active)
    {
        using var scope = Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var agency = await accounts.Agencies.SingleAsync(a => a.Id == agencyId);
        agency.SetActive(active);
        await accounts.SaveChangesAsync();
    }

    /// <summary>
    /// Test arrangement only: <paramref name="account"/>'s latest open session, or a new one written for it as a sign-in
    /// writes it (roadmap 1.5, D1), for work a test sends as that account from a browser: an API request's scope or a
    /// circuit's, which the session gate checks (PR 3a) and refuses without a session. Returns its <c>sid</c>.
    /// </summary>
    public async Task<string> OpenSessionAsync(TestAccount account)
    {
        if ((await SessionsOfAsync(account.UserId)).LastOrDefault(s => s.EndedUtc is null) is { } open)
            return open.Id;

        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByIdAsync(account.UserId.ToString()) ?? throw new InvalidOperationException($"No account {account.Email}.");
        return await NewSessionAsync(scope.ServiceProvider, user);
    }

    /// <summary>
    /// Test arrangement only: a new open session of <paramref name="user"/>, written through the host's session store as a
    /// sign-in writes it, for any host built on <c>Program</c> (the PostgreSQL host's too). Returns its <c>sid</c>.
    /// </summary>
    public static async Task<string> NewSessionAsync(IServiceProvider services, ApplicationUser user)
    {
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var sessionId = SignInAuditRecorder.NewSessionId();
        await services.GetRequiredService<ISessionStore>().CreateAsync(new UserSession
        {
            Id = sessionId,
            UserId = user.Id,
            AgencyId = user.AgencyId == Guid.Empty ? null : user.AgencyId,
            JurisdictionId = user.JurisdictionId == Guid.Empty ? null : user.JurisdictionId,
            AuthenticationMethods = SessionMethods.Password,
            SignedInUtc = now,
            LastAuthenticatedUtc = now,
            LastActivityUtc = now,
        });
        return sessionId;
    }

    /// <summary>Test arrangement only: <paramref name="principal"/> carrying <paramref name="sessionId"/> as its <c>sid</c>.</summary>
    public static System.Security.Claims.ClaimsPrincipal WithSession(System.Security.Claims.ClaimsPrincipal principal, string sessionId)
    {
        ((System.Security.Claims.ClaimsIdentity)principal.Identity!).AddClaim(
            new System.Security.Claims.Claim(Modules.Records.Application.Abstractions.Audit.AuditClaims.SessionId, sessionId));
        return principal;
    }

    /// <summary>
    /// Test arrangement only: makes <paramref name="sessionId"/>'s last activity <paramref name="idleFor"/> ago, unlocked
    /// (roadmap 1.5 PR 3a), as a session left idle that long is, then drops this process's cached copy, so the next request
    /// decides its lock on the row.
    /// </summary>
    public async Task IdleAsync(string sessionId, TimeSpan idleFor)
    {
        using (var scope = Services.CreateScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
            var at = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime - idleFor;
            Assert.Equal(1, await accounts.UserSessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActivityUtc, at).SetProperty(x => x.LockedUtc, (DateTime?)null)));
        }
        await ForgetCachedSessionAsync(sessionId);
    }

    /// <summary>Test check only: <paramref name="userId"/>'s session rows, oldest first.</summary>
    public async Task<List<UserSession>> SessionsOfAsync(Guid userId)
    {
        using var scope = Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var user = userId.ToString();
        return await accounts.UserSessions.AsNoTracking().Where(s => s.UserId == user).OrderBy(s => s.SignedInUtc).ToListAsync();
    }

    /// <summary>
    /// Test arrangement only: writes a session's stored agency straight to the database (classic B0, D5), then drops this
    /// process's copy of the session, as any write through the store does, so the next request reads the row.
    /// </summary>
    public async Task SetStoredActiveAgencyAsync(string sessionId, Guid? agencyId)
    {
        using var scope = Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        await accounts.UserSessions.Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ActiveAgencyId, agencyId));
        await ForgetCachedSessionAsync(sessionId);
    }

    /// <summary>
    /// Test arrangement only: drops this process's cached copy of a session (<see cref="SessionStore.CacheLifetime"/>), by a
    /// write through the store that changes nothing (a reset of an agency no row holds).
    /// </summary>
    public async Task ForgetCachedSessionAsync(string sessionId)
    {
        var store = Services.GetRequiredService<ISessionStore>();
        Assert.False(await store.ClearActiveAgencyAsync(sessionId, "nobody", Guid.NewGuid()));
    }

    /// <summary>
    /// Test arrangement only: makes the account's sign-in <paramref name="ago"/> ago, its latest activity left as it is: a session in
    /// use whose password was given that long ago. Then drops this process's copy, so the next request reads the row.
    /// </summary>
    public async Task AgeSignInAsync(TestAccount account, TimeSpan ago)
    {
        var session = (await SessionsOfAsync(account.UserId)).Single(s => s.EndedUtc is null);
        using (var scope = Services.CreateScope())
        {
            var at = DateTime.UtcNow - ago;
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>().UserSessions
                .Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SignedInUtc, at).SetProperty(x => x.LastAuthenticatedUtc, at)));
        }
        await ForgetCachedSessionAsync(session.Id);
    }

    /// <summary>Test check only: every audit row about <paramref name="userId"/>'s doings, any agency or none, oldest first.</summary>
    public async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> AuditRowsOfAsync(Guid userId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, AgencyA),
            new NoDispatch());
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.AuditLogReadModels)
                .Where(a => a.UserId == userId).OrderBy(a => a.OccurredOnUtc));
    }

    /// <summary>Test check only: the agency that owns a record, read past every filter; null when there is no such row.</summary>
    public async Task<Guid?> RecordAgencyAsync(string table, Guid id)
    {
        Assert.Contains(table, new[] { "Incidents", "Arrests", "Citations", "Cases" });
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT AgencyId FROM {table} WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$id", id.ToString());
        return await command.ExecuteScalarAsync() is string agency ? Guid.Parse(agency) : null;
    }

    /// <summary>Test check only: every sign-in row (roadmap 1.4), any agency or none, oldest first.</summary>
    public Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> AuthenticationRowsAsync() =>
        RowsAsync(a => a.Category == AuditCategories.Authentication);

    /// <summary>Test check only: the rows of changes to a user's account (roadmap 1.4), whoever made them, oldest first.</summary>
    public Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> AccountRowsAboutAsync(Guid userId) =>
        RowsAsync(a => a.Category == AuditCategories.Account && a.AggregateId == userId);

    private async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> RowsAsync(
        System.Linq.Expressions.Expression<Func<Modules.Records.Application.ReadModels.AuditLogReadModel, bool>> which)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, AgencyA),
            new NoDispatch());
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.AuditLogReadModels)
                .Where(which).OrderBy(a => a.OccurredOnUtc));
    }

    /// <summary>
    /// Test arrangement only: sets an agency setting, as the settings page would. The two test agencies start with
    /// <c>ReportApprovalRequired</c> = <c>None</c> (roadmap 1.1), so tests that open incident reports through the API
    /// do so directly, as before review existed; a review test sets it back to <c>Incident,Supplement</c> here.
    /// </summary>
    public async Task SetAgencySettingAsync(Guid agencyId, string key, string value, Guid? jurisdictionId = null)
    {
        var jurisdiction = jurisdictionId ?? JurisdictionId;
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(jurisdiction, agencyId),
            new NoDispatch());
        var existing = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
            db.AgencyConfigurations, c => c.AgencyId == agencyId && c.Key == key);
        if (existing is null)
            db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(jurisdiction, agencyId, key, value));
        else
            existing.Update(value);
        await db.SaveChangesAsync();
    }

    /// <summary>Test arrangement only: turns on automatic linking of names on an FBI number for a jurisdiction.</summary>
    public async Task EnableNameAutoLinkingAsync(Guid jurisdictionId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(jurisdictionId, Guid.Empty),
            new NoDispatch());
        db.JurisdictionSettings.Add(new Modules.Records.Domain.Entities.JurisdictionSetting(
            jurisdictionId, Modules.Records.Domain.Common.ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"));
        await db.SaveChangesAsync();
    }

    /// <summary>Test arrangement only: saves a jurisdiction's Google Maps key (a jurisdiction with no configuration yet).</summary>
    public async Task SetGoogleMapsApiKeyAsync(Guid jurisdictionId, string key)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(jurisdictionId, Guid.Empty),
            new NoDispatch());
        var configuration = new Modules.Records.Domain.Common.JurisdictionConfiguration(jurisdictionId);
        configuration.UpdateGoogleMapsApiKey(key);
        db.JurisdictionConfigurations.Add(configuration);
        await db.SaveChangesAsync();
    }

    /// <summary>Test arrangement only: clears an account's first and last names, as an account created with an e-mail alone has.</summary>
    public Task ClearUserNamesAsync(Guid userId) => NameUserAsync(userId, string.Empty, string.Empty);

    /// <summary>Test arrangement only: a user's first and last name, as an account from before both were required may have them.</summary>
    public async Task NameUserAsync(Guid userId, string firstName, string lastName)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new InvalidOperationException("No such user.");
        user.FirstName = firstName;
        user.LastName = lastName;
        Check(await users.UpdateAsync(user));
    }

    /// <summary>Test arrangement only: adds an active value to one of an agency's picklists; its id.</summary>
    public async Task<Guid> AddPicklistItemAsync(Guid agencyId, string picklistType, string value, string label, bool active = true,
        Guid? jurisdictionId = null)
    {
        var jurisdiction = jurisdictionId ?? JurisdictionId;
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(jurisdiction, agencyId),
            new NoDispatch());
        var item = new Modules.Records.Domain.Entities.PicklistItem(jurisdiction, agencyId, picklistType, value, label, sortOrder: 1);
        if (!active)
            item.Deactivate();
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    /// <summary>
    /// Test arrangement only: adds a vehicle to the vehicle index as entered by <paramref name="agencyId"/>, without the
    /// vehicle API's checks (for other areas' tests); its id. With no VIN it is the agency's only (1.9 D1).
    /// </summary>
    public async Task<Guid> AddVehicleAsync(Guid agencyId, string? vin, int? modelYear = 2003, string? makeCode = "HOND", string? model = "Accord",
        string? primaryColorCode = null, string? secondaryColorCode = null)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        var vehicle = new Modules.Records.Domain.Entities.Vehicle(JurisdictionId, agencyId, new Modules.Records.Domain.Entities.VehicleDetails
        {
            VinState = vin is null ? Modules.Records.Domain.Common.VehicleVinStates.Unknown : Modules.Records.Domain.Common.VehicleVinStates.Known,
            Vin = vin,
            ModelYear = modelYear,
            MakeCode = makeCode,
            Model = model,
            PrimaryColorCode = primaryColorCode,
            SecondaryColorCode = secondaryColorCode
        }, DateTime.UtcNow.Date);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        return vehicle.Id;
    }

    /// <summary>
    /// Test arrangement only: an issued citation of <paramref name="agencyId"/> recording a vehicle with
    /// <paramref name="plate"/> (state unknown), written as the citation screens leave one, for the citation vehicle link
    /// (1.9 PR 7); its id.
    /// </summary>
    public async Task<Guid> AddIssuedCitationWithVehicleAsync(Guid agencyId, string plate)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        var citation = new Modules.Records.Domain.Entities.Citation(
            JurisdictionId, agencyId, "Speeding", new DateTime(2026, 10, 14, 9, 30, 0), "VL-" + Guid.NewGuid().ToString("N")[..10]);
        db.Citations.Add(citation);
        db.Entry(citation).Property(nameof(Modules.Records.Domain.Entities.Citation.IsIssued)).CurrentValue = true;
        db.CitationReadModels.Add(Modules.Records.Application.ReadModels.CitationReadModel.From(citation));
        db.CitationVehicles.Add(new Modules.Records.Domain.Entities.CitationVehicle(
            JurisdictionId, agencyId, citation.Id, plate, null, 2027, 2019, "Toyota", null, null, false, false));
        await db.SaveChangesAsync();
        return citation.Id;
    }

    /// <summary>
    /// Test arrangement only: makes a vehicle its entering agency's only (1.9 D1), as removing its last identifier would,
    /// without the guards that refuse it while a shared item names it. For tests of what other agencies are shown.
    /// </summary>
    public async Task MakeVehicleUnidentifiedAsync(Guid vehicleId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Vehicles SET IsIdentified = 0 WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$id", vehicleId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>Test arrangement only: makes one of an agency's picklists required on the record pages, as its admin page does.</summary>
    public async Task SetPicklistRequiredAsync(Guid agencyId, string picklistType)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        db.PicklistSettings.Add(new Modules.Records.Domain.Entities.PicklistSetting(JurisdictionId, agencyId, picklistType, isRequired: true));
        await db.SaveChangesAsync();
    }

    /// <summary>An arrest's id by its record number, read from the table: for a role that may create but not read.</summary>
    public async Task<Guid> ArrestIdAsync(long recordNumber)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM Arrests WHERE RecordNumber = $n";
        command.Parameters.AddWithValue("$n", recordNumber);
        return Guid.Parse((string)(await command.ExecuteScalarAsync())!);
    }

    /// <summary>
    /// Leaves a name's read-model row behind its record, as a save whose projection has not run yet does (its
    /// immediate dispatch failed, or has not finished): the name gets a new last name and a new content version
    /// straight in its table, with no event and no projection.
    /// </summary>
    /// <returns>The name's new content version.</returns>
    public async Task<Guid> SaveNameWithoutProjectingAsync(Guid nameId, string lastName)
    {
        var version = Guid.NewGuid();
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Names SET LastOrBusinessName = $name, ContentVersion = $version WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$name", lastName);
        command.Parameters.AddWithValue("$version", version.ToString().ToUpperInvariant());
        command.Parameters.AddWithValue("$id", nameId.ToString());
        if (await command.ExecuteNonQueryAsync() != 1)
            throw new InvalidOperationException($"Name {nameId} was not found.");
        return version;
    }

    /// <summary>Makes a name's read-model row one from before rows stored the content version (an empty version).</summary>
    public async Task ClearNameRowVersionAsync(Guid nameId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE NameReadModels SET ContentVersion = $empty WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$empty", Guid.Empty.ToString().ToUpperInvariant());
        command.Parameters.AddWithValue("$id", nameId.ToString());
        if (await command.ExecuteNonQueryAsync() != 1)
            throw new InvalidOperationException($"The read-model row of name {nameId} was not found.");
    }

    /// <summary>Test check only: the SSN a name stores, which no answer carries in full.</summary>
    public async Task<string?> StoredNameSsnAsync(Guid nameId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT SocialSecurityNumber FROM Names WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$id", nameId.ToString());
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>The SSN an arrest's arrestee snapshot stores, read from the table: what the API never answers in full.</summary>
    public async Task<string?> StoredArrestSnapshotSsnAsync(Guid arrestId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT SocialSecurityNumber FROM ArrestNameSnapshots WHERE upper(ArrestId) = upper($id)";
        command.Parameters.AddWithValue("$id", arrestId.ToString());
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>A citation's id by its record number, read from the table: for a role that may create but not read.</summary>
    public async Task<Guid> CitationIdAsync(long recordNumber)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM Citations WHERE RecordNumber = $n";
        command.Parameters.AddWithValue("$n", recordNumber);
        return Guid.Parse((string)(await command.ExecuteScalarAsync())!);
    }

    /// <summary>The SSN a citation's defendant snapshot stores, read from the table: what the API never answers in full.</summary>
    public async Task<string?> StoredCitationSnapshotSsnAsync(Guid citationId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT SocialSecurityNumber FROM CitationNameSnapshots WHERE upper(CitationId) = upper($id)";
        command.Parameters.AddWithValue("$id", citationId.ToString());
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>The docket number a citation's Texas details store, read from the table (null when it has none).</summary>
    public async Task<string?> StoredCitationDocketNumberAsync(Guid citationId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DocketNumber FROM CitationTexasDetails WHERE upper(CitationId) = upper($id)";
        command.Parameters.AddWithValue("$id", citationId.ToString());
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>
    /// Test arrangement only: adds an active citation-eligible Texas charge with a statute section to an agency's
    /// catalogue; its id.
    /// </summary>
    public async Task<Guid> AddCitationChargeAsync(Guid agencyId, string statuteCode, string statuteCitation, string description = "Test citation charge")
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        var charge = new Modules.Records.Domain.Entities.Charge(JurisdictionId, agencyId, Modules.Records.Domain.Common.UsStates.Texas,
            description, "Cat", "Group", "Person", NextUcrCode(), Modules.Records.Domain.Common.OffenseLevel.MisdemeanorUnspecified,
            isCitationEligible: true, statuteCode: statuteCode, statuteCitation: statuteCitation);
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private int _chargesAdded;

    /// <summary>A code no other charge of this host has, and no crime code: an agency's charges of one name are told apart by it.</summary>
    private string NextUcrCode() => $"{9000 + Interlocked.Increment(ref _chargesAdded)}";

    /// <summary>Test arrangement only: adds an active Texas charge to an agency's catalogue; its id.</summary>
    public async Task<Guid> AddChargeAsync(Guid agencyId, string description = "Test charge", bool active = true)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        var charge = new Modules.Records.Domain.Entities.Charge(JurisdictionId, agencyId, Modules.Records.Domain.Common.UsStates.Texas,
            description, "Cat", "Group", "Person", NextUcrCode(), Modules.Records.Domain.Common.OffenseLevel.MisdemeanorUnspecified, false);
        if (!active)
            charge.Deactivate();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    /// <summary>Test arrangement only: gives a charge the effective period a DPS offense code list import would.</summary>
    public async Task SetChargeEffectivePeriodAsync(Guid chargeId, DateOnly? from, DateOnly? to)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Charges SET EffectiveFrom = $from, EffectiveTo = $to WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$from", (object?)from?.ToString("yyyy-MM-dd") ?? DBNull.Value);
        command.Parameters.AddWithValue("$to", (object?)to?.ToString("yyyy-MM-dd") ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", chargeId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>
    /// Runs the read-model rebuild the maintenance coordinator runs for a jurisdiction, directly, as it does (it is
    /// system maintenance, not a user's request).
    /// </summary>
    public async Task RebuildReadModelsAsync(Guid agencyId)
    {
        // One at a time: the rebuild is held per jurisdiction across every host in the process, and each caller uses
        // the default jurisdiction, so two classes running side by side would refuse each other.
        await RebuildGate.WaitAsync();
        try
        {
            // The gate does not hold the app's own automatic rebuild (ApplicationMaintenanceCoordinator), which a request
            // to any host in the process can start for the same jurisdiction: wait for it to finish, then run this one.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await RebuildCoreAsync(agencyId);
                    return;
                }
                catch (Modules.Records.Domain.Common.Exceptions.DomainException running) when (running.Code == Modules.Records.Application.Admin.Commands.RebuildReadModels.RebuildReadModelsHandler.AlreadyRunningCode && attempt < 5)
                {
                    await Modules.Records.Application.Admin.Commands.RebuildReadModels.RebuildReadModelsHandler
                        .WhenIdleAsync(JurisdictionId).WaitAsync(TimeSpan.FromMinutes(2));
                }
            }
        }
        finally { RebuildGate.Release(); }
    }

    /// <summary>
    /// The answer to what removes records for good, which is refused with <paramref name="busyCode"/> while a rebuild of the read models runs:
    /// one of another class can, since every host in the process works in the one jurisdiction. As the refusal says, it is sent again.
    /// </summary>
    public static async Task<HttpResponseMessage> SendOnceNoRebuildRunsAsync(Func<Task<HttpResponseMessage>> send, string busyCode)
    {
        for (var attempt = 1; ; attempt++)
        {
            var response = await send();
            if (response.StatusCode != HttpStatusCode.Conflict || attempt == 5 || Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Conflict)) != busyCode)
                return response;
            await Modules.Records.Application.Admin.Commands.RebuildReadModels.RebuildReadModelsHandler
                .WhenIdleAsync(JurisdictionId).WaitAsync(TimeSpan.FromMinutes(2));
        }
    }

    private static readonly SemaphoreSlim RebuildGate = new(1, 1);

    private async Task RebuildCoreAsync(Guid agencyId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        var tenant = new FixedTenant(JurisdictionId, agencyId);
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            tenant,
            new NoDispatch());
        await new Modules.Records.Application.Admin.Commands.RebuildReadModels.RebuildReadModelsHandler(db, tenant)
            .Handle(new Modules.Records.Application.Admin.Commands.RebuildReadModels.RebuildReadModelsCommand(), CancellationToken.None);
    }

    /// <summary>
    /// Builds the jurisdiction's report facts as the facts worker's passes do (roadmap 1.21, D34): the host runs no
    /// background service, so until this runs every report answers <c>report-facts-building</c>. The host's jurisdiction
    /// unless another is named (the demo's, for a seeded host).
    /// </summary>
    public async Task BuildReportFactsAsync(Guid? jurisdictionId = null)
    {
        var jurisdiction = jurisdictionId ?? JurisdictionId;
        for (var pass = 0; pass < 3; pass++)
        {
            await using var connection = new SqliteConnection(AppConnection);
            await connection.OpenAsync();
            await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
                new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                    .UseSqlite(connection).Options,
                new FixedTenant(jurisdiction, Guid.Empty),
                new NoDispatch());
            await Modules.Records.Application.Reports.Facts.ReportFactsWork.RunAsync(db, jurisdiction, DateTime.UtcNow, refresh: true, CancellationToken.None);
        }
    }

    /// <summary>
    /// Builds every NIBRS submission waiting in Preparing as the submission worker's pass does (roadmap 1.15, D18): the host
    /// runs no background service, so a month asked for stays Preparing until this runs. Returns how many it prepared or failed.
    /// </summary>
    public Task<int> PrepareNibrsSubmissionsAsync() =>
        ActivatorUtilities.CreateInstance<global::Shared.Infrastructure.Nibrs.NibrsSubmissionWorker>(Services).RunOnceAsync(CancellationToken.None);

    /// <summary>
    /// Processes every interface message waiting, as the inbound worker's pass does (roadmap 1G.0, D8): the host runs no
    /// background service, so an uploaded file's items stay Waiting until this runs. Returns how many reached an outcome.
    /// </summary>
    public Task<int> ProcessInterfaceMessagesAsync() =>
        ActivatorUtilities.CreateInstance<global::Shared.Infrastructure.Interfaces.InboundMessageWorker>(Services).RunOnceAsync(CancellationToken.None);

    /// <summary>Makes the draft reports that calls ask for, as the draft worker's pass does (roadmap 1G.0, D17). Returns how many were made or left to a person.</summary>
    public Task<int> MakeCallDraftsAsync() =>
        ActivatorUtilities.CreateInstance<global::Shared.Infrastructure.Interfaces.AcceptanceWorker>(Services).RunOnceAsync(CancellationToken.None);

    /// <summary>
    /// Test arrangement only: writes a connection's older "accepts automatically" column as the release before roadmap 1G.0 PR 22 does
    /// after a rollback. That release knows the column and no rule, so nothing of this release's own can write the two apart.
    /// </summary>
    public async Task WriteOlderAcceptanceColumnAsync(Guid connectionId, bool accepts)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """UPDATE "InterfaceConnections" SET "AcceptsAutomatically" = $accepts WHERE "Id" = $id""";
        command.Parameters.AddWithValue("$accepts", accepts);
        command.Parameters.AddWithValue("$id", connectionId);
        if (await command.ExecuteNonQueryAsync() != 1)
            throw new InvalidOperationException("No such connection.");
    }

    /// <summary>The agency's date now, in its time zone: what a NIBRS submission's dates (sent, answered) are checked against.</summary>
    public async Task<DateOnly> AgencyTodayAsync(Guid agencyId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>()
                .UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        return (await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, agencyId, CancellationToken.None)).Today(DateTime.UtcNow);
    }

    /// <summary>
    /// Replays every domain event stored in the outbox through the app's outbox processor, as after a restart that
    /// finds them unprocessed: the projections run again over what they already applied.
    /// </summary>
    /// <returns>How many stored events the processor handled again.</returns>
    public async Task<long> ReplayOutboxAsync()
    {
        await using (var connection = new SqliteConnection(AppConnection))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE OutboxMessages SET ProcessedOnUtc = NULL, Error = NULL";
            await command.ExecuteNonQueryAsync();
        }

        using (var scope = Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Outbox.OutboxProcessor>()
                .ProcessOutboxMessages(CancellationToken.None);

        await using var counter = new SqliteConnection(AppConnection);
        await counter.OpenAsync();
        await using var count = counter.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM OutboxMessages WHERE ProcessedOnUtc IS NOT NULL";
        return (long)(await count.ExecuteScalarAsync())!;
    }

    /// <summary>How many times a filing's packet was exported (the classic page, the JSON export and the PDF alike).</summary>
    public async Task<long> FilingExportCountAsync(Guid filingId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM CaseFilingExports WHERE upper(FilingId) = upper($filing)";
        command.Parameters.AddWithValue("$filing", filingId.ToString());
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>The output log rows (1.7) an agency holds, of one output type.</summary>
    public async Task<long> RecordOutputCountAsync(Guid agencyId, string outputType, string outcome = "Completed")
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM RecordOutputs WHERE upper(AgencyId) = upper($agency) AND OutputType = $type AND Outcome = $outcome";
        command.Parameters.AddWithValue("$agency", agencyId.ToString());
        command.Parameters.AddWithValue("$type", outputType);
        command.Parameters.AddWithValue("$outcome", outcome);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>How many lock entries (acquired, released, taken over, expired) a record's audit trail has.</summary>
    public async Task<long> LockAuditCountAsync(Guid recordId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM AuditTrailEntries WHERE upper(AggregateId) = upper($id) AND ActionType LIKE 'Lock%'";
        command.Parameters.AddWithValue("$id", recordId.ToString());
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Test arrangement only: moves a record's lock back to the year 2000, so it has lapsed under any agency's lock
    /// timeout while still naming its holder, as a lock left behind by a closed browser does.
    /// </summary>
    public async Task ExpireLockAsync(string table, Guid recordId)
    {
        Assert.Contains(table, new[] { "Incidents", "Arrests", "Citations", "Names", "Locations", "Narratives", "ProtectionOrders", "Warrants" });
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE {table} SET LockedAtUtc = '2000-01-01 00:00:00' WHERE upper(Id) = upper($id) AND LockedByUserId IS NOT NULL";
        command.Parameters.AddWithValue("$id", recordId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>Test arrangement only: gives a name a home address in the Master Location Index.</summary>
    public async Task SetNamePrimaryLocationAsync(Guid nameId, Guid locationId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Names SET PrimaryLocationId = upper($location) WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$id", nameId.ToString());
        command.Parameters.AddWithValue("$location", locationId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>
    /// Test arrangement only: soft-deletes a citation's row directly, as a delete made before only drafts could be
    /// deleted left an issued one, and takes it out of the citation list's read model, as the delete's projection does.
    /// </summary>
    public async Task SoftDeleteCitationRowAsync(Guid citationId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Citations SET IsDeleted = 1 WHERE upper(Id) = upper($id); DELETE FROM CitationReadModels WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$id", citationId.ToString());
        Assert.True(await command.ExecuteNonQueryAsync() >= 1);
    }

    /// <summary>Test arrangement only: gives a location to another jurisdiction, as if one of its agencies had added it.</summary>
    public async Task MoveLocationOutOfTheJurisdictionAsync(Guid locationId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Locations SET JurisdictionId = upper($jurisdiction) WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$jurisdiction", Guid.NewGuid().ToString());
        command.Parameters.AddWithValue("$id", locationId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>Test arrangement only: soft-deletes a location in the table, as the delete command would.</summary>
    public async Task SoftDeleteLocationAsync(Guid locationId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Locations SET IsDeleted = 1 WHERE upper(Id) = upper($id)";
        command.Parameters.AddWithValue("$id", locationId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>Removes an arrest's snapshot of its person, as an older or imported arrest has none.</summary>
    public async Task RemoveArrestSnapshotAsync(Guid arrestId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ArrestNameSnapshots WHERE upper(ArrestId) = upper($id)";
        command.Parameters.AddWithValue("$id", arrestId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>
    /// Test arrangement only: gives a record of <paramref name="agencyId"/> the restrictions in <paramref name="restrictions"/>,
    /// as the persistence layer stores them (roadmap 1.3), and with <paramref name="removeGrants"/> takes away every access
    /// grant on it, as for a record nobody took part in.
    /// </summary>
    public async Task RestrictRecordAsync(Guid recordId, string recordType, Guid agencyId,
        Modules.Records.Domain.Common.RecordRestrictions restrictions, bool removeGrants)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>().UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, agencyId),
            new NoDispatch());
        db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().Add(new Modules.Records.Domain.Entities.RestrictedRecord(
            recordId, JurisdictionId, agencyId, recordType, restrictions, DateTime.UtcNow));
        await db.SaveChangesAsync();
        if (removeGrants)
            await db.Set<Modules.Records.Domain.Entities.RecordAccessGrant>().IgnoreQueryFilters()
                .Where(g => g.RecordId == recordId).ExecuteDeleteAsync();
    }

    /// <summary>Test check only: the records the per-user store keeps as changed by a user (roadmap 2.2), in any agency.</summary>
    public async Task<List<Modules.Records.Domain.Entities.UserRecordChange>> UserRecordChangesAsync(Guid userId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>().UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, AgencyA),
            new NoDispatch());
        return await db.Set<Modules.Records.Domain.Entities.UserRecordChange>().IgnoreQueryFilters()
            .Where(c => c.UserId == userId).ToListAsync();
    }

    /// <summary>Test check only: the records an audit row lists (roadmap 1.4, <c>AuditEntrySubjects</c>), in its order.</summary>
    public async Task<List<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>> AuditSubjectsAsync(Guid auditEntryId)
    {
        await using var connection = new SqliteConnection(AppConnection);
        await connection.OpenAsync();
        await using var db = new global::Shared.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<global::Shared.Infrastructure.Persistence.AppDbContext>().UseSqlite(connection).Options,
            new FixedTenant(JurisdictionId, AgencyA),
            new NoDispatch());
        return await db.Set<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>()
            .Where(s => s.AuditEntryId == auditEntryId).OrderBy(s => s.Ordinal).ToListAsync();
    }

    private sealed class FixedTenant(Guid jurisdictionId, Guid agencyId) : Modules.Records.Domain.Abstractions.ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class NoDispatch : Modules.Records.Domain.DomainEvents.IDomainEventDispatcher
    {
        public Task DispatchAsync(Modules.Records.Domain.DomainEvents.IDomainEvent domainEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DispatchAsync(IEnumerable<Modules.Records.Domain.DomainEvents.IDomainEvent> domainEvents, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static void Check(IdentityResult result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        try { Directory.Delete(_photoDirectory, recursive: true); } catch (IOException) { }
        try { Directory.Delete(_attachmentDirectory, recursive: true); } catch (IOException) { }
        _appKeepAlive?.Dispose();
        _authKeepAlive?.Dispose();
    }
}

public sealed record TestAccount(Guid UserId, string Email, string DisplayName, string? AuthenticatorKey);

/// <summary>
/// An API client as a browser app would be: it keeps the antiforgery request token in memory and sends it on every
/// unsafe request, and fetches a new one after each sign-in step, because the token is bound to the user.
/// </summary>
public sealed class ApiClient(HttpClient http, Func<TestAccount, Task<string>> nextCode) : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public HttpClient Http { get; } = http;

    public string? AntiforgeryToken { get; set; }

    public async Task RefreshAntiforgeryTokenAsync()
    {
        var response = await Http.GetAsync("/api/v1/auth/antiforgery");
        response.EnsureSuccessStatusCode();
        AntiforgeryToken = (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("requestToken").GetString();
    }

    /// <summary>The password step alone, for a user who was shown the server's notice and acknowledged it (roadmap 1.5 PR 4).</summary>
    public async Task<HttpResponseMessage> PostPasswordAsync(string email, string password)
    {
        _noticeVersion ??= (await Http.GetFromJsonAsync<JsonElement>("/api/v1/auth/options", Json)).GetProperty("noticeVersion").GetString();
        return await PostAsync("/api/v1/auth/sign-in", new { email, password, noticeAcknowledged = true, noticeVersion = _noticeVersion });
    }

    private string? _noticeVersion;

    /// <summary>Password, then the authenticator code when the account has one. Returns the last step's response.</summary>
    public async Task<HttpResponseMessage> SignInAsync(TestAccount account, string? password = null)
    {
        await RefreshAntiforgeryTokenAsync();
        var response = await PostPasswordAsync(account.Email, password ?? ApiTestHost.Password);
        if (response.StatusCode == HttpStatusCode.OK && await StatusOfAsync(response) == "second-factor-required")
        {
            await RefreshAntiforgeryTokenAsync();
            response = await PostAsync("/api/v1/auth/sign-in/mfa", new { code = await nextCode(account) });
        }

        await RefreshAntiforgeryTokenAsync();
        return response;
    }

    public static async Task<string?> StatusOfAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        return body.TryGetProperty("status", out var status) ? status.GetString() : null;
    }

    public Task<HttpResponseMessage> GetAsync(string url) => Http.GetAsync(url);

    public Task<HttpResponseMessage> PostAsync(string url, object? body = null) => SendAsync(HttpMethod.Post, url, body);

    public Task<HttpResponseMessage> PutAsync(string url, object body) => SendAsync(HttpMethod.Put, url, body);

    /// <summary>
    /// A record save (a PUT to the record's own address) at the record's present version, as a screen that has just read
    /// the record sends it: unless the body names an <c>expectedVersion</c>, it gets the <c>version</c> a read of
    /// <paramref name="url"/> answers, or an empty one (matching nothing) when the read is refused, so the save's own
    /// answer (403, 404) stands. A record save needs one since 1.25 cleanup B; <c>RecordVersionApiTests</c> tests that rule
    /// with <see cref="PutAsync"/>.
    /// </summary>
    public async Task<HttpResponseMessage> SaveAsync(string url, object body)
    {
        var json = System.Text.Json.JsonSerializer.SerializeToNode(body, Json)!.AsObject();
        if (!json.ContainsKey("expectedVersion"))
        {
            var read = await GetAsync(url);
            json["expectedVersion"] = read.IsSuccessStatusCode
                ? (await read.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("version").GetGuid()
                : Guid.Empty;
        }
        return await PutAsync(url, json);
    }

    public Task<HttpResponseMessage> DeleteAsync(string url) => SendAsync(HttpMethod.Delete, url, null);

    /// <summary>
    /// Has every later request state <paramref name="agencyId"/> in <c>X-Active-Agency</c> (classic B0, D12), as the React
    /// app states the agency its page loaded for; null states none, as before.
    /// </summary>
    public void StateAgency(Guid? agencyId)
    {
        Http.DefaultRequestHeaders.Remove(Modules.Records.UI.Api.ApiActiveAgencyFilter.HeaderName);
        if (agencyId is { } agency)
            Http.DefaultRequestHeaders.Add(Modules.Records.UI.Api.ApiActiveAgencyFilter.HeaderName, agency.ToString());
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body, bool withToken = true)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = body as HttpContent ?? JsonContent.Create(body, options: Json); // a form upload sends its own content
        if (withToken && AntiforgeryToken is not null)
            request.Headers.Add("RequestVerificationToken", AntiforgeryToken);
        return Http.SendAsync(request);
    }

    public void Dispose() => Http.Dispose();
}

/// <summary>Reads a problem details body.</summary>
public static class Problem
{
    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("   at ", text); // never a stack trace
        return JsonDocument.Parse(text).RootElement;
    }

    public static string? Code(JsonElement problem) => problem.GetProperty("code").GetString();

    /// <summary>
    /// A response body without its <c>traceId</c>. The trace id is random hex, so a short number such as a record
    /// number can occur in it by chance: a check that a body says nothing of a record reads this, not the raw text.
    /// A body that is not a JSON object comes back unchanged.
    /// </summary>
    public static string WithoutTrace(string body)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(body) is System.Text.Json.Nodes.JsonObject problem)
            {
                problem.Remove("traceId");
                return problem.ToJsonString();
            }
        }
        catch (JsonException)
        {
        }
        return body;
    }
}

/// <summary>RFC 6238 codes (HMAC-SHA1, 30-second step, 6 digits) from a base32 key, as an authenticator app computes them.</summary>
public static class Totp
{
    /// <summary>The code shown now. It works once (roadmap 1.5 PR 5a): for a second in one test, <see cref="ApiTestHost.NextCodeAsync"/>.</summary>
    public static string Code(string base32Key) => Code(base32Key, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);

    /// <summary>The code of one 30-second step (Unix time / 30).</summary>
    public static string Code(string base32Key, long step)
    {
        var key = Base32Decode(base32Key);
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private static byte[] Base32Decode(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var clean = input.Replace(" ", string.Empty).TrimEnd('=').ToUpperInvariant();
        var output = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in clean)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return [.. output];
    }
}
