namespace Modules.Records.Domain.Common;

/// <summary>
/// The <see cref="PicklistTypes.AliasType"/> default values the code names. An agency may relabel them; the value stays.
/// </summary>
public static class AliasTypes
{
    /// <summary>"Maiden or Prior Name": also the type an organization's earlier name is kept under when it is renamed
    /// (roadmap 1.13, D6).</summary>
    public const string PriorName = "PriorName";

    /// <summary>An organization's legal name, when it trades under another (roadmap 1.13, D6).</summary>
    public const string LegalName = "LegalName";

    /// <summary>A name an organization trades under: "doing business as" (roadmap 1.13, D6).</summary>
    public const string TradeName = "TradeName";
}
