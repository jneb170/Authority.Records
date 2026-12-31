using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Users;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.CreateUserAccount;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// The first administrator an agency is set up with (roadmap 1.5 PR 9): who they must be, what refuses them before the agency
/// exists, and what is left and recorded when their account fails once it does.
/// </summary>
public sealed class FirstAdministratorAccountTests
{
    private static readonly Guid Caller = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid Earlier = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid NewAgency = Guid.Parse("40000000-0000-0000-0000-000000000002");

    private static readonly FirstAdministrator Dana = new(" Dana ", " Rivera ", " dana.rivera@agency.example ");

    /// <summary>A jurisdiction admin (no home agency) who set up another agency before; none has the new one's id yet.</summary>
    private static UserAdministrationFakes Fakes()
    {
        var f = new UserAdministrationFakes(Caller);
        f.Account(Caller, [RoleNames.Admin], [Earlier], home: Guid.Empty);
        f.Users.OnCreate = id => f.Account(id, [], [NewAgency]);
        return f;
    }

    /// <summary>The agency is made with the caller as a member.</summary>
    private static void AgencyIsMade(UserAdministrationFakes f) => f.Account(Caller, [RoleNames.Admin], [Earlier, NewAgency], home: Guid.Empty);

    private static FirstAdministratorAccount Subject(UserAdministrationFakes f) => new(
        f.Users, f.Opening(), f.Assignment(), f.Administrators(), f.Tenant, f.Audit, new NoAuditIdentifierTokenizer(),
        NullLogger<FirstAdministratorAccount>.Instance);

    private static IReadOnlyDictionary<string, string> Failures(FirstAdministrator? administrator) =>
        new SetUpAgencyCommandValidator()
            .Validate(new SetUpAgencyCommand("Main Police", "MPD", "TX", "America/Chicago", Administrator: administrator))
            .Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);

    [Fact]
    public void An_administrator_may_be_left_out_and_one_given_needs_a_name_and_an_address()
    {
        Assert.Empty(Failures(null));
        Assert.Empty(Failures(Dana));

        var failures = Failures(new FirstAdministrator(" ", null!, "not-an-address"));
        Assert.Equal(["Administrator.Email", "Administrator.FirstName", "Administrator.LastName"], failures.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Enter a valid e-mail address.", failures["Administrator.Email"]);
        Assert.Contains("Administrator.LastName", Failures(Dana with { LastName = new string('x', UserAccountInputRules.MaxNameLength + 1) }).Keys);
    }

    [Fact]
    public void Roles_given_must_include_Admin_and_none_given_is_Admin()
    {
        Assert.Empty(Failures(Dana with { Roles = [] }));
        Assert.Empty(Failures(Dana with { Roles = [RoleNames.Officer, RoleNames.Admin] }));
        Assert.Equal(FirstAdministratorValidator.NeedsAdmin, Failures(Dana with { Roles = [RoleNames.Supervisor] })["Administrator.Roles"]);
    }

    [Fact]
    public async Task By_default_the_caller_may_give_every_role_setup_offers_and_the_check_writes_nothing()
    {
        var f = Fakes();

        Assert.Empty(await Subject(f).CheckAsync(NewAgency, Dana with { Roles = RoleNames.Agency.ToList() }, default));

        Assert.Empty(f.Users.Calls);
        Assert.Empty(f.Roles.RoleWrites);
        Assert.Empty(f.Audit.Entries);
        // Checked as the member the caller is about to be: the store knows of no membership.
        Assert.Equal([Earlier], f.Roles.Accounts[Caller].Agencies);
    }

    [Fact]
    public async Task An_address_taken_or_a_role_no_agency_has_is_refused_on_its_field()
    {
        var f = Fakes();
        f.Users.NewAccountRefusals = [new UserAccountRefusal("DuplicateUserName", "Username 'dana.rivera@agency.example' is already taken.")];
        var taken = Assert.Single(await Subject(f).CheckAsync(NewAgency, Dana, default));
        Assert.Equal(("Administrator.Email", "DuplicateUserName"), (taken.PropertyName, taken.ErrorCode));

        var unknown = Assert.Single(await Subject(f).CheckAsync(NewAgency, Dana with { Roles = [RoleNames.Admin, RoleNames.Super] }, default));
        Assert.Equal("Administrator.Roles", unknown.PropertyName);
        Assert.Empty(f.Users.Calls);
    }

    [Fact]
    public async Task A_role_whose_permissions_the_caller_does_not_hold_there_is_refused_before_the_agency_is_made()
    {
        // D37: the caller's Admin role does not hold case.supervise in the new agency.
        var f = Fakes();
        f.Permissions.Set(NewAgency, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise).ToArray());

        var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Subject(f).CheckAsync(NewAgency, Dana with { Roles = [RoleNames.Admin, RoleNames.InvestigationsSupervisor] }, default));
        Assert.Contains(Permissions.CaseSupervise, refusal.Message);

        // And so is restricted access where the agency enforces D27's separation. A new one starts at Warn today: the setting is the
        // agency's own, never its region's.
        f = Fakes();
        f.RestrictedModes[NewAgency] = SeparationModes.Enforce;
        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            Subject(f).CheckAsync(NewAgency, Dana with { Roles = [RoleNames.Admin, RoleNames.Records] }, default));
        Assert.Empty(f.Users.Calls);
        Assert.Empty(f.Audit.Entries);
    }

    [Fact]
    public async Task Somebody_who_administers_no_users_cannot_name_an_administrator()
    {
        // Setup's own permission is asked before; this is the role check on its own, over the roles as stored.
        var f = Fakes();
        f.Account(Caller, [RoleNames.Officer], [Earlier], home: Guid.Empty);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Subject(f).CheckAsync(NewAgency, Dana, default));
    }

    [Fact]
    public async Task The_account_is_made_in_the_new_agency_with_the_Admin_role()
    {
        var f = Fakes();
        AgencyIsMade(f);

        var (account, notCreated) = await Subject(f).OpenAsync(NewAgency, Dana);

        Assert.Null(notCreated);
        Assert.Equal(f.Users.CreatedId, account!.Id);
        Assert.Equal(new NewUserAccount("Dana", "Rivera", "dana.rivera@agency.example", UserAdministrationFakes.Jurisdiction, NewAgency, []),
            f.Users.Created! with { AgencyIds = [] });
        Assert.Empty(f.Users.Created!.AgencyIds);
        Assert.Equal([RoleNames.Admin], Assert.Single(f.Roles.RoleWrites).Added);
        Assert.Empty(f.Audit.Entries);

        // The result shows the password to whoever reads the answer, and to no log that prints it.
        var result = new AgencySetUpResult(NewAgency, "Main Police", "MPD", new AgencyDefaultsResult(NewAgency, [], []), AgencyStructureSetUp.None, account);
        Assert.DoesNotContain(account.TemporaryPassword, result.ToString());
        Assert.Equal([AuditSubject.ById(AuditSubjects.User, account.Id)], result.GetAuditSubjects());
    }

    [Fact]
    public async Task An_account_refused_once_the_agency_is_made_is_told_and_recorded_not_thrown()
    {
        var f = Fakes();
        AgencyIsMade(f);
        // Taken by somebody else since the check.
        f.Users.CreateRefusals = [new UserAccountRefusal("DuplicateUserName", "Username 'dana.rivera@agency.example' is already taken.")];

        var caller = new AccountAuditContext.Caller((UserAdministrationFakes.Jurisdiction, null, Caller), AuditSources.Api, "203.0.113.7", "session-1", Guid.NewGuid());
        CreatedUserAccount? account;
        string? notCreated;
        using (AccountAuditContext.Begin(caller))
            (account, notCreated) = await Subject(f).OpenAsync(NewAgency, Dana);

        Assert.Null(account);
        Assert.Equal(FirstAdministratorAccount.NotCreated, notCreated);
        var row = Assert.Single(f.Audit.Entries);
        Assert.Equal((AuditCategories.Account, FirstAdministratorAccount.AuditAction, AuditOutcomes.Rejected, "Warning", NewAgency, Caller),
            (row.Category, row.ActionType, row.Outcome, row.Severity, row.AgencyId!.Value, row.UserId!.Value));
        // From where, in which session and in which request (CJIS AU-3).
        Assert.Equal((caller.Source, caller.ClientAddress, caller.SessionId, (Guid?)caller.CorrelationId),
            (row.Source, row.ClientAddress, row.SessionId, row.CorrelationId));
        Assert.Contains("DuplicateUserName", row.Payload);
        Assert.DoesNotContain("rivera", row.Payload + row.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(row.Subjects);
        Assert.Empty(new AgencySetUpResult(NewAgency, "Main Police", "MPD", new AgencyDefaultsResult(NewAgency, [], []), AgencyStructureSetUp.None, null, notCreated).GetAuditSubjects());
    }

    [Fact]
    public async Task A_role_that_cannot_be_given_leaves_no_account_or_says_that_one_was_left()
    {
        var f = Fakes();
        AgencyIsMade(f);
        f.Audit.Fail = true; // The warning row of restricted access given (D27) is written first, and cannot be.
        var withRecords = Dana with { Roles = [RoleNames.Admin, RoleNames.Records] };

        Assert.Equal((null, FirstAdministratorAccount.NotCreated), await Subject(f).OpenAsync(NewAgency, withRecords));
        Assert.Equal(["Create", "Delete"], f.Users.Calls);
        Assert.Empty(f.Roles.RoleWrites);

        f.Users.DeleteRefusals = [new UserAccountRefusal("ConcurrencyFailure", "Changed meanwhile.")];
        Assert.Equal((null, FirstAdministratorAccount.LeftWithoutRoles), await Subject(f).OpenAsync(NewAgency, withRecords));
    }

    [Fact]
    public async Task An_account_left_behind_is_recorded_as_one_with_what_refused_its_roles()
    {
        // The caller is not a member of the agency, so may give no role in it, and the account cannot be removed either.
        var f = Fakes();
        f.Users.DeleteRefusals = [new UserAccountRefusal("ConcurrencyFailure", "Changed meanwhile.")];

        Assert.Equal((null, FirstAdministratorAccount.LeftWithoutRoles), await Subject(f).OpenAsync(NewAgency, Dana));

        var row = Assert.Single(f.Audit.Entries);
        Assert.Equal(AuditOutcomes.Failed, row.Outcome);
        Assert.Contains("could not be given its roles or removed", row.Message);
        Assert.Contains(nameof(UnauthorizedAccessException), row.Payload);
        Assert.Equal([AuditSubject.ById(AuditSubjects.User, f.Users.CreatedId)], row.Subjects);
    }

    [Fact]
    public async Task Setup_waits_for_the_turn_the_role_and_user_saves_share()
    {
        var f = Fakes();
        Task<IAsyncDisposable> waiting;
        using (await LastAdministratorRule.SerializeAsync(default))
        {
            waiting = Subject(f).EnterAsync(NewAgency, default);
            Assert.False(waiting.IsCompleted);
        }

        await using var turn = await waiting.WaitAsync(TimeSpan.FromMinutes(1));
        Assert.Equal([NewAgency], Assert.Single(f.Turns.Taken));
    }
}
