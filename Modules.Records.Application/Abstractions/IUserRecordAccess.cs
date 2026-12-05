namespace Modules.Records.Application.Abstractions;

/// <summary>
/// What another user may see of an agency's records, as their roles, the agency's modules and their units give it now
/// (roadmap 1.3, PR 4c): for a decision about that user rather than the one signed in, such as whether the holder of a
/// record's lock may still see it once a restriction is applied. Implemented in infrastructure over Identity.
/// </summary>
public interface IUserRecordAccess
{
    /// <summary>
    /// <paramref name="userId"/>'s access to <paramref name="agencyId"/>'s records; none (every check refused) for a user
    /// who is inactive, unknown or not of the agency. The restriction tables are not attached: the caller attaches its
    /// own context's with <see cref="RecordAccess.WithRestrictionSources"/>.
    /// </summary>
    Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default);
}
