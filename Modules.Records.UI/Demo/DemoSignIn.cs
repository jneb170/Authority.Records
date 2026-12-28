using Modules.Records.UI.Api;
using Modules.Records.UI.Pages.Account;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Demo;

/// <summary>Whether the public demo sign-in is offered: the sign-in page's demo button, its handler, and <c>GET /api/v1/auth/options</c>.</summary>
public static class DemoSignIn
{
    /// <summary><c>Demo:Enabled</c>, on unless set off (the same default as the demo seeder in <c>Program.cs</c>).</summary>
    public static bool IsOffered(IConfiguration configuration) => configuration.GetValue("Demo:Enabled", true);

    /// <summary>
    /// The notice this server shows before every sign-in with an account (roadmap 1.5 PR 4, CJIS AC-8), with the line about the public demo where
    /// it is offered. One text for the Razor page, the API and, through it, the React screen.
    /// </summary>
    public static LogonNotice Notice(SignInSecurityOptions security, IConfiguration configuration) =>
        LogonNotice.Compose(security.LogonNotice, IsOffered(configuration));

    /// <summary>
    /// Who the demo's own pages say built it, from the <c>About</c> settings: null where the demo is not offered, the project
    /// panel is hidden or nobody is configured.
    /// </summary>
    public static DemoBuiltByResponse? BuiltBy(IConfiguration configuration) =>
        IsOffered(configuration) && LoginModel.AboutPanel.FromConfiguration(configuration) is { Enabled: true, NamesAnyone: true } about
            ? new DemoBuiltByResponse(about.AuthorName, about.LinkedInUrl, about.WebsiteUrl)
            : null;
}
