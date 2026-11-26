using FluentValidation;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Incidents.Validators;

/// <summary>
/// The lengths an incident's report fields may have, checked before a save reaches the database, so that a client
/// not behind the incident page's inputs (the HTTP API) gets a validation problem rather than a database error. The
/// numbers are limited as the page's inputs limit them; the description as <see cref="IncidentDetails"/> limits it
/// (the create form has a tighter limit of its own, in <see cref="CreateIncidentCommandValidator"/>).
/// </summary>
public sealed class IncidentDetailsValidator : AbstractValidator<IncidentDetails>
{
    public IncidentDetailsValidator(int maxDescriptionLength = IncidentDetails.MaxDescriptionLength)
    {
        RuleFor(x => x.IncidentNum)
            .MaximumLength(IncidentDetails.MaxNumberLength)
            .WithMessage($"IncidentNum must not exceed {IncidentDetails.MaxNumberLength} characters.");

        RuleFor(x => x.LocalNum)
            .MaximumLength(IncidentDetails.MaxNumberLength)
            .WithMessage($"LocalNum must not exceed {IncidentDetails.MaxNumberLength} characters.");

        RuleFor(x => x.CFSNum)
            .MaximumLength(IncidentDetails.MaxNumberLength)
            .WithMessage($"CFSNum must not exceed {IncidentDetails.MaxNumberLength} characters.");

        RuleFor(x => x.Description)
            .MaximumLength(maxDescriptionLength)
            .WithMessage($"Description must not exceed {maxDescriptionLength} characters.");
    }
}
