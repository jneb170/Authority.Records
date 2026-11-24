namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Tells which users are public-demo accounts: the shared demo account and the per-visitor
/// accounts created by "Explore the live demo" (the <c>ar:demo-visitor</c> claim). Implemented in
/// infrastructure over Identity, so the application layer stays free of it.
/// </summary>
/// <remarks>
/// The all-visitors create cap counts only records these accounts created, so an Admin's test-data
/// run, the demo seeder or a real user's records don't use up the visitors' allowance (#131).
/// </remarks>
public interface IDemoAccountDirectory
{
    /// <summary>The members of <paramref name="userIds"/> that are demo accounts.</summary>
    Task<IReadOnlySet<Guid>> FindDemoAccountsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
}
