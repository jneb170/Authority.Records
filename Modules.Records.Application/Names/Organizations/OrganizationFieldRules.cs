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

    /// <summary>Not after today in the agency's time zone.</summary>
    public static IRuleBuilderOptions<T, DateOnly?> NotAfterAgencyToday<T>(this IRuleBuilder<T, DateOnly?> rule, IAgencyWallClock agencyClock) =>
        rule.Must(date => date is not { } d || d <= DateOnly.FromDateTime(agencyClock.Now))
            .WithMessage("An organization cannot have closed on a date that has not come yet.");
}
