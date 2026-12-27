namespace Modules.Records.UI.Api;

/// <summary>
/// Who built the public demo, from the server's <c>About</c> settings, as the Razor sign-in page shows it. At least one is not null;
/// each link is an absolute http or https address.
/// </summary>
public sealed record DemoBuiltByResponse(string? AuthorName, string? LinkedInUrl, string? WebsiteUrl);
