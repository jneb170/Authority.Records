namespace Modules.Records.Application.Abstractions;

/// <summary>Reads an agency's display name, which lives with the agencies in the identity store.</summary>
public interface IAgencyNameLookup
{
    /// <summary>The agency's name, or null when there is no such agency.</summary>
    Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default);
}
