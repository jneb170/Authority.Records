using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Fallback <see cref="IDemoAccountDirectory"/> for hosts without Identity. It treats every user
/// as a demo account, so the all-visitors create cap counts every record, as it did before #131:
/// without a way to tell visitors apart, the cap errs on the side of protecting the demo.
/// </summary>
internal sealed class AllUsersAreDemoAccounts : IDemoAccountDirectory
{
    public Task<IReadOnlySet<Guid>> FindDemoAccountsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlySet<Guid>>(userIds.ToHashSet());
}
