using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Common;

namespace Modules.Records.Application.Citations.Validators;

/// <summary>The issue time rules of <see cref="SaveCitationPageCommandValidator"/> for the details-only update (#134).</summary>
public sealed class UpdateCitationDetailsCommandValidator : AbstractValidator<UpdateCitationDetailsCommand>
{
    public UpdateCitationDetailsCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
        RuleFor(x => x.IssueDate)
            .NotEmpty().WithMessage("Issue date is required.")
            .CustomAsync(async (at, context, cancellationToken) =>
            {
                var cmd = context.InstanceToValidate;
                if (await EntryTimeValidation.IsEnteredAsync(dbFactory, db => db.Citations.Where(c => c.Id == cmd.CitationId).Select(c => c.IssueDate), at, cmd.IssueDateChoice, cancellationToken))
                    EntryTimeValidation.AddFailures(context, agencyClock, at, cmd.EntryTimeZoneId, cmd.IssueDateChoice, "Issue time cannot be in the future.");
            });

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }
}
