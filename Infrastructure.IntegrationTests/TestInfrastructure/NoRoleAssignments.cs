using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// The dated role assignments of a harness that has no accounts database (roadmap 1.3R PR 5b), beside
/// <see cref="NoAccountsRoleStore"/>: there are none, and nothing here gives one. A test may say which role keys some name
/// (<see cref="Named"/>), as those the demo's reset leaves do.
/// </summary>
public sealed class NoRoleAssignments : IRoleAssignments
{
    public HashSet<string> Named { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<RoleAssignmentDetails>> OfUserAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RoleAssignmentDetails>>([]);

    public Task<RoleAssignmentDetails?> FindAsync(Guid agencyId, Guid assignmentId, CancellationToken cancellationToken = default) =>
        Task.FromResult<RoleAssignmentDetails?>(null);

    public Task<IReadOnlyList<RoleHolding>> HoldersAsync(Guid agencyId, string role, DateOnly on, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RoleHolding>>([]);

    public Task<IReadOnlySet<string>> KeysNamedAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlySet<string>>(Named);

    public Task CheckDaysAsync(NewRoleAssignment assignment, DateOnly today, CancellationToken cancellationToken = default) => throw None();

    public Task<RoleAssignmentDetails> GiveAsync(
        NewRoleAssignment assignment, RoleAssignmentChange change, CancellationToken cancellationToken = default) => throw None();

    public Task<RoleAssignmentDetails> EndAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, DateOnly endsOn, RoleAssignmentChange change,
        CancellationToken cancellationToken = default) => throw None();

    public Task<RoleAssignmentDetails> RevokeAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, RoleAssignmentChange change,
        CancellationToken cancellationToken = default) => throw None();

    public Task<RoleAssignmentDetails> CancelAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, RoleAssignmentChange change,
        CancellationToken cancellationToken = default) => throw None();

    private static InvalidOperationException None() => new("This harness has no accounts database to give roles in.");
}
