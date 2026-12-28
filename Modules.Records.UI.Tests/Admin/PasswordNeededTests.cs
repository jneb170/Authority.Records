using System.Reflection;
using Bunit;
using Bunit.TestDoubles;
using MediatR;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Pages.Admin;
using Modules.Records.UI.Pages.Super;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;
using Fakes = Modules.Records.UI.Tests.Admin.ConfigurationsPrintSectionsTests;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The older pages when the server wants the password again before an administrator's change (roadmap 1.5 PR 7b, D19): the page stays up
/// with what was typed, says that nothing was changed, and links to where the password is given; making the change again makes it. An
/// exception a page lets through would end the person's whole session on it instead.
/// </summary>
public sealed class PasswordNeededTests : IDisposable
{
    private static readonly Guid Region = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private readonly BunitContext _context = new();
    private readonly Asking _server = new();

    public PasswordNeededTests() => _context.JSInterop.Mode = JSRuntimeMode.Loose;

    public void Dispose() => _context.Dispose();

    /// <summary>The server: refuses each change until the password is given, and keeps those it then makes.</summary>
    public sealed class Asking
    {
        public bool Confirmed { get; set; }
        public List<string> Made { get; } = [];

        public void Change(string what)
        {
            if (!Confirmed)
                throw new ReauthenticationRequiredException();
            Made.Add(what);
        }
    }

    private static AngleSharp.Dom.IElement Button<T>(IRenderedComponent<T> page, string text) where T : IComponent
        => page.FindAll("button").Single(b => b.TextContent.Trim().StartsWith(text, StringComparison.Ordinal));

    /// <summary>What the page shows after the refusal, with the address the password is given at; nothing was changed.</summary>
    private void AssertAsked<T>(IRenderedComponent<T> page, string returnTo) where T : IComponent
    {
        var alert = page.Find(".alert-warning[role=alert]");
        Assert.Contains("Nothing has been changed yet.", alert.TextContent, StringComparison.Ordinal);
        var link = alert.QuerySelector("a")!;
        Assert.Equal("/account/unlock?returnUrl=" + Uri.EscapeDataString(returnTo), link.GetAttribute("href"));
        // In a new tab, or what was typed on this page would be gone.
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Empty(_server.Made);
    }

    private static void AssertNotAsked<T>(IRenderedComponent<T> page) where T : IComponent
        => Assert.Empty(page.FindAll("a[href^='/account/unlock']"));

    [Fact]
    public void A_region_made_on_the_Super_page_waits_for_the_password_and_keeps_what_was_typed()
    {
        _context.Services.AddSingleton<IAgencyClock>(new Fakes.FakeClock());
        _context.Services.AddSingleton(Service<IJurisdictionManagementService>());
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("/super/jurisdictions");
        var page = _context.Render<Jurisdictions>();
        AssertNotAsked(page);

        Button(page, "New Jurisdiction").Click();
        page.Find("#jurisdictions-name").Change("Travis County");
        Button(page, "Save").Click();
        AssertAsked(page, "/super/jurisdictions");
        Assert.Equal("Travis County", page.Find("#jurisdictions-name").GetAttribute("value"));

        // Given up: nothing is left to make again. The next one asks as the first did.
        Button(page, "Cancel").Click();
        AssertNotAsked(page);
        Button(page, "New Jurisdiction").Click();
        page.Find("#jurisdictions-name").Change("Travis County");
        Button(page, "Save").Click();
        AssertAsked(page, "/super/jurisdictions");

        _server.Confirmed = true;
        Button(page, "Save").Click();
        Assert.Equal(["CreateAsync"], _server.Made);
        AssertNotAsked(page);
        Assert.Empty(page.FindAll("#jurisdictions-name"));
    }

    [Fact]
    public void Taking_a_regions_administrator_away_waits_for_the_password()
    {
        _context.Services.AddSingleton(Service<IJurisdictionManagementService>());
        _context.Services.AddSingleton(Service<IUserManagementService>());
        _context.Services.AddSingleton<ISender>(new JurisdictionAdminsPageTests.LockedOut());
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/super/jurisdictions/{Region}/admins");
        var page = _context.Render<JurisdictionAdmins>(p => p.Add(x => x.JurisdictionId, Region));

        void Remove()
        {
            Button(page, "Remove Admin").Click();
            Button(page, "Confirm").Click();
        }

        Remove();
        AssertAsked(page, $"/super/jurisdictions/{Region}/admins");
        Assert.Empty(page.FindAll(".alert-success"));

        _server.Confirmed = true;
        Remove();
        Assert.Equal(["UpdateAsync"], _server.Made);
        AssertNotAsked(page);
    }

    [Fact]
    public void Unlocking_an_administrator_waits_for_the_password()
    {
        var sender = new JurisdictionAdminsPageTests.LockedOut { OnUnlock = () => _server.Change("Unlock") };
        sender.People.Add(JurisdictionAdminsPageTests.Locked("Dana Rivera", canUnlock: true));
        _context.Services.AddSingleton(Service<IJurisdictionManagementService>());
        _context.Services.AddSingleton(Service<IUserManagementService>());
        _context.Services.AddSingleton<ISender>(sender);
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/super/jurisdictions/{Region}/admins");
        var page = _context.Render<JurisdictionAdmins>(p => p.Add(x => x.JurisdictionId, Region));

        void Unlock()
        {
            Button(page, "Unlock").Click();
            Button(page, "Confirm").Click();
        }

        Unlock();
        AssertAsked(page, $"/super/jurisdictions/{Region}/admins");
        Assert.Empty(page.FindAll(".alert-success"));

        _server.Confirmed = true;
        Unlock();
        Assert.Equal(["Unlock"], _server.Made);
        AssertNotAsked(page);
    }

    [Fact]
    public void Renaming_and_deleting_an_agency_wait_for_the_password()
    {
        _context.Services.AddSingleton<IAgencyClock>(new Fakes.FakeClock());
        _context.Services.AddSingleton(Service<IAgencyManagementService>());
        _context.Services.AddSingleton(Service<IAgencySetupService>());
        _context.Services.AddSingleton<ICurrentUserContext>(new AuditUser());
        _context.AddAuthorization().SetAuthorized("admin");
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("/admin/agencies");
        var page = _context.Render<Agencies>();

        Button(page, "✏ Edit").Click();
        page.Find("#agencies-name").Change("Central Police Department");
        Button(page, "Save").Click();
        AssertAsked(page, "/admin/agencies");
        Assert.Equal("Central Police Department", page.Find("#agencies-name").GetAttribute("value"));
        Button(page, "Cancel").Click();
        AssertNotAsked(page);
        Button(page, "✏ Edit").Click();
        page.Find("#agencies-name").Change("Central Police Department");

        void Delete()
        {
            Button(page, "🗑").Click();
            Button(page, "Confirm").Click();
        }

        Delete();
        AssertAsked(page, "/admin/agencies");

        _server.Confirmed = true;
        Button(page, "Save").Click();
        Delete();
        Assert.Equal(["UpdateAsync", "DeleteAsync"], _server.Made);
        AssertNotAsked(page);
    }

    [Fact]
    public void A_setting_that_decides_sign_in_waits_for_the_password_with_its_editor_open()
    {
        _context.Services.AddSingleton<IAgencyConfigurationService>(new Settings(_server));
        _context.Services.AddSingleton<IAgencyClock>(new Fakes.FakeClock());
        _context.Services.AddSingleton<IAgencyStateService>(new Fakes.TexasAgency());
        _context.Services.AddSingleton<ISender>(new Fakes.NoLogoSender());
        _context.Services.AddSingleton<ICurrentUserContext>(new AuditUser());
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("/admin/configurations");
        var page = _context.Render<Configurations>();
        var field = $"#setting-{ConfigurationKeys.PrivilegedReauthenticationMinutes}";

        Button(page, "Edit").Click();
        page.Find(field).Input("5");
        Button(page, "Save").Click();
        AssertAsked(page, "/admin/configurations");
        Button(page, "Cancel").Click();
        AssertNotAsked(page);

        Button(page, "Edit").Click();
        page.Find(field).Input("5");
        Button(page, "Save").Click();
        AssertAsked(page, "/admin/configurations");
        Assert.Equal("5", page.Find(field).GetAttribute("value"));

        _server.Confirmed = true;
        Button(page, "Save").Click();
        Assert.Equal(["5"], _server.Made);
        AssertNotAsked(page);
        Assert.Empty(page.FindAll(field));
    }

    [Fact]
    public async Task Another_failure_is_left_to_the_page()
    {
        var shown = _context.Render<PasswordNeeded>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            shown.InvokeAsync(() => shown.Instance.RunAsync(() => throw new InvalidOperationException("Something else."))));
        AssertNotAsked(shown);
    }

    private T Service<T>() where T : class
    {
        var service = DispatchProxy.Create<T, AskingService>();
        ((AskingService)(object)service).Server = _server;
        return service;
    }

    /// <summary>A service of the Super pages: its reads answer, its changes ask <see cref="Asking"/>.</summary>
    public class AskingService : DispatchProxy
    {
        public Asking Server { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IJurisdictionManagementService.GetAllAsync) when targetMethod.DeclaringType == typeof(IJurisdictionManagementService):
                    return Task.FromResult(new List<Jurisdiction>());
                case nameof(IJurisdictionManagementService.GetByIdAsync):
                    return Task.FromResult<Jurisdiction?>(Jurisdiction.Create("Travis County", "TX", "TRV"));
                case nameof(IAgencyManagementService.GetByJurisdictionAsync) when targetMethod.DeclaringType == typeof(IAgencyManagementService):
                    return Task.FromResult(new List<Agency> { Agency.Create(Region, "Central Police", "CEN") });
                case nameof(IUserManagementService.GetByJurisdictionAsync):
                    return Task.FromResult(new List<UserDto>
                    {
                        new("lee", "lee.marsh@region.example", "Lee", "Marsh", "Lee Marsh", true, Region, Guid.Empty, [RoleNames.Admin], []),
                    });
            }

            try
            {
                Server.Change(targetMethod.Name);
            }
            catch (ReauthenticationRequiredException ex)
            {
                return Faulted(targetMethod.ReturnType, ex);
            }
            return targetMethod.Name switch
            {
                nameof(IJurisdictionManagementService.CreateAsync) => Task.FromResult(Jurisdiction.Create("Travis County", "TX", "TRV")),
                nameof(IAgencyManagementService.UpdateAsync) or nameof(IAgencyManagementService.DeleteAsync)
                    when targetMethod.DeclaringType == typeof(IAgencyManagementService) => Task.FromResult<(bool, string?)>((true, null)),
                nameof(IUserManagementService.UpdateAsync) => Task.FromResult(IdentityResult.Success),
                _ => throw new NotSupportedException($"{targetMethod.Name} is not used by these tests."),
            };
        }

        /// <summary>The refusal as the real services give it: in the task, not from the call.</summary>
        private static object Faulted(Type task, Exception ex) =>
            typeof(Task).GetMethods().Single(m => m is { Name: nameof(Task.FromException), IsGenericMethod: true })
                .MakeGenericMethod(task.GetGenericArguments()[0]).Invoke(null, [ex])!;
    }

    private sealed class Settings(Asking server) : IAgencyConfigurationService
    {
        public Task<AgencySettingsView> GetSettingsAsync()
        {
            var d = SettingsCatalog.Get(ConfigurationKeys.PrivilegedReauthenticationMinutes);
            var minutes = new AgencySettingDto(d.Key, d.Title, d.Description, d.Kind, null, null, null, d.AllowedValues, null, d.Required,
                CanChange: true, "15", d.UnsetMeans, null, "15", SettingStatus.Default, null, null, SettingSource.Default, false, null, "15",
                SettingSource.Default, RegionLock.None, false);
            return Task.FromResult(new AgencySettingsView("TX", [new AgencySettingAreaDto(SettingAreas.SignInAndSessions, [minutes])], []));
        }

        public async Task SetAsync(string key, string value, bool confirmRestrictedAccess = false)
        {
            await Task.CompletedTask;
            server.Change(value);
        }

        public Task ResetAsync(string key, bool confirmRestrictedAccess = false) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync() => throw new NotSupportedException();
        public Task<AgencyConfigurationDto?> GetAsync(string key) => throw new NotSupportedException();
        public Task DeleteAsync(string key) => throw new NotSupportedException();
        public Task<AgencyConfigurationDocument> ExportAsync() => throw new NotSupportedException();
        public Task<ConfigurationImportPreview> PreviewImportAsync(AgencyConfigurationDocument document, bool changeStateAndTimeZone) => throw new NotSupportedException();
        public Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone) => throw new NotSupportedException();
    }
}
