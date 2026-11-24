using FluentValidation;
using Modules.Records.Domain.Common;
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

    /// <summary>
    /// The NIBRS offense code. Blank means the charge is not reportable to NIBRS (for example a traffic
    /// offense other than DUI); otherwise it must be a current code collected from local agencies.
    /// </summary>
    public static IRuleBuilderOptions<T, string> NibrsOffenseCode<T>(this IRuleBuilder<T, string> rule) =>
        rule.MaximumLength(50)
            .Must(code => string.IsNullOrWhiteSpace(code) || NibrsOffenses.Find(code) is { FederalOnly: false })
            .WithMessage("NIBRS offense code: '{PropertyValue}' is not a current NIBRS offense code collected from local agencies. Leave it blank for a charge NIBRS does not collect, such as a traffic offense.");

    /// <summary>The NIBRS group must be the group of the code, and blank when the code is blank.</summary>
    public static IRuleBuilderOptions<T, string> NibrsGroupOf<T>(this IRuleBuilder<T, string> rule, Func<T, string?> code) =>
        rule.MaximumLength(50)
            .Must((command, group) => Matches(code(command), group, o => [o.GroupName]))
            .WithMessage((command, group) => "NIBRS group: " + Expected(code(command), group, o => o.GroupName));

    /// <summary>Crime against must be one the code allows (90Z allows any), and blank when the code is blank.</summary>
    public static IRuleBuilderOptions<T, string> CrimeAgainstOf<T>(this IRuleBuilder<T, string> rule, Func<T, string?> code) =>
        rule.MaximumLength(50)
            .Must((command, crimeAgainst) => Matches(code(command), crimeAgainst, CrimeAgainstValues))
            .WithMessage((command, crimeAgainst) => "Crime against: " + Expected(code(command), crimeAgainst, o => string.Join(" or ", CrimeAgainstValues(o))));

    private static IEnumerable<string> CrimeAgainstValues(NibrsOffense offense) =>
        offense.CrimeAgainst.Split(", ", StringSplitOptions.RemoveEmptyEntries);

    private static bool Matches(string? code, string? value, Func<NibrsOffense, IEnumerable<string>> allowed)
    {
        if (string.IsNullOrWhiteSpace(code))
            return string.IsNullOrWhiteSpace(value);
        // An unknown code is reported by the code rule; do not repeat it here.
        return NibrsOffenses.Find(code) is not { } offense || allowed(offense).Contains(value?.Trim());
    }

    private static string Expected(string? code, string? value, Func<NibrsOffense, string> allowed) =>
        string.IsNullOrWhiteSpace(code) || NibrsOffenses.Find(code) is not { } offense
            ? $"'{value}' must be left blank when the charge has no NIBRS code."
            : $"'{value}' does not match NIBRS code {offense.Code} ({offense.Name}), which requires {allowed(offense)}.";
}
