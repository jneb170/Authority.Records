using FluentValidation;

namespace Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;

public sealed class GetNicknamesQueryValidator : AbstractValidator<GetNicknamesQuery>
{
    public GetNicknamesQueryValidator()
    {
        RuleFor(x => x.Search).MaximumLength(50);
        RuleFor(x => x.Skip).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Take).InclusiveBetween(1, GetNicknamesQuery.MaxPageSize);
    }
}
