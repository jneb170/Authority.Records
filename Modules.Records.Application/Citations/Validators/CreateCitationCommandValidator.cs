using Modules.Records.Application.Common;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.CreateCitation;

namespace Modules.Records.Application.Citations.Validators;

public sealed class CreateCitationCommandValidator : AbstractValidator<CreateCitationCommand>
{
    public CreateCitationCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.Description)
            .MaximumLength(500).WithMessage("Description must not exceed 500 characters.");

        RuleFor(x => x.IssueDate)
            .NotEmpty().WithMessage("Issue date is required.")
            // Read in the zone the screen showed, under the agency's policy, and compared as an instant (#134).
            // With "time unknown" only the date is stored (midnight), so only the date is checked.
            .Custom((at, context) => EntryTimeValidation.AddFailures(
                context, agencyClock,
                context.InstanceToValidate.IssueTimeUnknown ? at.Date : at,
                context.InstanceToValidate.EntryTimeZoneId,
                context.InstanceToValidate.IssueTimeUnknown ? null : context.InstanceToValidate.IssueDateChoice,
                "Issue time cannot be in the future."));

        RuleFor(x => x.CitationNum)
            .MaximumLength(SaveCitationPageCommandValidator.CitationNumMaxLength).WithMessage($"Citation number must not exceed {SaveCitationPageCommandValidator.CitationNumMaxLength} characters.");

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);

        // As the save's charges to add, and as the arrest create's: an empty id is refused, not dropped.
        RuleFor(x => x.ChargeIds)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge add operations must reference valid charges.");

        RuleFor(x => x.DefendantNameId).NotEqual(Guid.Empty).WithMessage("Choose the defendant's name, or leave it out.");
        RuleFor(x => x.LocationId).NotEqual(Guid.Empty).WithMessage("Choose a location, or leave it out.");
        RuleFor(x => x.CourtId).NotEqual(Guid.Empty).WithMessage("Choose a court, or leave it out.");
    }
}
