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

    /// <summary>
    /// The identifiers an organization's create or search before create carries (D8, D9): at most
    /// <see cref="OrganizationIdentifierInput.MaxCount"/>, each with a type and a number of at most the identifier column's
    /// length, never written as a Social Security number (A5), and an issuer of at most 50 characters; none for a person.
    /// </summary>
    public static void AddOrganizationIdentifierRules<T>(
        this AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, IReadOnlyList<OrganizationIdentifierInput>?>> identifiers,
        Func<T, string?> nameType)
    {
        var read = identifiers.Compile();
        validator.RuleFor(identifiers)
            .Must(list => list is null || list.Count <= OrganizationIdentifierInput.MaxCount)
            .WithMessage($"Send at most {OrganizationIdentifierInput.MaxCount} identifiers.");
        validator.RuleFor(identifiers)
            .Must(list => list is null || list.Count == 0)
            .WithMessage("Only an organization is sent with identifiers here. A person's are added to the name once it is created.")
            .When(x => nameType(x) == NameTypes.Person);
        // RuleForEach reads a sequence: the same property, seen as one (FluentValidation keeps its name through the cast).
        var each = System.Linq.Expressions.Expression.Lambda<Func<T, IEnumerable<OrganizationIdentifierInput>>>(
            System.Linq.Expressions.Expression.Convert(identifiers.Body, typeof(IEnumerable<OrganizationIdentifierInput>)),
            identifiers.Parameters);
        validator.RuleForEach(each).NotNull().WithMessage("Each identifier needs a type and a number.").ChildRules(item =>
        {
            item.RuleFor(i => i.IdentifierTypeId)
                .Must(id => id is { } type && type != Guid.Empty).WithMessage("Identifier type is required.");
            item.RuleFor(i => i.Value)
                .NotEmpty().WithMessage("Identifier number is required.")
                .MaximumLength(Queries.SearchNames.OrganizationIdentifierSearch.MaxLength)
                    .WithMessage($"Identifier number must not exceed {Queries.SearchNames.OrganizationIdentifierSearch.MaxLength} characters.")
                .Must(v => !Queries.SearchNames.OrganizationIdentifierSearch.LooksLikeSocialSecurityNumber(v))
                    .WithMessage("A number written as a Social Security Number is never an organization's identifier.");
            item.RuleFor(i => i.IssuingAuthority)
                .MaximumLength(50).WithMessage("Issuing authority must not exceed 50 characters.");
        }).When(x => read(x) is { Count: <= OrganizationIdentifierInput.MaxCount });
    }

    /// <summary>Not after today in the agency's time zone.</summary>
    public static IRuleBuilderOptions<T, DateOnly?> NotAfterAgencyToday<T>(this IRuleBuilder<T, DateOnly?> rule, IAgencyWallClock agencyClock) =>
        rule.Must(date => date is not { } d || d <= DateOnly.FromDateTime(agencyClock.Now))
            .WithMessage("An organization cannot have closed on a date that has not come yet.");
}
