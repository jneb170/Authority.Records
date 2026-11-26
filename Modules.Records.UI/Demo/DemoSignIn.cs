namespace Modules.Records.UI.Demo;

/// <summary>Whether the public demo sign-in is offered: the sign-in page's demo button, its handler, and <c>GET /api/v1/auth/options</c>.</summary>
public static class DemoSignIn
{
    /// <summary><c>Demo:Enabled</c>, on unless set off (the same default as the demo seeder in <c>Program.cs</c>).</summary>
    public static bool IsOffered(IConfiguration configuration) => configuration.GetValue("Demo:Enabled", true);
}
