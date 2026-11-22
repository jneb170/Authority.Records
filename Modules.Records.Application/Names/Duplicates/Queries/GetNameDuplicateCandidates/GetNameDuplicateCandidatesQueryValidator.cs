using FluentValidation;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;

public sealed class GetNameDuplicateCandidatesQueryValidator : AbstractValidator<GetNameDuplicateCandidatesQuery>
{
    public GetNameDuplicateCandidatesQueryValidator()
    {
        RuleFor(x => x.Status)
            .Must(NameDuplicateStatuses.IsSupported)
            .WithMessage("Status must be Open, Dismissed or Closed.");
        RuleFor(x => x.Skip).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Take).InclusiveBetween(1, GetNameDuplicateCandidatesQuery.MaxPageSize);
    }
}
