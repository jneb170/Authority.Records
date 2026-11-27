using FluentValidation;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Citations.Validators;

// The parts a citation save sends beside the citation, each text no wider than its column (the
// Citation*Configuration classes). Shared by SaveCitationPageCommandValidator and UpdateCitationDetailsCommandValidator
// (1.25 PR 6: the details-only update had none of them).

/// <summary>The officer who issued the citation, as the citation prints them.</summary>
public sealed class CitationOfficerProfileInputValidator : AbstractValidator<CitationOfficerProfileInput>
{
    public CitationOfficerProfileInputValidator()
    {
        RuleFor(x => x.OfficerName)
            .NotEmpty().WithMessage("Officer name is required when an officer profile is provided.")
            .MaximumLength(250).WithMessage("Officer name must not exceed 250 characters.");

        RuleFor(x => x.Title)
            .MaximumLength(100).WithMessage("Officer title must not exceed 100 characters.");

        RuleFor(x => x.BadgeOrIdentifier)
            .MaximumLength(50).WithMessage("Badge or identifier must not exceed 50 characters.");

        RuleFor(x => x.UnitNumber)
            .MaximumLength(50).WithMessage("Unit number must not exceed 50 characters.");
    }
}

/// <summary>The vehicle the citation names.</summary>
public sealed class CitationVehicleInputValidator : AbstractValidator<CitationVehicleInput>
{
    public CitationVehicleInputValidator()
    {
        RuleFor(x => x.PlateNumber)
            .MaximumLength(20).WithMessage("Plate number must not exceed 20 characters.");

        RuleFor(x => x.Make)
            .MaximumLength(50).WithMessage("Make must not exceed 50 characters.");

        RuleFor(x => x.Style)
            .MaximumLength(50).WithMessage("Style must not exceed 50 characters.");

        RuleFor(x => x.Color)
            .MaximumLength(50).WithMessage("Color must not exceed 50 characters.");
    }
}

/// <summary>The Texas court details (used only for a Texas agency; the handler ignores them elsewhere).</summary>
public sealed class CitationTexasDetailsInputValidator : AbstractValidator<CitationTexasDetailsInput>
{
    public CitationTexasDetailsInputValidator()
    {
        RuleFor(x => x.DocketNumber)
            .MaximumLength(50).WithMessage("Docket number must not exceed 50 characters.");

        RuleFor(x => x.PageNumber)
            .MaximumLength(25).WithMessage("Page number must not exceed 25 characters.");
    }
}

/// <summary>The offense as the citation describes it.</summary>
public sealed class CitationOffenseDetailsInputValidator : AbstractValidator<CitationOffenseDetailsInput>
{
    public CitationOffenseDetailsInputValidator()
    {
        RuleFor(x => x.ViolationSection)
            .MaximumLength(50).WithMessage("Violation section must not exceed 50 characters.");

        RuleFor(x => x.PrimaryViolationDescription)
            .MaximumLength(250).WithMessage("Primary violation description must not exceed 250 characters.");

        RuleFor(x => x.NarrativeOtherViolations)
            .MaximumLength(1000).WithMessage("Other violations text must not exceed 1000 characters.");

        RuleFor(x => x.OccurredAtText)
            .MaximumLength(250).WithMessage("Occurred-at text must not exceed 250 characters.");

        RuleFor(x => x.ComplainantSignatureText)
            .MaximumLength(150).WithMessage("Complainant signature text must not exceed 150 characters.");

        RuleFor(x => x.DefendantSignatureText)
            .MaximumLength(150).WithMessage("Defendant signature text must not exceed 150 characters.");

        RuleFor(x => x.AcceptedBondNotes)
            .MaximumLength(500).WithMessage("Bond notes must not exceed 500 characters.");

        RuleFor(x => x.ReceiptNumber)
            .MaximumLength(50).WithMessage("Receipt number must not exceed 50 characters.");

        RuleFor(x => x.SpeedMph)
            .GreaterThanOrEqualTo(0).When(x => x.SpeedMph.HasValue);

        RuleFor(x => x.ZoneMph)
            .GreaterThanOrEqualTo(0).When(x => x.ZoneMph.HasValue);
    }
}
