using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Users.Commands.UnlockLockedOutAdministrator;
using Modules.Records.Application.Users.Queries.GetLockedOutAdministrators;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// A Super user's unlock of an administrator nobody else can unlock (roadmap 1.5) through the real host's pipeline and accounts, as the
/// jurisdiction's Admins page sends it: who may ask, what it changes and what the audit log keeps of it. Whom it is for is
/// <c>LockedOutAdministratorTests</c>'.
/// </summary>
public sealed class LockedOutAdministratorHostTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private Task<TestAccount> SuperAsync() => host.CreateUserAsync(RoleNames.Super, Guid.Empty);

    /// <summary>An agency of its own with one administrator, whom five wrong passwords have locked.</summary>
    private async Task<(Guid Agency, TestAccount Administrator)> LockedAsync(string name)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: name, code: name[..3].ToUpperInvariant());
        var administrator = await host.CreateUserAsync(RoleNames.Admin, agency);
        await LockAsync(administrator);
        return (agency, administrator);
    }

    private async Task LockAsync(TestAccount account)
    {
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();
        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostPasswordAsync(account.Email, "Wrong-Harbor-Lantern-7")).StatusCode);
        Assert.NotNull((await StoredAsync(account)).LockoutEnd);
    }

    private async Task<ApplicationUser> StoredAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(account.Email))!;
    }

    private Task<IReadOnlyList<LockedOutAdministratorDto>> ListAsync(TestAccount super) =>
        host.SendAsAsync(super, new GetLockedOutAdministratorsQuery(ApiTestHost.JurisdictionId));

    [Fact]
    public async Task Super_unlocks_an_agencys_only_administrator_who_signs_in_as_before_and_the_log_says_who_did_it()
    {
        var (agency, administrator) = await LockedAsync("Lonely Police");
        var before = await StoredAsync(administrator);
        var super = await SuperAsync();

        var listed = Assert.Single(await ListAsync(super), p => p.UserId == administrator.UserId);
        Assert.Equal((administrator.DisplayName, administrator.Email, true), (listed.Name, listed.Email, listed.CanUnlock));
        Assert.Equal(["Lonely Police"], listed.Agencies);

        await host.SendAsAsync(super, new UnlockLockedOutAdministratorCommand(administrator.UserId));

        var after = await StoredAsync(administrator);
        Assert.Equal((null, 0), (after.LockoutEnd, after.AccessFailedCount));
        Assert.Equal((before.PasswordHash, before.SecurityStamp, true, null),
            (after.PasswordHash, after.SecurityStamp, after.TwoFactorEnabled, after.PasswordChangeRequired));
        Assert.DoesNotContain(await ListAsync(super), p => p.UserId == administrator.UserId);
        // The same password and the same authenticator.
        using (await host.SignedInAsync(administrator)) { }

        var rows = await host.AuditRowsOfAsync(super.UserId);
        // The account's change row names the person and stands in their agency's own log, so its administrators see that a Super user did it.
        var change = Assert.Single(rows, r => r.Message == "Account unlocked.");
        Assert.Equal((AuditCategories.Account, administrator.UserId, ApiTestHost.JurisdictionId, agency),
            (change.Category, change.AggregateId, change.JurisdictionId, change.AgencyId));
        // The request itself stands in the Super user's own log, naming the person too.
        var asked = Assert.Single(rows, r => r.RequestName == nameof(UnlockLockedOutAdministratorCommand));
        Assert.Equal((AuditOutcomes.Succeeded, administrator.UserId), (asked.Outcome, asked.AggregateId));
        // The first look showed them.
        var look = rows.First(r => r.RequestName == nameof(GetLockedOutAdministratorsQuery));
        Assert.Contains(administrator.UserId,
            look.SubjectCount == 1 ? [look.AggregateId] : (await host.AuditSubjectsAsync(look.Id)).Select(s => s.RecordId));

        // A second press finds nothing to unlock.
        Assert.Equal(UnlockLockedOutAdministratorHandler.NotLockedCode, (await Assert.ThrowsAsync<DomainException>(() =>
            host.SendAsAsync(super, new UnlockLockedOutAdministratorCommand(administrator.UserId)))).Code);
    }

    [Fact]
    public async Task One_whom_a_colleague_can_unlock_is_refused_and_the_refusal_is_recorded()
    {
        var (agency, administrator) = await LockedAsync("Paired Police");
        var colleague = await host.CreateUserAsync(RoleNames.Admin, agency);
        var super = await SuperAsync();

        Assert.False(Assert.Single(await ListAsync(super), p => p.UserId == administrator.UserId).CanUnlock);
        Assert.Equal(UnlockLockedOutAdministratorHandler.AnotherAdministratorCanCode, (await Assert.ThrowsAsync<DomainException>(() =>
            host.SendAsAsync(super, new UnlockLockedOutAdministratorCommand(administrator.UserId)))).Code);
        Assert.NotNull((await StoredAsync(administrator)).LockoutEnd);
        var refused = Assert.Single(await host.AuditRowsOfAsync(super.UserId), r => r.RequestName == nameof(UnlockLockedOutAdministratorCommand));
        Assert.Equal((AuditOutcomes.Rejected, administrator.UserId), (refused.Outcome, refused.AggregateId));

        // The colleague does it, or, locked out too, is no longer in the way.
        await LockAsync(colleague);
        await host.SendAsAsync(super, new UnlockLockedOutAdministratorCommand(administrator.UserId));
        using var client = await host.SignedInAsync(administrator);
        Assert.True((await client.PostAsync($"/api/v1/users/{colleague.UserId}/unlock")).IsSuccessStatusCode);
        Assert.Null((await StoredAsync(colleague)).LockoutEnd);
    }

    [Fact]
    public async Task An_officer_and_a_Super_user_are_not_there()
    {
        var (agency, _) = await LockedAsync("Closed Police");
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var otherSuper = await SuperAsync();
        await LockAsync(officer);
        await LockAsync(otherSuper);
        var super = await SuperAsync();

        foreach (var account in new[] { officer, otherSuper })
        {
            Assert.DoesNotContain(await ListAsync(super), p => p.UserId == account.UserId);
            Assert.Equal("User not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                host.SendAsAsync(super, new UnlockLockedOutAdministratorCommand(account.UserId)))).Message);
            Assert.NotNull((await StoredAsync(account)).LockoutEnd);
        }
    }

    [Theory]
    [InlineData(true)] // a jurisdiction administrator
    [InlineData(false)] // another agency's
    public async Task No_administrator_may_ask_or_unlock_this_way(bool ofNoAgency)
    {
        var (_, administrator) = await LockedAsync("Quiet Police");
        var other = await host.CreateUserAsync(RoleNames.Admin, ofNoAgency ? Guid.Empty : ApiTestHost.AgencyB);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ListAsync(other));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            host.SendAsAsync(other, new UnlockLockedOutAdministratorCommand(administrator.UserId)));
        Assert.NotNull((await StoredAsync(administrator)).LockoutEnd);
    }
}
