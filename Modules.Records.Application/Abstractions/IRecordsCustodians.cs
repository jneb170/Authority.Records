namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The custodians of records of an agency (roadmap 1.20; 3.3 D18, B2): the active accounts of the agency in the role
/// <see cref="RoleNames.CustodianOfRecords"/>, the one role that can open a sealed record. Read from the identity store each time, because who confirms a
/// court order follows from who is a custodian now, not from who could be.
/// </summary>
public interface IRecordsCustodians
{
    /// <summary>How many the agency has. An account of another jurisdiction cannot work in the agency and is not counted.</summary>
    Task<int> CountAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>Who they are, by account: a seal ends the locks that anybody else holds on the record (3.3 B15 d).</summary>
    Task<IReadOnlyCollection<Guid>> IdsAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken = default);
}
