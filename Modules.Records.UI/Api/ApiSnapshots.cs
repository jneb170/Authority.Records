using Modules.Records.Application.DTOs;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Api;

/// <summary>
/// The name snapshot a record keeps (an arrest's or a citation's arrestee as they were), as the API answers it: its
/// SSN masked as the pages show it (<c>***-**-1234</c>, spec decision 9), and a mask sent back turned into the stored
/// number again.
/// </summary>
internal static class ApiSnapshots
{
    public const string MaskedSsnPrefix = "***-**-";

    public static ArrestDto Mask(ArrestDto arrest) => arrest with { AtTimeOfName = Mask(arrest.AtTimeOfName) };

    public static CitationDto Mask(CitationDto citation) => citation with { AtTimeOfName = Mask(citation.AtTimeOfName) };

    public static NameSnapshotDto? Mask(NameSnapshotDto? snapshot) => snapshot is null
        ? null
        : snapshot with
        {
            SocialSecurityNumber = string.IsNullOrWhiteSpace(snapshot.SocialSecurityNumber) ? null : SsnMask.Mask(snapshot.SocialSecurityNumber),
        };

    /// <summary>Whether a client sent a masked number back rather than a number.</summary>
    public static bool IsMasked(string? sent) => sent?.StartsWith(MaskedSsnPrefix, StringComparison.Ordinal) == true;

    /// <summary>The stored number when <paramref name="sent"/> is its mask; null when the mask stands for no stored number.</summary>
    public static string? Unmask(string? sent, string? stored) =>
        !string.IsNullOrWhiteSpace(stored) && SsnMask.Mask(stored) == sent ? stored : null;
}
