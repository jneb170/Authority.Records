using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Services;
using Modules.Records.UI.Services.Audit;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.4, D15 (CJIS AU-2 c (4)): every call to the user, agency and jurisdiction management services is an Admin
/// row, reads and refusals included, because they work on <c>AuthDbContext</c> without MediatR.
/// </summary>
public sealed class AdminServiceAuditProxyTests : IDisposable
{
    private static readonly Guid AdminJurisdiction = Guid.NewGuid();
    private static readonly Guid AdminAgency = Guid.NewGuid();
    private static readonly Guid AdminUser = Guid.NewGuid();

    private readonly IdentityTestHost _host = new(auditAccountChanges: true);
    private readonly Rows _rows = new();
    private readonly FakeClock _clock = new();
    private readonly AuditReadCoalescer _coalescer;

    public AdminServiceAuditProxyTests() => _coalescer = new AuditReadCoalescer(_clock);

    public static TheoryData<Type> Services => [typeof(IUserManagementService), typeof(IAgencyManagementService), typeof(IJurisdictionManagementService)];

    [Theory]
    [MemberData(nameof(Services))]
    public void Every_method_of_an_administration_service_is_asynchronous(Type service)
    {
        // The proxy records a call once its task ends; a synchronous method would have to block on the audit write.
        var synchronous = service.GetMethods()
            .Where(m => m.ReturnType != typeof(Task)
                && !(m.ReturnType.IsGenericType && m.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)))
            .Select(m => m.Name)
            .ToList();

        Assert.True(synchronous.Count == 0, $"{service.Name}: {string.Join(", ", synchronous)} must return a Task to be audited.");
    }

    [Fact]
    public async Task A_refused_out_of_agency_unlock_is_recorded_as_denied_with_its_code()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        var result = await Users(Outsider()).UnlockAsync(user.Id);

        Assert.False(result.Succeeded);
        var row = Assert.Single(_rows.Entries);
        Assert.Equal(AuditCategories.Of(AuditKind.Admin), row.Category);
        Assert.Equal("UserManagementService.Unlock", row.RequestName);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Equal("Warning", row.Severity);
        Assert.Equal([AuditSubject.ById(AuditSubjects.User, Guid.Parse(user.Id))], row.Subjects);
        Assert.Equal((AdminJurisdiction, AdminAgency, AdminUser), (row.JurisdictionId!.Value, row.AgencyId!.Value, row.UserId!.Value));
        Assert.Equal(["OutsideAgency"], JsonDocument.Parse(row.Payload).RootElement.GetProperty("Errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("session-7", row.SessionId);
    }

    [Fact]
    public async Task A_user_list_read_names_every_user_it_returned()
    {
        var jurisdiction = Guid.NewGuid();
        var first = await _host.CreateUserAsync("one@example.test", jurisdictionId: jurisdiction);
        var second = await _host.CreateUserAsync("two@example.test", jurisdictionId: jurisdiction);

        var listed = await Users(Super()).GetByJurisdictionAsync(jurisdiction);

        Assert.Equal(2, listed.Count);
        var row = Assert.Single(_rows.Entries);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal(2, row.ResultCount);
        Assert.Contains(AuditSubject.ById(AuditSubjects.Jurisdiction, jurisdiction), row.Subjects);
        Assert.Contains(AuditSubject.ById(AuditSubjects.User, Guid.Parse(first.Id)), row.Subjects);
        Assert.Contains(AuditSubject.ById(AuditSubjects.User, Guid.Parse(second.Id)), row.Subjects);
    }

    [Fact]
    public async Task A_password_reset_never_writes_the_password()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        var result = await Users(Super()).ResetPasswordAsync(user.Id, "N3w-Secret-Phrase!");

        Assert.True(result.Succeeded);
        var row = Assert.Single(_rows.Entries);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.DoesNotContain("N3w-Secret-Phrase!", row.Payload);
        Assert.Equal(AuditCriteria.Provided, JsonDocument.Parse(row.Payload).RootElement.GetProperty("NewPassword").GetString());
    }

    [Fact]
    public async Task An_administrators_change_is_an_account_row_with_the_callers_actor_and_origin()
    {
        // The service saves through a scope of its own (#338), whose origin is System and whose tenant knows no one: the
        // account row takes the caller's, read by the proxy, and the Admin row's correlation id (CJIS AU-3).
        var user = await _host.CreateUserAsync("officer@example.test");
        var before = _host.AuditRows.Count;

        Assert.True((await Users(Super()).ResetPasswordAsync(user.Id, "N3w-Secret-Phrase!")).Succeeded);

        var admin = Assert.Single(_rows.Entries);
        var account = Assert.Single(_host.AuditRows.Skip(before), r => r.Category == AuditCategories.Account);
        Assert.Equal(AccountActions.PasswordChanged, account.ActionType);
        Assert.Equal((AdminUser, AuditSources.Web, "203.0.113.4", "session-7"),
            (account.UserId!.Value, account.Source, account.ClientAddress, account.SessionId));
        Assert.Equal(admin.CorrelationId, account.CorrelationId);
    }

    [Fact]
    public async Task An_administrators_refused_reset_is_an_account_row_with_the_callers_actor_and_origin()
    {
        // AuditingUserManager writes the refusal, from a scope of its own: it takes the caller's actor and origin too.
        var user = await _host.CreateUserAsync("officer@example.test");
        var before = _host.AuditRows.Count;

        Assert.False((await Users(Super()).ResetPasswordAsync(user.Id, "short")).Succeeded);

        var admin = Assert.Single(_rows.Entries);
        var account = Assert.Single(_host.AuditRows.Skip(before), r => r.Category == AuditCategories.Account);
        Assert.Equal(AccountActions.PasswordChangeFailed, account.ActionType);
        Assert.Equal((AdminUser, AuditSources.Web, "203.0.113.4", "session-7"),
            (account.UserId!.Value, account.Source, account.ClientAddress, account.SessionId));
        Assert.Equal(admin.CorrelationId, account.CorrelationId);
        Assert.DoesNotContain("short", account.Payload);
    }

    [Fact]
    public async Task A_missing_user_is_recorded_as_not_found()
    {
        var missing = Guid.NewGuid().ToString();

        Assert.Null(await Users(Super()).GetByIdAsync(missing));

        var row = Assert.Single(_rows.Entries);
        Assert.Equal(AuditOutcomes.NotFound, row.Outcome);
        Assert.Equal([AuditSubject.ById(AuditSubjects.User, Guid.Parse(missing))], row.Subjects);
    }

    [Fact]
    public async Task An_out_of_agency_agency_rename_is_recorded_as_denied()
    {
        // An agency admin sees every agency of the jurisdiction on /admin/agencies, and may rename only their own (#118).
        var agency = Agency.Create(Guid.NewGuid(), "Other PD", "OPD");
        using (var scope = _host.Provider.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            auth.Agencies.Add(agency);
            await auth.SaveChangesAsync();
        }

        var (renamed, error) = await Agencies(Outsider()).UpdateAsync(agency.Id, "Renamed PD", "RPD");

        Assert.False(renamed);
        Assert.Equal(UserManagementService.OutsideYourAgencies, error);
        var row = Assert.Single(_rows.Entries);
        Assert.Equal("AgencyManagementService.Update", row.RequestName);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Equal([AuditSubject.ById(AuditSubjects.Agency, agency.Id)], row.Subjects);
    }

    [Fact]
    public async Task A_supers_unlimited_answer_is_a_successful_lookup_not_a_missing_record()
    {
        // GetManageableAgencyIds returns null for a Super: no limit, which is an answer. A Reference lookup that succeeds
        // writes nothing (roadmap 1.4 PR 4c); read as a missing record it would have written a NotFound row.
        Assert.Null(await Users(Super()).GetManageableAgencyIdsAsync());

        Assert.Empty(_rows.Entries);
    }

    [Fact]
    public void Only_the_session_context_takes_the_unaudited_implementations()
    {
        // The implementations are registered for the proxies to wrap. Anything else taking one, by constructor or
        // [Inject] (a page's @inject), would manage accounts with no Admin row (D15).
        Type[] implementations = [typeof(UserManagementService), typeof(AgencyManagementService), typeof(JurisdictionManagementService)];
        var takers = typeof(UserManagementService).Assembly.GetTypes()
            .Where(t => t != typeof(ActiveAgencyContext) && !implementations.Contains(t))
            .Where(t =>
                t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .Any(c => c.GetParameters().Any(p => implementations.Contains(p.ParameterType)))
                || t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .Any(p => implementations.Contains(p.PropertyType)))
            .Select(t => t.FullName)
            .ToList();

        Assert.True(takers.Count == 0, $"Take the interface, which is audited: {string.Join(", ", takers)}");
    }

    [Fact]
    public async Task The_audit_log_viewers_own_lookups_are_recorded_as_reading_the_audit_log()
    {
        // An Admin row would show every audit.read holder when someone opened the log (D20); AuditRead rows are hidden.
        await _host.CreateUserAsync("officer@example.test");

        using (AdminCallAuditRecorder.RecordAsAuditRead())
            await Users(Super()).GetAllAsync();
        await Users(Super()).GetAllAsync();

        Assert.Equal([AuditCategories.AuditRead, AuditCategories.Of(AuditKind.Admin)], _rows.Entries.Select(e => e.Category));
    }

    [Fact]
    public async Task A_change_inside_the_audit_read_scope_stays_an_admin_row()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        using (AdminCallAuditRecorder.RecordAsAuditRead())
            await Users(Super()).UnlockAsync(user.Id);

        Assert.Equal(AuditCategories.Of(AuditKind.Admin), Assert.Single(_rows.Entries).Category);
    }

    [Fact]
    public void The_audit_log_viewer_loads_its_lookups_inside_the_audit_read_scope()
    {
        // Without it, its user list is an Admin row that shows every audit.read holder when someone opened the log (D20).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var page = File.ReadAllText(Path.Combine(dir!.FullName, "Modules.Records.UI", "Components", "AuditLogViewer.razor"));

        var scope = page.IndexOf("AdminCallAuditRecorder.RecordAsAuditRead()", StringComparison.Ordinal);
        Assert.True(scope >= 0, "AuditLogViewer no longer opens RecordAsAuditRead.");
        Assert.True(page.IndexOf("UserService.GetManageableUsersAsync", StringComparison.Ordinal) > scope);
        Assert.True(page.IndexOf("UserService.GetAllAsync", StringComparison.Ordinal) > scope);
    }

    [Fact]
    public async Task A_read_that_answers_no_is_a_successful_read()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        Assert.False(await Users(Super()).IsDemoAccountAsync(user.Id));

        Assert.Equal(AuditOutcomes.Succeeded, Assert.Single(_rows.Entries).Outcome);
    }

    [Fact]
    public async Task A_successful_read_repeated_by_the_same_session_moments_later_is_one_row()
    {
        // Roadmap 1.4 PR 4c (QA's round 10 on #330): a page load reads in prerender and again in the circuit (D18).
        var jurisdiction = Guid.NewGuid();
        await _host.CreateUserAsync("one@example.test", jurisdictionId: jurisdiction);

        await Users(Super()).GetByJurisdictionAsync(jurisdiction);
        await Users(Super()).GetByJurisdictionAsync(jurisdiction);

        Assert.Single(_rows.Entries);
    }

    [Fact]
    public async Task A_read_is_written_again_once_the_window_has_passed_or_when_it_reads_something_else()
    {
        var jurisdiction = Guid.NewGuid();
        var other = Guid.NewGuid();
        await _host.CreateUserAsync("one@example.test", jurisdictionId: jurisdiction);

        await Users(Super()).GetByJurisdictionAsync(jurisdiction);
        await Users(Super()).GetByJurisdictionAsync(other);
        _clock.Advance(AuditReadCoalescer.Window);
        await Users(Super()).GetByJurisdictionAsync(jurisdiction);

        Assert.Equal(3, _rows.Entries.Count);
    }

    [Fact]
    public async Task A_read_that_found_nothing_is_coalesced_with_its_twin_as_a_view_is()
    {
        var missing = Guid.NewGuid().ToString();

        Assert.Null(await Users(Super()).GetByIdAsync(missing));
        Assert.Null(await Users(Super()).GetByIdAsync(missing));

        Assert.Equal(AuditOutcomes.NotFound, Assert.Single(_rows.Entries).Outcome);
    }

    [Fact]
    public async Task A_change_or_a_refusal_is_never_coalesced()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        await Users(Super()).UnlockAsync(user.Id);
        await Users(Super()).UnlockAsync(user.Id);
        await Users(Outsider()).UnlockAsync(user.Id);
        await Users(Outsider()).UnlockAsync(user.Id);

        Assert.Equal(2, _rows.Entries.Count(r => r.RequestName == "UserManagementService.Unlock" && r.Outcome == AuditOutcomes.Succeeded));
        Assert.Equal(2, _rows.Entries.Count(r => r.RequestName == "UserManagementService.Unlock" && r.Outcome == AuditOutcomes.Denied));
    }

    [Fact]
    public async Task A_read_whose_first_row_failed_is_not_coalesced()
    {
        // Only a written row lets an identical read be coalesced, so a read refused for want of its row is tried afresh.
        var jurisdiction = Guid.NewGuid();
        _rows.Fail = true;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => Users(Super()).GetByJurisdictionAsync(jurisdiction));
        _rows.Fail = false;

        await Users(Super()).GetByJurisdictionAsync(jurisdiction);

        Assert.Single(_rows.Entries);
    }

    [Fact]
    public async Task A_lookup_that_names_no_record_writes_nothing_when_it_succeeds()
    {
        // GetAvailableRoles and GetManageableAgencyIds build the user page's form: Reference reads (roadmap 1.4 PR 4c).
        await Users(Super()).GetAvailableRolesAsync();
        await Users(Outsider()).GetManageableAgencyIdsAsync();

        Assert.Empty(_rows.Entries);
    }

    [Fact]
    public void The_reference_lookups_name_no_record_and_return_none()
    {
        // The list is explicit, so a read added later is always recorded; each entry must stay a lookup about nothing.
        foreach (var (service, name) in AdminServiceAuditProxy<IUserManagementService>.ReferenceLookups)
        {
            var method = Assert.Single(service.GetMethods(), m => m.Name == name);
            Assert.True(method.Name.StartsWith("Get", StringComparison.Ordinal), $"{name} is not a read.");
            Assert.Empty(method.GetParameters());
            var returns = method.ReturnType.GetGenericArguments().Single();
            Assert.DoesNotContain(new[] { typeof(UserDto), typeof(ApplicationUser), typeof(Agency), typeof(Jurisdiction) },
                t => t == returns || returns.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericArguments().Contains(t)));
        }
    }

    [Fact]
    public async Task A_lookup_that_names_no_record_is_a_reference_row_when_it_fails()
    {
        // A refused or failed lookup is still an attempt (CJIS AU-2): one row, as a Reference read.
        var users = AdminServiceAuditProxy<IUserManagementService>.Create(
            DispatchProxy.Create<IUserManagementService, FailingLookups>(), Recorder());

        await Assert.ThrowsAsync<TimeoutException>(() => users.GetAvailableRolesAsync());

        var row = Assert.Single(_rows.Entries);
        Assert.Equal(AuditCategories.Of(AuditKind.Reference), row.Category);
        Assert.Equal(nameof(AuditKind.Reference), row.ActionType);
        Assert.Equal(AuditOutcomes.Failed, row.Outcome);
    }

    [Fact]
    public async Task A_read_whose_row_cannot_be_written_is_refused()
    {
        await _host.CreateUserAsync("officer@example.test");
        _rows.Fail = true;

        await Assert.ThrowsAsync<AuditUnavailableException>(() => Users(Super()).GetAllAsync());
    }

    [Fact]
    public async Task A_change_whose_row_cannot_be_written_still_returns_its_result()
    {
        var user = await _host.CreateUserAsync("officer@example.test");
        _rows.Fail = true;

        var result = await Users(Super()).UnlockAsync(user.Id);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task A_call_inside_a_request_is_covered_by_the_requests_row()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        var behavior = new AuditBehavior<UnlockFromAHandler, Unit>(
            _rows, new Origin(), new Tenant(AdminUser), new NoAuditIdentifierTokenizer(), new AuditReadCoalescer());

        await behavior.Handle(new UnlockFromAHandler(), async _ =>
        {
            await Users(Super()).UnlockAsync(user.Id);
            return Unit.Value;
        }, default);

        // The request's own row, and none from the proxy.
        var row = Assert.Single(_rows.Entries);
        Assert.Equal(nameof(UnlockFromAHandler), row.RequestName);
    }

    [Audited(AuditKind.Admin)]
    private sealed record UnlockFromAHandler : IRequest<Unit>;

    [Theory]
    [InlineData(IdentityTestHost.Password, true)]
    [InlineData("Wr0ng-Passw0rd!", false)]
    public async Task A_users_own_password_change_is_left_to_the_account_rows(string current, bool succeeds)
    {
        // PR 4b part 2: the user manager and the accounts interceptor write it once, as an Account row.
        var user = await _host.CreateUserAsync("officer@example.test");
        var self = Guid.Parse(user.Id);

        var before = _host.AuditRows.Count;

        var result = await Users(Outsider(), actor: self).ChangePasswordAsync(user.Id, current, "N3w-Passw0rd!");

        Assert.Equal(succeeds, result.Succeeded);
        Assert.Empty(_rows.Entries);
        var row = Assert.Single(_host.AuditRows.Skip(before), r => r.Category == AuditCategories.Account);
        Assert.Equal(succeeds ? AccountActions.PasswordChanged : AccountActions.PasswordChangeFailed, row.ActionType);
    }

    [Fact]
    public async Task A_users_own_password_change_refused_before_identity_is_an_account_row()
    {
        using var host = new IdentityTestHost(new() { [Modules.Records.Application.Common.DemoUserMatching.LoginEmailConfigKey] = "demo@example.test" });
        var demo = await host.CreateUserAsync("demo@example.test");

        var result = await Users(Outsider(), actor: Guid.Parse(demo.Id), host: host).ChangePasswordAsync(demo.Id, IdentityTestHost.Password, "N3w-Passw0rd!");

        Assert.False(result.Succeeded);
        var row = Assert.Single(_rows.Entries);
        Assert.Equal(AuditCategories.Account, row.Category);
        Assert.Equal(AccountActions.PasswordChangeFailed, row.ActionType);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Equal("Password change refused (DemoAccount).", row.Message);
        Assert.Equal(Guid.Parse(demo.Id), row.UserId);
        Assert.DoesNotContain("N3w-Passw0rd!", row.Payload);
    }

    [Fact]
    public async Task Someone_elses_password_change_stays_an_admin_row()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        await Users(Super()).ChangePasswordAsync(user.Id, IdentityTestHost.Password, "N3w-Passw0rd!");

        var row = Assert.Single(_rows.Entries);
        Assert.Equal(AuditCategories.Of(AuditKind.Admin), row.Category);
        Assert.Equal("UserManagementService.ChangePassword", row.RequestName);
    }

    private IUserManagementService Users(ClaimsPrincipal caller, Guid? actor = null, IdentityTestHost? host = null)
    {
        host ??= _host;
        var scope = host.Provider.CreateScope();
        var service = new UserManagementService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            host.Configuration,
            new FixedAuthState(caller),
            new Origin(),
            NullLogger<UserManagementService>.Instance);
        var recorder = new AdminCallAuditRecorder(
            _rows, new Origin(), new Tenant(actor ?? AdminUser), new NoAuditIdentifierTokenizer(), _coalescer, NullLogger<AdminCallAuditRecorder>.Instance);
        return AdminServiceAuditProxy<IUserManagementService>.Create(service, recorder);
    }

    private AdminCallAuditRecorder Recorder() => new(
        _rows, new Origin(), new Tenant(AdminUser), new NoAuditIdentifierTokenizer(), _coalescer, NullLogger<AdminCallAuditRecorder>.Instance);

    /// <summary>A user service whose lookups fail, for the row a failed Reference read writes.</summary>
    public class FailingLookups : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new TimeoutException("The accounts database did not answer.");
    }

    private IAgencyManagementService Agencies(ClaimsPrincipal caller)
    {
        var scope = _host.Provider.CreateScope();
        var service = new AgencyManagementService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            new FixedAuthState(caller));
        var recorder = new AdminCallAuditRecorder(
            _rows, new Origin(), new Tenant(AdminUser), new NoAuditIdentifierTokenizer(), _coalescer, NullLogger<AdminCallAuditRecorder>.Instance);
        return AdminServiceAuditProxy<IAgencyManagementService>.Create(service, recorder);
    }

    private static ClaimsPrincipal Super() => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, AdminUser.ToString()), new Claim(ClaimTypes.Role, AgencyMembership.SuperRole)], "test"));

    private static ClaimsPrincipal Outsider() => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, AdminUser.ToString()), new Claim(ClaimTypes.Role, "Admin")], "test"));

    public void Dispose() => _host.Dispose();

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class Rows : IAuditWriter
    {
        private readonly List<AuditAccessEntry> _entries = [];

        public bool Fail { get; set; }

        public IReadOnlyList<AuditAccessEntry> Entries => [.. _entries];

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            if (Fail)
                throw new InvalidOperationException("The audit database is unavailable.");
            _entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class Origin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "203.0.113.4";
        public string? SessionId => "session-7";
    }

    private sealed class Tenant(Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => AdminAgency;
        public Guid GetJurisdictionId() => AdminJurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class FixedAuthState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }
}
