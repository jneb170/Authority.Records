using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.CreateUserAccount;
using Modules.Records.Application.Users.Commands.DeleteUserAccount;
using Modules.Records.Application.Users.Commands.ResetUserAuthenticator;
using Modules.Records.Application.Users.Commands.ResetUserPassword;
using Modules.Records.Application.Users.Commands.UpdateUserAccount;
using Modules.Records.Application.Users.Queries.GetManageableUsers;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// The user administration requests of classic B1a: the form's rules in the validators, a refusal thrown as the exception
/// <c>/api/v1</c> maps (never returned, so the audit row says refused), and the order of the handlers' checks (the user's
/// reach first, so no refusal says that a user outside it exists).
/// </summary>
public sealed class UserAdministrationRequestTests
{
    private static readonly Guid Agency = Guid.NewGuid();

    private static CreateUserAccountCommand Create(string first = "Dana", string last = "Rivera", string email = "dana@agency.example",
        Guid? primary = null, IReadOnlyList<string>? roles = null) =>
        new(first, last, email, primary ?? Agency, roles ?? [RoleNames.Officer], []);

    [Fact]
    public void The_form_requires_names_an_email_address_a_home_agency_and_a_role()
    {
        var validator = new CreateUserAccountCommandValidator();
        Assert.True(validator.Validate(Create()).IsValid);

        var result = validator.Validate(Create(first: " ", last: "", email: "", primary: Guid.Empty, roles: [" "]));
        Assert.Equal(["Email", "FirstName", "LastName", "PrimaryAgencyId", "Roles"],
            result.Errors.Select(e => e.PropertyName).Distinct().Order(StringComparer.Ordinal));

        foreach (var email in new[] { "no-at-sign", "@agency.example", "dana@", "da@na@agency.example", "da na@agency.example" })
            Assert.Equal(["Email"], validator.Validate(Create(email: email)).Errors.Select(e => e.PropertyName));
        Assert.Equal(["Email"], validator.Validate(Create(email: new string('a', 250) + "@x.example")).Errors.Select(e => e.PropertyName));
        Assert.Equal(["FirstName"], validator.Validate(Create(first: new string('a', UserAccountInputRules.MaxNameLength + 1)))
            .Errors.Select(e => e.PropertyName));
        // Trimmed as the page trims them.
        Assert.True(validator.Validate(Create(first: " Dana ", email: " dana@agency.example ")).IsValid);
    }

    [Fact]
    public void An_update_needs_a_user_and_the_same_fields_and_a_list_a_page_at_a_time()
    {
        var validator = new UpdateUserAccountCommandValidator();
        Assert.True(validator.Validate(new UpdateUserAccountCommand(Guid.NewGuid(), "A", "B", "a@b.example", true, Agency, [RoleNames.Officer], [])).IsValid);
        Assert.Equal(["UserId", "Roles"], validator.Validate(new UpdateUserAccountCommand(Guid.Empty, "A", "B", "a@b.example", true, Agency, [], []))
            .Errors.Select(e => e.PropertyName));
        Assert.Equal(["AgencyIds"], validator.Validate(new UpdateUserAccountCommand(Guid.NewGuid(), "A", "B", "a@b.example", true, Agency,
            [RoleNames.Officer], [Guid.Empty])).Errors.Select(e => e.PropertyName));

        var list = new GetManageableUsersQueryValidator();
        Assert.True(list.Validate(new GetManageableUsersQuery()).IsValid);
        Assert.False(list.Validate(new GetManageableUsersQuery(0, 50)).IsValid);
        Assert.False(list.Validate(new GetManageableUsersQuery(1, Modules.Records.Application.Common.Paging.ListPaging.MaxPageSize + 1)).IsValid);
    }

    [Theory]
    [InlineData(UserAccountRefusals.NotFoundCode, UserAccountRefusals.OutsideAgency.IsTheBodys, typeof(InvalidOperationException), "User not found.")]
    [InlineData(UserRoleAssignmentRule.ManagedBySuperOnlyCode, UserAccountRefusals.OutsideAgency.IsTheBodys, typeof(InvalidOperationException), "User not found.")]
    [InlineData(UserAccountRefusals.OutsideAgencyCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(InvalidOperationException), "User not found.")]
    [InlineData(UserAccountRefusals.OutsideAgencyCode, UserAccountRefusals.OutsideAgency.IsTheBodys, typeof(UnauthorizedAccessException), "text")]
    [InlineData(UserRoleAssignmentRule.RoleNotHeldCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(UnauthorizedAccessException), "text")]
    [InlineData(UserRoleAssignmentRule.OwnRolesCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(UnauthorizedAccessException), "text")]
    [InlineData(UserRoleAssignmentRule.AccountTakeoverCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(UnauthorizedAccessException), "text")]
    [InlineData(UserAccountRefusals.DemoAccountCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(DemoAccountRefusedException), "text")]
    [InlineData(UserAccountRefusals.OwnPasswordCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(OwnPasswordResetRefusedException), OwnPasswordResetRefusedException.Text)]
    [InlineData(UserAccountRefusals.OwnAuthenticatorCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(OwnAuthenticatorResetRefusedException), OwnAuthenticatorResetRefusedException.Text)]
    [InlineData(UserRoleAssignmentRule.AuditUnavailableCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(AuditUnavailableException), "text")]
    [InlineData(UserRoleAssignmentRule.UnknownRoleCode, UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(ValidationException), null)]
    [InlineData("DuplicateUserName", UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(ValidationException), null)]
    [InlineData("ConcurrencyFailure", UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(DbUpdateConcurrencyException), "text")]
    [InlineData("PasswordTooShort", UserAccountRefusals.OutsideAgency.IsTheUsers, typeof(InvalidOperationException), "text")]
    public void A_refusal_is_thrown_as_the_exception_the_api_maps(string code, UserAccountRefusals.OutsideAgency outside, Type expected, string? message)
    {
        var thrown = Assert.ThrowsAny<Exception>(() => UserAccountRefusals.ThrowIfAny([new UserAccountRefusal(code, "text")], outside));

        Assert.IsType(expected, thrown);
        if (message is not null)
            Assert.Equal(message, thrown.Message);
        if (thrown is ValidationException validation)
            Assert.Equal(code == UserRoleAssignmentRule.UnknownRoleCode ? "Roles" : "Email", Assert.Single(validation.Errors).PropertyName);
    }

    [Fact]
    public void No_refusal_throws_nothing() => UserAccountRefusals.ThrowIfAny([], UserAccountRefusals.OutsideAgency.IsTheUsers);

    [Fact]
    public async Task A_user_out_of_reach_is_not_found_before_anything_else_is_checked_or_done()
    {
        var port = new Port { Manageable = null, Demo = true };
        var id = Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DeleteUserAccountHandler(port).Handle(new DeleteUserAccountCommand(id), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new UpdateUserAccountHandler(port).Handle(
            new UpdateUserAccountCommand(id, "A", "B", "a@b.example", false, Agency, ["NotARole"], []), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ResetUserPasswordHandler(port, new Tenant(Guid.NewGuid())).Handle(new ResetUserPasswordCommand(id), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ResetUserAuthenticatorHandler(port, new Tenant(Guid.NewGuid())).Handle(new ResetUserAuthenticatorCommand(id), default));

        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task A_demo_account_is_not_deleted_or_deactivated_and_an_administrators_own_password_is_not_reset()
    {
        var id = Guid.NewGuid();
        var port = new Port { Manageable = User(id, isActive: true), Demo = true };

        Assert.Equal(UserAccountRefusals.DemoAccountNotDeleted, (await Assert.ThrowsAsync<DemoAccountRefusedException>(() =>
            new DeleteUserAccountHandler(port).Handle(new DeleteUserAccountCommand(id), default))).Message);
        Assert.Equal(UserAccountRefusals.DemoAccountNotDeactivated, (await Assert.ThrowsAsync<DemoAccountRefusedException>(() =>
            new UpdateUserAccountHandler(port).Handle(new UpdateUserAccountCommand(id, "A", "B", "a@b.example", false, Agency, [RoleNames.Officer], []), default))).Message);
        Assert.Empty(port.Calls);

        // Nor its e-mail address changed (the owner's ruling of 13 December, #702), whether it stays active or not.
        Assert.Equal(UserAccountRefusals.DemoAccountEmailNotChanged, (await Assert.ThrowsAsync<DemoAccountRefusedException>(() =>
            new UpdateUserAccountHandler(port).Handle(new UpdateUserAccountCommand(id, "A", "B", "a@b.example", true, Agency, [RoleNames.Officer], []), default))).Message);
        Assert.Empty(port.Calls);

        // A change of letter case is a change too: the stored address would take it.
        Assert.Equal(UserAccountRefusals.DemoAccountEmailNotChanged, (await Assert.ThrowsAsync<DemoAccountRefusedException>(() =>
            new UpdateUserAccountHandler(port).Handle(new UpdateUserAccountCommand(id, "A", "B", $"{id:N}@AGENCY.example", true, Agency, [RoleNames.Officer], []), default))).Message);
        Assert.Empty(port.Calls);

        // Saved active with its address (surrounding spaces aside), a demo account is edited as any other.
        await new UpdateUserAccountHandler(port).Handle(new UpdateUserAccountCommand(id, " A ", "B", $" {id:N}@agency.example ", true, Agency, [RoleNames.Officer, RoleNames.Officer], []), default);
        Assert.Equal(["Update"], port.Calls);
        Assert.Equal("A", port.Saved!.FirstName);
        Assert.Equal([RoleNames.Officer], port.Saved.Roles);

        // Their own password is refused before the user is even looked up.
        var own = new Port { Manageable = User(id, isActive: true) };
        var refused = await Assert.ThrowsAsync<OwnPasswordResetRefusedException>(() =>
            new ResetUserPasswordHandler(own, new Tenant(id)).Handle(new ResetUserPasswordCommand(id), default));
        Assert.Contains("/account/set-password", refused.Message);
        Assert.IsAssignableFrom<UnauthorizedAccessException>(refused);
        Assert.Empty(own.Calls);
    }

    [Fact]
    public async Task An_administrators_own_authenticator_app_is_not_reset_and_anyone_elses_e_mail_change_is_saved()
    {
        // The owner's ruling of 13 December (#702), as for their own password: refused before the user is even looked up.
        var id = Guid.NewGuid();
        var own = new Port { Manageable = User(id) };
        var refused = await Assert.ThrowsAsync<OwnAuthenticatorResetRefusedException>(() =>
            new ResetUserAuthenticatorHandler(own, new Tenant(id)).Handle(new ResetUserAuthenticatorCommand(id), default));
        Assert.Contains("/account/mfa", refused.Message);
        Assert.IsAssignableFrom<UnauthorizedAccessException>(refused);
        Assert.Empty(own.Calls);

        // Another user's is reset; and with the demo off, or for an account that is not a demo one, an e-mail change is saved.
        await new ResetUserAuthenticatorHandler(own, new Tenant(Guid.NewGuid())).Handle(new ResetUserAuthenticatorCommand(id), default);
        Assert.Equal(["ResetAuthenticator"], own.Calls);
        await new UpdateUserAccountHandler(own).Handle(new UpdateUserAccountCommand(id, "A", "B", "new@agency.example", true, Agency, [RoleNames.Officer], []), default);
        Assert.Equal(["ResetAuthenticator", "Update"], own.Calls);
        Assert.Equal("new@agency.example", own.Saved!.Email);
    }

    [Fact]
    public async Task The_list_is_paged_in_a_fixed_order_ending_with_the_id()
    {
        var a = Guid.Parse("00000000-0000-0000-0000-00000000000a");
        var b = Guid.Parse("00000000-0000-0000-0000-00000000000b");
        var c = Guid.Parse("00000000-0000-0000-0000-00000000000c");
        var port = new Port { All = [User(b, last: "Smith"), User(c, last: "adams"), User(a, last: "Smith")] };
        var handler = new GetManageableUsersHandler(port, new Tenant(Guid.NewGuid()));

        var first = await handler.Handle(new GetManageableUsersQuery(1, 2), default);
        var last = await handler.Handle(new GetManageableUsersQuery(5, 2), default);

        Assert.Equal([c, a], first.Items.Select(u => u.Id));
        Assert.Equal((3, 2, 1), (first.TotalCount, last.PageNumber, last.Items.Count));
        Assert.Equal(b, last.Items[0].Id);
    }

    [Fact]
    public void A_temporary_password_never_reaches_a_string_of_its_answer()
    {
        Assert.DoesNotContain("Orchard-Window-Brisk-17", new CreatedUserAccount(Guid.NewGuid(), "Orchard-Window-Brisk-17").ToString());
        Assert.DoesNotContain("Orchard-Window-Brisk-17", new TemporaryPasswordIssued("Orchard-Window-Brisk-17").ToString());
        Assert.DoesNotContain("Orchard-Window-Brisk-17", new UserAccountCreation([], Guid.NewGuid(), "Orchard-Window-Brisk-17").ToString());
        Assert.DoesNotContain("Orchard-Window-Brisk-17", new UserPasswordReset([], "Orchard-Window-Brisk-17").ToString());
    }

    private static ManagedUserDto User(Guid id, bool isActive = true, string last = "Tester") =>
        new(id, $"{id:N}@agency.example", "First", last, $"First {last}", isActive, Agency, [RoleNames.Officer], [], false, true);

    private sealed class Tenant(Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => Agency;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>The port, answering as told and recording the changes asked of it.</summary>
    private sealed class Port : IUserAccountAdministration
    {
        public ManagedUserDto? Manageable { get; init; }
        public bool Demo { get; init; }
        public IReadOnlyList<ManagedUserDto> All { get; init; } = [];
        public List<string> Calls { get; } = [];
        public UserAccountChanges? Saved { get; private set; }

        public Task<IReadOnlyList<ManagedUserDto>> ListManageableAsync(Guid jurisdictionId) => Task.FromResult(All);
        public Task<ManagedUserDto?> FindManageableAsync(Guid userId) => Task.FromResult(Manageable);
        public Task<IReadOnlyList<string>> GetAssignableRolesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<UserAgencyOptionDto>> GetAgencyOptionsAsync(Guid jurisdictionId) => Task.FromResult<IReadOnlyList<UserAgencyOptionDto>>([]);
        public Task<bool> IsProtectedDemoAccountAsync(Guid userId) => Task.FromResult(Demo);

        public Task<UserAccountCreation> CreateAsync(NewUserAccount account) => Done(new UserAccountCreation([], Guid.NewGuid(), "Harbor-Lantern-Quiet-42"), "Create");

        public Task<IReadOnlyList<UserAccountRefusal>> UpdateAsync(Guid userId, UserAccountChanges changes)
        {
            Saved = changes;
            return Done<IReadOnlyList<UserAccountRefusal>>([], "Update");
        }

        public Task<UserPasswordReset> ResetPasswordAsync(Guid userId) => Done(new UserPasswordReset([], "Harbor-Lantern-Quiet-42"), "ResetPassword");
        public Task<IReadOnlyList<UserAccountRefusal>> UnlockAsync(Guid userId) => Done<IReadOnlyList<UserAccountRefusal>>([], "Unlock");
        public Task<IReadOnlyList<UserAccountRefusal>> ResetAuthenticatorAsync(Guid userId) => Done<IReadOnlyList<UserAccountRefusal>>([], "ResetAuthenticator");
        public Task<IReadOnlyList<UserAccountRefusal>> DeleteAsync(Guid userId) => Done<IReadOnlyList<UserAccountRefusal>>([], "Delete");

        private Task<T> Done<T>(T answer, string call)
        {
            Calls.Add(call);
            return Task.FromResult(answer);
        }
    }
}
