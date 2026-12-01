using FluentValidation;

namespace Modules.Records.Application.Reports;

/// <summary>
/// The shape of <see cref="ReportParameters"/> and the fixed limits (roadmap 1.21, D34). A report's request validator
/// applies it with <c>SetValidator</c>, then checks the codes, areas and date basis against the report's measures (D24).
/// </summary>
public sealed class ReportParametersValidator : AbstractValidator<ReportParameters>
{
    public ReportParametersValidator()
    {
        When(p => p.Relative is null, () =>
        {
            RuleFor(p => p.From).NotNull().WithMessage("Give the first day of the period, or a relative period.");
            RuleFor(p => p.To).NotNull().WithMessage("Give the last day of the period, or a relative period.");
        }).Otherwise(() =>
        {
            RuleFor(p => p.Relative).IsInEnum();
            RuleFor(p => p).Must(p => p.From is null && p.To is null)
                .OverridePropertyName(nameof(ReportParameters.Relative))
                .WithMessage("Give a relative period or the first and last days, not both.");
        });

        RuleFor(p => p.To)
            .Must((p, to) => to >= p.From)
            .When(p => p.From is not null && p.To is not null)
            .WithMessage("The last day of the period is before its first day.");

        // A first day less than the limit before the calendar's end cannot start a longer period, and AddYears would throw.
        RuleFor(p => p.To)
            .Must((p, to) => p.From!.Value.Year > DateOnly.MaxValue.Year - ReportLimits.MaxPeriodYears
                             || to!.Value < p.From!.Value.AddYears(ReportLimits.MaxPeriodYears))
            .When(p => p.From is not null && p.To is not null && p.To >= p.From)
            .WithMessage($"A report covers at most {ReportLimits.MaxPeriodYears} years. Narrow the period.");

        // Room for the comparisons before the period and for its last grouping period after it, far from the calendar's ends.
        RuleFor(p => p.From).InclusiveBetween(ReportLimits.EarliestDate, ReportLimits.LatestDate).When(p => p.From is not null)
            .WithMessage($"Give dates from {ReportLimits.EarliestDate:yyyy-MM-dd} to {ReportLimits.LatestDate:yyyy-MM-dd}.");
        RuleFor(p => p.To).InclusiveBetween(ReportLimits.EarliestDate, ReportLimits.LatestDate).When(p => p.To is not null)
            .WithMessage($"Give dates from {ReportLimits.EarliestDate:yyyy-MM-dd} to {ReportLimits.LatestDate:yyyy-MM-dd}.");

        RuleFor(p => p.Grouping).IsInEnum().When(p => p.Grouping is not null);
        RuleFor(p => p.Comparison).IsInEnum();
        RuleFor(p => p.DateBasis).IsInEnum().When(p => p.DateBasis is not null);

        RuleFor(p => p.Areas).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(a => a.Count <= ReportLimits.MaxAreas).WithMessage($"Choose at most {ReportLimits.MaxAreas} areas.");
        RuleForEach(p => p.Areas)
            .NotEmpty().WithMessage("An area cannot be blank.")
            .MaximumLength(ReportLimits.MaxAreaLength);

        RuleFor(p => p.Codes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(c => c.Count <= ReportLimits.MaxCodes).WithMessage($"Choose at most {ReportLimits.MaxCodes} codes, or a category.");
        RuleForEach(p => p.Codes)
            .NotEmpty().WithMessage("A code cannot be blank.")
            .MaximumLength(ReportLimits.MaxCodeLength);

        // A report's own validator checks each against its choices; this keeps an unknown value short in the audit row.
        RuleFor(p => p.Rows).MaximumLength(ReportLimits.MaxChoiceLength);
        RuleFor(p => p.Columns).MaximumLength(ReportLimits.MaxChoiceLength);
        RuleFor(p => p.Measure).MaximumLength(ReportLimits.MaxChoiceLength);
        RuleFor(p => p.Split).MaximumLength(ReportLimits.MaxChoiceLength);

        RuleFor(p => p.OwningUnitIds).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(u => u.Count <= ReportLimits.MaxOwningUnits).WithMessage($"Choose at most {ReportLimits.MaxOwningUnits} units.");
        RuleForEach(p => p.OwningUnitIds).NotEqual(Guid.Empty).WithMessage("A unit is required.");
    }
}
