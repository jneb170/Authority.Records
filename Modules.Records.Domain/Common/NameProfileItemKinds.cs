namespace Modules.Records.Domain.Common;

/// <summary>
/// The kinds of repeating detail a master name record holds besides its own fields (LEITSC
/// section 2, "Master Name Index"). Each kind is its own table of rows that belong to one name.
/// Names the kind in events, commands and the audit log.
/// </summary>
public static class NameProfileItemKinds
{
    public const string Alias = "Alias";
    public const string AdditionalDateOfBirth = "AdditionalDateOfBirth";
    public const string Identifier = "Identifier";
    public const string ScarMarkTattoo = "ScarMarkTattoo";
    public const string Address = "Address";
    public const string Email = "Email";
    public const string Employer = "Employer";

    /// <summary>A person or organization who plays a part for an organization (roadmap 1.13, D11).</summary>
    public const string OrganizationContact = "OrganizationContact";

    public static readonly IReadOnlyList<string> All =
    [
        Alias, AdditionalDateOfBirth, Identifier, ScarMarkTattoo, Address, Email, Employer, OrganizationContact
    ];

    public static bool IsSupported(string? kind) => kind is not null && All.Contains(kind);

    /// <summary>Lower-case words for messages: "alias", "additional date of birth".</summary>
    public static string Describe(string kind) => kind switch
    {
        Alias => "alias",
        AdditionalDateOfBirth => "additional date of birth",
        Identifier => "identifier",
        ScarMarkTattoo => "scar, mark or tattoo",
        Address => "address",
        Email => "email address",
        Employer => "employer",
        OrganizationContact => "contact",
        _ => kind
    };

    /// <summary>Kinds that only make sense for a person, not a business.</summary>
    public static bool IsPersonOnly(string kind) =>
        kind is AdditionalDateOfBirth or ScarMarkTattoo or Employer;

    /// <summary>Kinds that only make sense for an organization, not a person (roadmap 1.13, D11).</summary>
    public static bool IsOrganizationOnly(string kind) => kind is OrganizationContact;
}
