using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One keyboard shortcut a user set for themselves in place of the agency's (roadmap 5.3). One row per user, agency and
/// action; no row means the agency's shortcut applies, so a reset deletes the row. It is a preference, not a record: it
/// changes which key does what for that user only.
/// </summary>
public sealed class UserHotkeyOverride : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency the user was working in: an override is read in that agency only, as the agency's shortcuts are its own.</summary>
    public Guid AgencyId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>One of <c>new</c>, <c>modify</c>, <c>save</c>, <c>release</c> (<see cref="HotkeyActions"/>).</summary>
    public string Action { get; private set; } = string.Empty;

    /// <summary>The key combination as the browser names it, normalised: <c>Alt+N</c>, <c>Ctrl+Shift+S</c>, <c>F2</c>.</summary>
    public string Binding { get; private set; } = string.Empty;

    public DateTime UpdatedAtUtc { get; private set; }

    private UserHotkeyOverride() { } // EF

    public UserHotkeyOverride(Guid jurisdictionId, Guid agencyId, Guid userId, string action, string binding, DateTime nowUtc)
    {
        if (!HotkeyActions.All.Contains(action))
            throw new ArgumentException($"Unknown shortcut action: {action}.", nameof(action));
        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId       = agencyId;
        UserId         = userId;
        Action         = action;
        Binding        = binding;
        UpdatedAtUtc   = nowUtc;
    }

    public void Rebind(string binding, DateTime nowUtc)
    {
        Binding = binding;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>The four actions that have a shortcut, as the pages and the React app name them.</summary>
public static class HotkeyActions
{
    public const string New = "new";
    public const string Modify = "modify";
    public const string Save = "save";
    public const string Release = "release";

    public static readonly IReadOnlyList<string> All = [New, Modify, Save, Release];
}
