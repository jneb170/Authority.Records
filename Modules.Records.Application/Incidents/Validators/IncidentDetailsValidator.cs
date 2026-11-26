using FluentValidation;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Incidents.Validators;

/// <summary>
/// The lengths an incident's numbers may have, checked before a save reaches the database, so that a client not
/// behind the incident page's inputs (the HTTP API) gets a validation problem rather than a database error: the CFS
/// and local numbers as their columns and the page's inputs limit them (30), the incident number to its column, since
/// the agency's numbering format may make it longer than 30. The description's own limit is the domain's
/// (<see cref="IncidentDetails.MaxDescriptionLength"/>, which the incident page shows at the field); the create form
/// limits it further, through <paramref name="maxDescriptionLength"/> in <see cref="CreateIncidentCommandValidator"/>.
/// </summary>
public sealed class IncidentDetailsValidator : AbstractValidator<IncidentDetails>
{
    /// <param name="maxDescriptionLength">A tighter limit than the domain's, where a form has one; null for none here.</param>
    public IncidentDetailsValidator(int? maxDescriptionLength = null)
    {
        RuleFor(x => x.IncidentNum)
            .MaximumLength(IncidentDetails.MaxIncidentNumLength)
            .WithMessage($"IncidentNum must not exceed {IncidentDetails.MaxIncidentNumLength} characters.");

        RuleFor(x => x.LocalNum)
            .MaximumLength(IncidentDetails.MaxNumberLength)
            .WithMessage($"LocalNum must not exceed {IncidentDetails.MaxNumberLength} characters.");

        RuleFor(x => x.CFSNum)
            .MaximumLength(IncidentDetails.MaxNumberLength)
            .WithMessage($"CFSNum must not exceed {IncidentDetails.MaxNumberLength} characters.");

        if (maxDescriptionLength is { } max)
        {
            RuleFor(x => x.Description)
                .MaximumLength(max)
                .WithMessage($"Description must not exceed {max} characters.");
        }
    }
}
