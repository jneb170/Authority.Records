using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations;

/// <summary>The rules an organization's type and closed date share wherever a request carries them (roadmap 1.13).</summary>
public static class OrganizationFieldRules
{
    /// <summary>Empty, or one of <see cref="OrganizationTypes"/> (in any letter case).</summary>
    public static IRuleBuilderOptions<T, string?> OrganizationType<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(code => string.IsNullOrWhiteSpace(code) || OrganizationTypes.Find(code) is not null)
            .WithMessage($"The type must be one of: {string.Join(", ", OrganizationTypes.All)}.");

    /// <summary>
    /// An organization's identifier searched for (D8): at most the identifier column's length, at least four letters or
    /// digits (it is matched whole), and never written as a Social Security Number (A5), which the identifier list refuses too.
    /// </summary>
    public static IRuleBuilderOptions<T, string?> OrganizationIdentifierValue<T>(this IRuleBuilder<T, string?> rule) =>
        rule.MaximumLength(Queries.SearchNames.OrganizationIdentifierSearch.MaxLength)
            .WithMessage($"The identifier must not exceed {Queries.SearchNames.OrganizationIdentifierSearch.MaxLength} characters.")
            .Must(v => string.IsNullOrWhiteSpace(v)
                || Domain.Matching.MatchNormalizer.Identifier(v).Length >= Queries.SearchNames.OrganizationIdentifierSearch.MinimumLength)
            .WithMessage($"Enter at least {Queries.SearchNames.OrganizationIdentifierSearch.MinimumLength} letters or digits of the "
                + "number: it is matched whole.")
            .Must(v => !Queries.SearchNames.OrganizationIdentifierSearch.LooksLikeSocialSecurityNumber(v))
            .WithMessage(Queries.SearchNames.OrganizationIdentifierSearch.SocialSecurityNumberMessage);

    /// <summary>Not after today in the agency's time zone.</summary>
    public static IRuleBuilderOptions<T, DateOnly?> NotAfterAgencyToday<T>(this IRuleBuilder<T, DateOnly?> rule, IAgencyWallClock agencyClock) =>
        rule.Must(date => date is not { } d || d <= DateOnly.FromDateTime(agencyClock.Now))
            .WithMessage("An organization cannot have closed on a date that has not come yet.");
}
