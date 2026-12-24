using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// What an agency says of somebody who works in it (roadmap 1.3R PR 5c, R27), one row per person and agency: whether they are the
/// agency's own personnel (CJIS IA-4(4)). No row means that nobody has said.
/// </summary>
public sealed class UserAgencyAttributes
{
    public string UserId { get; private set; } = string.Empty;
    public Guid AgencyId { get; private set; }
    public UserAffiliation Affiliation { get; private set; }

    private UserAgencyAttributes() { }

    public static UserAgencyAttributes Create(string userId, Guid agencyId, UserAffiliation affiliation)
        => new() { UserId = userId, AgencyId = agencyId, Affiliation = affiliation };

    public void SetAffiliation(UserAffiliation affiliation) => Affiliation = affiliation;
}
