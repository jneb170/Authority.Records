namespace Modules.Records.Domain.Abstractions;

/// <summary>
/// An aggregate kept per agency (its settings, picklists and roles) without the agency query filter of
/// <see cref="IAgencyOwned"/>, whose audit rows belong to that agency's trail rather than the acting user's (roadmap 1.26):
/// so an agency set up by a jurisdiction admin, who has no agency of their own, has its own history from the first row.
/// </summary>
public interface IAgencyAudited
{
    Guid AgencyId { get; }
}
