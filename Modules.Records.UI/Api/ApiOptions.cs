namespace Modules.Records.UI.Api;

/// <summary>
/// Host settings for the HTTP API, bound from the <c>Api</c> configuration section (environment variables
/// <c>Api__OpenApiAnonymous</c>, <c>Api__SignIn__PermitLimit</c>, <c>Api__SignIn__WindowSeconds</c>). These describe
/// the server, not an agency's practice, so they are configuration rather than agency settings.
/// </summary>
public sealed class ApiOptions
{
    public const string SectionName = "Api";

    /// <summary>
    /// When true, the OpenAPI document is served to anyone. Off by default, so on the public demo and any agency's
    /// server only a signed-in user (with a second factor where required) can read it. The committed Development
    /// defaults turn it on for local tooling such as type generation.
    /// </summary>
    public bool OpenApiAnonymous { get; set; }

    public SignInRateLimitOptions SignIn { get; set; } = new();
}

/// <summary>
/// Sign-in attempts through the API from one client address (password and second-factor steps together). Account
/// lockout (CJIS AC-7) still applies per account; this limit slows guessing across many accounts from one place.
/// </summary>
public sealed class SignInRateLimitOptions
{
    /// <summary>Attempts allowed per window. The default allows a typo or two and an MFA code per minute, with room to spare.</summary>
    public int PermitLimit { get; set; } = 10;

    public int WindowSeconds { get; set; } = 60;
}
