using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.UI.Pages.Admin;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// The classic Users page after roadmap 1.5 PR 6b-1 (D14; the owner's ruling of 9 December, question 2): an administrator
/// never types a password. Creating a user and resetting a password show the password the server generated, once, with
/// "Copy" and the rule that it must be changed at first sign-in within 7 days, and "Done" takes it off the page.
/// </summary>
public sealed class UsersPageTemporaryPasswordTests : IDisposable
{
    private const string Generated = "abcd-efgh-jkmn-pqrs-tuvw";
    private const string RuleText = "The user must change it at first sign-in, within 7 days.";
    private static readonly Guid Jurisdiction = Guid.NewGuid();

    private readonly BunitContext _context = new();
    private readonly FakeUsers _users = new();
    private readonly Agency _agency = Agency.Create(Jurisdiction, "Test PD", "TPD");

    public UsersPageTemporaryPasswordTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddSingleton<IUserManagementService>(_users);
        _context.Services.AddSingleton<IAgencyManagementService>(new FakeAgencies(_agency));
        _context.Services.AddSingleton<IKeyboardShortcutService>(new FakeShortcuts());
        _context.AddAuthorization().SetAuthorized("admin@example.test").SetClaims(new Claim("jurisdiction", Jurisdiction.ToString()));
    }

    [Fact]
    public async Task The_form_takes_no_password_and_a_new_users_generated_password_is_shown_once()
    {
        var page = _context.Render<Users>();
        Button(page, "New User").Click();

        Assert.Empty(page.FindAll("input[type=password]"));
        Assert.Empty(page.FindAll("#users-f-password"));
        Assert.Contains("A temporary password is made for the new user and shown once when you save.", page.Markup);

        page.Find("#users-first-name").Change("Pat");
        page.Find("#users-last-name").Change("Lee");
        page.Find("#users-email").Change("pat.lee@example.test");
        page.Find("#users-primary-agency").Change(_agency.Id.ToString());
        page.Find("#role_Officer").Change(true);
        await Button(page, "Save").ClickAsync(new());

        var created = Assert.Single(_users.Created);
        Assert.Equal(("Pat", "Lee", "pat.lee@example.test", _agency.Id), created);
        Assert.Equal(Generated, page.Find("#users-temporary-password").TextContent);
        Assert.Contains(RuleText, page.Markup);
        Assert.Contains("Temporary password for Pat Lee", page.Markup);

        Button(page, "Done").Click();

        Assert.DoesNotContain(Generated, page.Markup);
        Assert.DoesNotContain(RuleText, page.Markup);
    }

    [Fact]
    public async Task A_reset_asks_first_then_shows_the_generated_password_once_and_copies_it()
    {
        var officer = _users.Add("Sam", "Ruiz");
        var copy = _context.JSInterop.SetupVoid("navigator.clipboard.writeText", Generated);
        var page = _context.Render<Users>();

        Button(page, "Reset password").Click();
        Assert.Empty(_users.Resets);
        Assert.Contains("Replace the password of \"Sam Ruiz\" with a temporary one?", page.Markup);
        await Button(page, "Confirm").ClickAsync(new());

        Assert.Equal([officer], _users.Resets);
        Assert.Equal(Generated, page.Find("#users-temporary-password").TextContent);
        Assert.Contains(RuleText, page.Markup);

        copy.SetVoidResult();
        await Button(page, "Copy").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("Copied.", page.Markup));
        Assert.Single(copy.Invocations);

        Button(page, "Done").Click();
        Assert.DoesNotContain(Generated, page.Markup);
    }

    [Fact]
    public async Task A_refused_reset_shows_the_reason_and_no_password()
    {
        _users.Add("Sam", "Ruiz");
        _users.RefuseReset = true;
        var page = _context.Render<Users>();

        Button(page, "Reset password").Click();
        await Button(page, "Confirm").ClickAsync(new());

        Assert.Contains(UserManagementService.OutsideYourAgencies, page.Markup);
        Assert.Empty(page.FindAll("#users-temporary-password"));
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<Users> page, string text) =>
        page.FindAll("button").First(b => b.TextContent.Trim().EndsWith(text, StringComparison.Ordinal));

    public void Dispose() => _context.Dispose();

    private sealed class FakeUsers : IUserManagementService
    {
        private readonly List<UserDto> _list = [];

        public List<(string First, string Last, string Email, Guid Agency)> Created { get; } = [];

        public List<string> Resets { get; } = [];

        public bool RefuseReset { get; set; }

        public string Add(string first, string last)
        {
            var id = Guid.NewGuid().ToString();
            _list.Add(new UserDto(id, $"{first.ToLowerInvariant()}@example.test", first, last, $"{first} {last}", true, Jurisdiction,
                Guid.Empty, ["Officer"], []));
            return id;
        }

        public Task<List<UserDto>> GetManageableUsersAsync(Guid jurisdictionId) => Task.FromResult(_list.ToList());

        public Task<IReadOnlySet<Guid>?> GetManageableAgencyIdsAsync() => Task.FromResult<IReadOnlySet<Guid>?>(null);

        public Task<List<string>> GetAvailableRolesAsync() => Task.FromResult(new List<string> { "Officer" });

        public Task<UserCreation> CreateAsync(string firstName, string lastName, string email, Guid jurisdictionId, Guid primaryAgencyId,
            IEnumerable<string> roles, IEnumerable<Guid> agencyIds)
        {
            Created.Add((firstName, lastName, email, primaryAgencyId));
            return Task.FromResult(new UserCreation(IdentityResult.Success, Guid.NewGuid().ToString(), Generated));
        }

        public Task<PasswordReset> ResetPasswordAsync(string userId)
        {
            Resets.Add(userId);
            return Task.FromResult(RefuseReset
                ? new PasswordReset(IdentityResult.Failed(new IdentityError { Code = "OutsideAgency", Description = UserManagementService.OutsideYourAgencies }), null)
                : new PasswordReset(IdentityResult.Success, Generated));
        }

        public Task<List<UserDto>> GetAllAsync() => throw new NotSupportedException();
        public Task<List<UserDto>> GetByJurisdictionAsync(Guid jurisdictionId) => throw new NotSupportedException();
        public Task<UserDto?> GetByIdAsync(string userId) => throw new NotSupportedException();
        public Task<UserDto?> GetManageableByIdAsync(string userId) => throw new NotSupportedException();
        public Task<(IdentityResult Result, string? UserId)> CreateAsync(string firstName, string lastName, string email, string password,
            Guid jurisdictionId, Guid primaryAgencyId, IEnumerable<string> roles, IEnumerable<Guid> agencyIds) =>
            throw new NotSupportedException("The Users page never sends a typed password.");
        public Task<IdentityResult> UpdateAsync(string userId, string firstName, string lastName, string email, bool isActive,
            Guid primaryAgencyId, IEnumerable<string> roles, IEnumerable<Guid> agencyIds) => throw new NotSupportedException();
        public Task<IdentityResult> UnlockAsync(string userId) => throw new NotSupportedException();
        public Task<IdentityResult> ResetMfaAsync(string userId) => throw new NotSupportedException();
        public Task<bool> IsDemoAccountAsync(string userId) => throw new NotSupportedException();
        public Task<IdentityResult> DeleteAsync(string userId) => throw new NotSupportedException();
        public Task<List<Agency>> GetAgenciesForUserAsync(string userId) => throw new NotSupportedException();
    }

    private sealed class FakeAgencies(Agency agency) : IAgencyManagementService
    {
        public Task<List<Agency>> GetByJurisdictionAsync(Guid jurisdictionId) => Task.FromResult(new List<Agency> { agency });
        public Task<Agency?> GetByIdAsync(Guid id) => throw new NotSupportedException();
        public Task<(bool Success, string? Error)> UpdateAsync(Guid id, string name, string code) => throw new NotSupportedException();
        public Task<(bool Success, string? Error)> DeleteAsync(Guid id) => throw new NotSupportedException();
    }

    private sealed class FakeShortcuts : IKeyboardShortcutService
    {
#pragma warning disable CS0067 // The page subscribes; these tests press no keys.
        public event Action? OnNew;
        public event Action? OnModify;
        public event Action? OnRelease;
        public event Action? OnSave;
#pragma warning restore CS0067

        public void Invoke(string key) { }
    }
}
