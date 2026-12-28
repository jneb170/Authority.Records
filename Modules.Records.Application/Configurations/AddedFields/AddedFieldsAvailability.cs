using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Configurations.AddedFields;

/// <summary>
/// The server gate that keeps added fields to the demo until a public copy of a report can hold their answers (roadmap 4.11, D17):
/// every request of theirs asks it, whatever a menu offers. The setting it reads is written by the application alone, and PR 5
/// takes both away.
/// </summary>
public static class AddedFieldsAvailability
{
    /// <summary>The value of <see cref="ConfigurationKeys.AddedFieldsEnabled"/> that switches them on.</summary>
    public const string On = "On";

    public const string Off = "Off";

    /// <summary>The refusal's code. The HTTP API answers it as a 404: the page does not exist for the agency yet.</summary>
    public const string UnavailableCode = "added-fields.unavailable";

    internal static async Task EnsureAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        if ((await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.AddedFieldsEnabled) != On)
            throw new DomainException(UnavailableCode, "Adding fields of your own is not available for this agency yet.");
    }
}
