using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Authorization;

/// <summary>
/// Makes every <see cref="Permissions"/> name an authorization policy, so pages use
/// <c>[Authorize(Policy = Permissions.X)]</c> and markup <c>&lt;AuthorizeView Policy="@Permissions.X"&gt;</c>
/// instead of role lists (roadmap 1.3). A name of several permissions joined with <see cref="AnySeparator"/>
/// (see <see cref="AnyOf"/>) is met by any one of them, for a page or menu section that serves several.
/// Other policy names fall through to the default provider.
/// </summary>
public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : IAuthorizationPolicyProvider
{
    /// <summary>A string, so a page attribute can build a constant policy name from it.</summary>
    public const string AnySeparator = "|";

    /// <summary>A policy name met by any of <paramref name="permissions"/>.</summary>
    public static string AnyOf(params string[] permissions) => string.Join(AnySeparator, permissions);

    private static readonly HashSet<string> Known = new(Permissions.All, StringComparer.Ordinal);

    private readonly DefaultAuthorizationPolicyProvider _fallback = new(options);

    // Only names made entirely of known permissions are cached, so the cache is bounded by the policy
    // names the code uses. Every AuthorizeView render asks for its policy.
    private readonly ConcurrentDictionary<string, Task<AuthorizationPolicy?>> _built = new(StringComparer.Ordinal);

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (_built.TryGetValue(policyName, out var cached))
            return cached;

        // An empty part ("incident.read|") is a mistake, not a permission: it falls through and fails as unknown.
        var permissions = policyName.Split(AnySeparator, StringSplitOptions.TrimEntries);
        if (!permissions.All(Known.Contains))
            return _fallback.GetPolicyAsync(policyName);

        var policy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(context => permissions.Any(context.User.HasPermission))
            .Build();
        return _built.GetOrAdd(policyName, Task.FromResult<AuthorizationPolicy?>(policy));
    }

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _fallback.GetDefaultPolicyAsync();

    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _fallback.GetFallbackPolicyAsync();
}
