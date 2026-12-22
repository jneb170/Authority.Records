using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Common;

/// <summary>
/// The demo account that visitors share past the hourly number of accounts of their own (roadmap 3.11, D27). Whatever it
/// kept for itself would change under every visitor using it, so it keeps nothing.
/// </summary>
public static class SharedDemoAccount
{
    public const string OwnSettingsCode = "own-settings.shared-demo-account";

    /// <summary>Refuses a change of the account's own settings or shortcuts when it is the shared one.</summary>
    public static void RefuseOwnSettings(ICurrentUserContext currentUser)
    {
        if (currentUser.IsSharedDemoAccount)
            throw new DomainException(OwnSettingsCode, "This demo account is shared by several visitors, so it keeps no settings of its own.");
    }
}
