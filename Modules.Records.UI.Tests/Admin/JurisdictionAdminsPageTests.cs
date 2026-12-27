using System.Reflection;
using Bunit;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Users.Commands.UnlockLockedOutAdministrator;
using Modules.Records.Application.Users.Queries.GetLockedOutAdministrators;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.UI.Pages.Super;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The Blazor page of a jurisdiction's administrators: "Remove Admin" says where Super deletes the narrative templates somebody with no
/// home agency kept (roadmap 3.11 PR 13c), and not for an agency's own administrator, whose templates are not Super's to delete. Above
/// them, the administrators who are locked out, with Unlock for one nobody else can unlock (roadmap 1.5).
/// </summary>
public sealed class JurisdictionAdminsPageTests : IDisposable
{
    private static readonly Guid Region = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Agency = Guid.Parse("50000000-0000-0000-0000-00000000000a");
    private readonly BunitContext _context = new();

    public void Dispose() => _context.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removing_an_administrator_of_no_agency_says_where_their_templates_are_deleted(bool ofNoAgency)
    {
        var (page, users) = Show(new LockedOut(), ofNoAgency ? Guid.Empty : Agency);
        Assert.Empty(page.FindAll("#jurisdiction-admins-locked"));

        Press(page, "Remove Admin");
        Press(page, "Confirm");

        var said = page.Find(".alert-success").TextContent;
        Assert.StartsWith("Admin role removed from Lee Marsh.", said, StringComparison.Ordinal);
        Assert.Equal(ofNoAgency, said.Contains("delete them under Former administrators in the menu", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(users.RolesSaved));
    }

    [Fact]
    public void Who_is_locked_out_is_listed_and_only_one_nobody_else_can_unlock_has_the_button()
    {
        var sender = new LockedOut();
        sender.People.AddRange([Locked("Dana Rivera", canUnlock: true), Locked("Kim Ortiz", canUnlock: false), Locked("Lee Marsh", canUnlock: true, home: false)]);
        var (page, _) = Show(sender, Agency);

        Assert.Equal([Region], sender.Asked);
        var rows = page.FindAll("#jurisdiction-admins-locked li").Select(r => r.QuerySelectorAll("div > div, button, span").Select(c => c.TextContent.Trim()).ToList()).ToList();
        Assert.Equal(["Dana Rivera", "dana.rivera@agency.example", "Central Police, North Police", "Unlock"], rows[0]);
        Assert.Equal("Another administrator can unlock them on the Users page.", rows[1][3]);
        Assert.Equal(("Whole jurisdiction", "Unlock"), (rows[2][2], rows[2][3]));

        page.Find("button[aria-label='Unlock Dana Rivera']").Click();
        Assert.Contains("call them back on a number you already had", page.Find(".modal-body").TextContent, StringComparison.Ordinal);
        Press(page, "Cancel");
        Assert.Empty(sender.Unlocked);

        page.Find("button[aria-label='Unlock Dana Rivera']").Click();
        Press(page, "Confirm");
        Assert.Equal([sender.People[0].UserId], sender.Unlocked);
        Assert.StartsWith("Dana Rivera is unlocked and can sign in again,", page.Find(".alert-success[role=status]").TextContent, StringComparison.Ordinal);
        // Read again: the server says who is still locked out.
        Assert.Equal(2, sender.Asked.Count);
    }

    [Fact]
    public void One_whose_temporary_password_ran_out_is_not_said_to_be_able_to_sign_in()
    {
        var sender = new LockedOut();
        sender.People.AddRange([Locked("Dana Rivera", canUnlock: true, expired: true), Locked("Kim Ortiz", canUnlock: true)]);
        var (page, _) = Show(sender, Agency);

        var rows = page.FindAll("#jurisdiction-admins-locked li").Select(r => r.TextContent).ToList();
        Assert.Contains("Their temporary password has run out, so unlocking alone does not let them sign in.", rows[0], StringComparison.Ordinal);
        Assert.DoesNotContain("run out", rows[1], StringComparison.Ordinal);

        page.Find("button[aria-label='Unlock Dana Rivera']").Click();
        Press(page, "Confirm");
        Assert.Equal("Dana Rivera is unlocked, but can't sign in until their temporary password, which has run out, is reset.",
            page.Find(".alert-success").TextContent);
    }

    [Fact]
    public void A_refused_unlock_says_why_and_the_list_is_read_again()
    {
        var sender = new LockedOut { OnUnlock = () => throw new DomainException(UnlockLockedOutAdministratorHandler.NotLockedCode, UnlockLockedOutAdministratorHandler.NotLocked) };
        sender.People.Add(Locked("Dana Rivera", canUnlock: true));
        var (page, _) = Show(sender, Agency);

        page.Find("button[aria-label='Unlock Dana Rivera']").Click();
        sender.People.Clear();
        Press(page, "Confirm");

        Assert.Equal(UnlockLockedOutAdministratorHandler.NotLocked, page.Find(".alert-danger[role=alert]").TextContent);
        Assert.Empty(page.FindAll(".alert-success"));
        Assert.Empty(page.FindAll("#jurisdiction-admins-locked"));
    }

    [Fact]
    public void When_who_is_locked_out_cannot_be_read_the_page_says_so_and_still_works()
    {
        var (page, _) = Show(new LockedOut { OnList = () => throw new InvalidOperationException("The audit log is down.") }, Agency);

        Assert.Equal("Who is locked out could not be read. The audit log is down.", page.Find(".alert-warning").TextContent);
        Assert.Single(page.FindAll("button"), b => b.TextContent == "Remove Admin");
    }

    private (IRenderedComponent<JurisdictionAdmins> Page, OneAdministrator Users) Show(LockedOut sender, Guid homeAgency)
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var users = DispatchProxy.Create<IUserManagementService, OneAdministrator>();
        ((OneAdministrator)(object)users).HomeAgency = homeAgency;
        _context.Services.AddSingleton(users);
        _context.Services.AddSingleton(DispatchProxy.Create<IJurisdictionManagementService, OneJurisdiction>());
        _context.Services.AddSingleton<ISender>(sender);
        return (_context.Render<JurisdictionAdmins>(p => p.Add(x => x.JurisdictionId, Region)), (OneAdministrator)(object)users);
    }

    private static void Press(IRenderedComponent<JurisdictionAdmins> page, string button) =>
        page.FindAll("button").Single(b => b.TextContent == button).Click();

    internal static LockedOutAdministratorDto Locked(string name, bool canUnlock, bool home = true, bool expired = false) =>
        new(Guid.NewGuid(), name, $"{name.Replace(' ', '.').ToLowerInvariant()}@agency.example", ["Central Police", "North Police"], home, canUnlock, expired);

    /// <summary>The server, as the page asks who is locked out and unlocks one.</summary>
    internal sealed class LockedOut : ISender
    {
        public List<LockedOutAdministratorDto> People { get; } = [];
        public List<Guid> Asked { get; } = [];
        public List<Guid> Unlocked { get; } = [];
        public Action? OnList { get; init; }
        public Action? OnUnlock { get; init; }

        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            OnList?.Invoke();
            Asked.Add(Assert.IsType<GetLockedOutAdministratorsQuery>(request).JurisdictionId);
            return (TResponse)(object)People.ToList();
        }

        public async Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
        {
            await Task.CompletedTask;
            OnUnlock?.Invoke();
            Unlocked.Add(Assert.IsType<UnlockLockedOutAdministratorCommand>(request).UserId);
        }

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>One administrator, whose roles can be saved.</summary>
    public class OneAdministrator : DispatchProxy
    {
        public Guid HomeAgency { get; set; }
        public List<string[]> RolesSaved { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IUserManagementService.GetByJurisdictionAsync):
                    return Task.FromResult(new List<UserDto>
                    {
                        new("lee", "lee.marsh@region.example", "Lee", "Marsh", "Lee Marsh", true, Region, HomeAgency, [RoleNames.Admin], []),
                    });
                case nameof(IUserManagementService.UpdateAsync):
                    RolesSaved.Add([.. (IEnumerable<string>)args![6]!]);
                    return Task.FromResult(IdentityResult.Success);
                default:
                    throw new NotSupportedException($"{targetMethod.Name} is not used by these tests.");
            }
        }
    }

    public class OneJurisdiction : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IJurisdictionManagementService.GetByIdAsync)
                ? Task.FromResult<Jurisdiction?>(Jurisdiction.Create("Travis County", "TX", "TRV"))
                : throw new NotSupportedException($"{targetMethod.Name} is not used by these tests.");
    }
}
