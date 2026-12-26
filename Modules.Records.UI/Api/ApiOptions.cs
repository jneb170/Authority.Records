namespace Modules.Records.UI.Api;

/// <summary>
/// Host settings for the HTTP API, bound from the <c>Api</c> configuration section (environment variables
/// <c>Api__OpenApiAnonymous</c>). These describe the server, not an agency's practice, so they are configuration rather
/// than agency settings.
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
}
