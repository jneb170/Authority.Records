using FluentValidation;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Commands;

/// <summary>Field rules shared by the create and update validators for agency-defined charges.</summary>
internal static class ChargeRules
{
    public static IRuleBuilderOptions<T, string?> StatuteCode<T>(this IRuleBuilder<T, string?> rule) =>
        rule.MaximumLength(10).Matches("^[A-Za-z]*$").WithMessage("Use the DPS statute abbreviation, such as PC, HSC or TRC.");

    public static IRuleBuilderOptions<T, string?> StatuteCitation<T>(this IRuleBuilder<T, string?> rule) =>
        rule.MaximumLength(50);

    public static IRuleBuilderOptions<T, string?> DpsOffenseCode<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Matches($"^(\\d{{{Charge.DpsOffenseCodeLength}}})?$")
            .WithMessage($"A DPS offense code is {Charge.DpsOffenseCodeLength} digits.");
}
