using FluentValidation;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Commands;

/// <summary>Field rules shared by the create and update validators for agency-defined charges.</summary>
internal static class ChargeRules
{
    public static IRuleBuilderOptions<T, string?> StatuteCode<T>(this IRuleBuilder<T, string?> rule) =>
        rule.MaximumLength(10).Matches("^[A-Za-z]*$").WithMessage("The statute code is a letters-only abbreviation of up to 10 letters, such as PC for the Penal Code.");

    public static IRuleBuilderOptions<T, string?> StatuteCitation<T>(this IRuleBuilder<T, string?> rule) =>
        rule.MaximumLength(50);

    public static IRuleBuilderOptions<T, string?> DpsOffenseCode<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Matches($"^(\\d{{{Charge.DpsOffenseCodeLength}}})?$")
            .WithMessage($"A DPS offense code is {Charge.DpsOffenseCodeLength} digits.");
}
