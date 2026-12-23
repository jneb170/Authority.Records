using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Custody;

/// <summary>
/// What the audit log keeps of a refused save of a custody record (post-MVP item 5, D16). A refusal names its field to the screen, and only
/// a foreign national has a country or a consulate to tell, so a trail that named those would say what the person is: they are all kept
/// under one name, as <see cref="ArrestCustodyFields.ChangeLabel"/> keeps those of a save that went through.
/// </summary>
internal static class CustodyRefusals
{
    public const string ConsularCode = ArrestCustody.CodePrefix + "nationality-and-consulate";
    public const string ConsularProperty = "NationalityAndConsulate";

    private static readonly IReadOnlySet<string> Codes = new HashSet<string>(StringComparer.Ordinal)
    {
        ArrestCustody.CodePrefix + ArrestCustodyFields.ForeignNational, ArrestCustody.CodePrefix + ArrestCustodyFields.Country,
        ArrestCustody.CodePrefix + ArrestCustodyFields.ConsularRightsAt, ArrestCustody.CodePrefix + ArrestCustodyFields.ConsulateToldAt,
    };

    private static readonly IReadOnlySet<string> Properties = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(SaveArrestCustodyCommand.ConsularRightsAt), nameof(SaveArrestCustodyCommand.ConsulateToldAt),
    };

    /// <summary>The code or property name of a refusal as the audit log keeps it: itself, unless it names a part asked of a foreign national.</summary>
    public static string? Kept(string? name) => name is null ? null : Codes.Contains(name) ? ConsularCode : Properties.Contains(name) ? ConsularProperty : name;
}
