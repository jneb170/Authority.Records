using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Pages.Super;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The Blazor page of a jurisdiction's administrators: "Remove Admin" says where Super deletes the narrative templates somebody with no
/// home agency kept (roadmap 3.11 PR 13c), and not for an agency's own administrator, whose templates are not Super's to delete.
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
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var users = DispatchProxy.Create<IUserManagementService, OneAdministrator>();
        ((OneAdministrator)(object)users).HomeAgency = ofNoAgency ? Guid.Empty : Agency;
        _context.Services.AddSingleton(users);
        _context.Services.AddSingleton(DispatchProxy.Create<IJurisdictionManagementService, OneJurisdiction>());
        var page = _context.Render<JurisdictionAdmins>(p => p.Add(x => x.JurisdictionId, Region));

        page.FindAll("button").Single(b => b.TextContent == "Remove Admin").Click();
        page.FindAll("button").Single(b => b.TextContent == "Confirm").Click();

        var said = page.Find(".alert-success").TextContent;
        Assert.StartsWith("Admin role removed from Lee Marsh.", said, StringComparison.Ordinal);
        Assert.Equal(ofNoAgency, said.Contains("delete them under Former administrators in the menu", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(((OneAdministrator)(object)users).RolesSaved));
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
