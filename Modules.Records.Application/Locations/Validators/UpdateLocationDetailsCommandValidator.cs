using Modules.Records.Application.Common;
using FluentValidation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;

namespace Modules.Records.Application.Locations.Validators;

/// <summary>
/// The same field rules as <see cref="CreateLocationCommandValidator"/>, so an edit cannot save what a create refuses
/// (a blank street or city, or a value longer than its column). The HTTP API sends this command as the page does. It saves
/// street addresses only, so what the other kinds need is not asked here (roadmap 1.12, D9).
/// </summary>
public sealed class UpdateLocationDetailsCommandValidator : AbstractValidator<UpdateLocationDetailsCommand>
{
    public UpdateLocationDetailsCommandValidator()
    {
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
        RuleFor(x => x.StreetAddress).NotEmpty().WithMessage("Street address is required.");
        RuleFor(x => x.City).NotEmpty().WithMessage("City is required.");
        LocationFieldRules.AddLengths(this, isSave: true);
    }
}
