using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAddress;

public sealed class SaveNameAddressCommandValidator : NameProfileCommandValidator<SaveNameAddressCommand>
{
    public SaveNameAddressCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.LocationId).NotEmpty().WithMessage("Location is required.");

        RuleFor(x => x.FromDate).Must(d => NotFuture(d, agencyClock)).WithMessage("The start date cannot be in the future.")
            .When(x => x.ItemId is null);
        RuleFor(x => x.ToDate).Must(d => NotFuture(d, agencyClock)).WithMessage("The end date cannot be in the future.")
            .When(x => x.ItemId is null);
        RuleFor(x => x.ToDate)
            .GreaterThanOrEqualTo(x => x.FromDate).WithMessage("The end date cannot be before the start date.")
            .When(x => x.FromDate.HasValue && x.ToDate.HasValue);
        RuleFor(x => x.NotDuplicateReason)
            .MaximumLength(CreateNameCommand.MaxNotDuplicateReasonLength)
            .WithMessage($"The reason must not exceed {CreateNameCommand.MaxNotDuplicateReasonLength} characters.")
            .When(x => x.NotDuplicateReason != null);
        RuleFor(x => x.ReviewedMatchNameIds)
            .Must(ids => ids!.Count <= 100).WithMessage("Too many reviewed matches.")
            .When(x => x.ReviewedMatchNameIds != null);
    }
}
