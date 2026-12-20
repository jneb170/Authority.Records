using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAlias;

public sealed class SaveNameAliasCommandValidator : NameProfileCommandValidator<SaveNameAliasCommand>
{
    public SaveNameAliasCommandValidator(IAgencyWallClock agencyClock)
    {
        // The dates a name was used (roadmap 1.13, D6): calendar dates, neither after the agency's today, the end not before
        // the start. The domain refuses the same against the UTC date; here the agency's own today decides.
        RuleFor(x => x.Dates!.FromDate)
            .Must(d => d is not { } from || from.Date <= agencyClock.Now.Date)
            .WithMessage("The date the name was first used cannot be in the future.")
            .OverridePropertyName("FromDate")
            .When(x => x.Dates is not null);
        RuleFor(x => x.Dates!.ToDate)
            .Must(d => d is not { } to || to.Date <= agencyClock.Now.Date)
            .WithMessage("The date the name was last used cannot be in the future.")
            .Must((x, to) => to is not { } end || x.Dates!.FromDate is not { } start || end.Date >= start.Date)
            .WithMessage("The date the name was last used cannot be before the date it was first used.")
            .OverridePropertyName("ToDate")
            .When(x => x.Dates is not null);
        RuleFor(x => x.LastOrBusinessName)
            .NotEmpty().WithMessage("Alias last name (or business name) is required.")
            .MaximumLength(250).WithMessage("Alias last/business name must not exceed 250 characters.");
        RuleFor(x => x.FirstName).MaximumLength(100).WithMessage("Alias first name must not exceed 100 characters.");
        RuleFor(x => x.MiddleName).MaximumLength(100).WithMessage("Alias middle name must not exceed 100 characters.");
    }
}
