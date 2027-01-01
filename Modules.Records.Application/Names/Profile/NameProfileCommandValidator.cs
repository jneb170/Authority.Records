using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Profile;

/// <summary>Rules every name-detail command shares: the name, and a source report given in full or not at all.</summary>
public abstract class NameProfileCommandValidator<T> : AbstractValidator<T> where T : INameProfileCommand
{
    protected NameProfileCommandValidator()
    {
        RuleFor(x => x.NameId).NotEmpty().WithMessage("Name is required.");

        RuleFor(x => x.SourceOwnerType)
            .Must(InvolvementOwnerTypes.IsSupported).WithMessage("Source report type must be Incident, Arrest or Citation.")
            .When(x => !string.IsNullOrWhiteSpace(x.SourceOwnerType));

        RuleFor(x => x)
            .Must(x => string.IsNullOrWhiteSpace(x.SourceOwnerType) == (x.SourceOwnerId is null || x.SourceOwnerId == Guid.Empty))
            .WithName("Source report")
            .WithMessage("Give both the source report type and the report, or neither.");
    }

    /// <summary>
    /// Not after the acting agency's today. Applied to a new row only: a correction may hand back a date another agency, in a
    /// time zone further east, saved as its today, so there the aggregate, which holds the stored date, decides.
    /// </summary>
    protected static bool NotFuture(DateTime? date, IAgencyWallClock agencyClock) =>
        date is null || date.Value.Date <= agencyClock.Calendar.Today;
}
