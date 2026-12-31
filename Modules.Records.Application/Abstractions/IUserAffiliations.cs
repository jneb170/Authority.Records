using System.Text.Json.Serialization;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Whether a person is the agency's own (CJIS IA-4(4); roadmap 1.3R, R27). It identifies them; it gives and takes no access. Null
/// wherever it is read means that nobody has said yet. Kept and sent by name: the numbers, no contract, are only such that both names in
/// one value ("Agency, NonAgency", which the JSON reader adds up) are neither, and refused.
/// </summary>
[JsonConverter(typeof(UserAffiliationJsonConverter))]
public enum UserAffiliation
{
    /// <summary>Agency personnel.</summary>
    Agency = 1,

    /// <summary>Not agency personnel: a contractor, a vendor's technician, another agency's officer.</summary>
    NonAgency = 2,
}

/// <summary>A marker by its name only: its numbers are not a contract.</summary>
public sealed class UserAffiliationJsonConverter() : JsonStringEnumConverter<UserAffiliation>(namingPolicy: null, allowIntegerValues: false);

/// <summary>
/// The agency or non-agency marker of a person in an agency (roadmap 1.3R PR 5c, R27), kept in the accounts database: it belongs to
/// the account, so there is one before any unit assignment, and the demo's reset of the records keeps it. Who may set it is
/// <c>SetUserAffiliationCommand</c>'s to decide.
/// </summary>
public interface IUserAffiliations
{
    /// <summary>The person's marker in the agency; null when none is set.</summary>
    Task<UserAffiliation?> GetAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Every marker of the agency, by person: whoever is not in it has none.</summary>
    Task<IReadOnlyDictionary<Guid, UserAffiliation>> GetAllAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>Sets the person's marker in the agency, or takes it away when null. Setting what is set changes nothing.</summary>
    Task SetAsync(Guid agencyId, Guid userId, UserAffiliation? affiliation, CancellationToken cancellationToken = default);
}
