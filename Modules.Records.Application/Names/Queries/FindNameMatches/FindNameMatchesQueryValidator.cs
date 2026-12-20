using FluentValidation;
using Modules.Records.Application.Names.Organizations;
using Modules.Records.Application.Names.Validators;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Queries.FindNameMatches;

public sealed class FindNameMatchesQueryValidator : AbstractValidator<FindNameMatchesQuery>
{
    public FindNameMatchesQueryValidator()
    {
        RuleFor(x => x.NameType)
            .Must(t => t is NameTypes.Person or NameTypes.Business)
            .WithMessage("Name type must be Person or Business.");
        RuleFor(x => x.LastOrBusinessName)
            .NotEmpty().WithMessage("Last or business name is required.")
            .MaximumLength(250);
        RuleFor(x => x.FirstName).MaximumLength(100);
        RuleFor(x => x.DriversLicenseNumber).MaximumLength(50);
        RuleFor(x => x.FbiNumber).MaximumLength(20);
        RuleFor(x => x.Phone).MaximumLength(25);
        RuleFor(x => x.SocialSecurityNumber).ValidSocialSecurityNumber();
        RuleFor(x => x.MaxResults).InclusiveBetween(1, FindNameMatchesQuery.MaxAllowedResults);
        this.AddOrganizationIdentifierRules(x => x.Identifiers, x => x.NameType);
    }
}
