using Modules.Records.Application.Abstractions;
using System.Linq.Expressions;
using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Validators;

/// <summary>
/// Rules a name create and a name save share, beyond the field lengths each validator states: the name type, the
/// lengths of the place of birth, FBI and local numbers (their columns; the pages bound the same inputs), the date
/// of death against the date of birth, and the details only a person can have. The pages never send a person's
/// details for a business (they clear them when the type is Business), so that rule refuses only what another
/// client, such as the HTTP API, could send.
/// </summary>
internal static class NameDetailsRules
{
    public const string NameTypeMessage = "Name type must be Person or Business.";

    public static void AddNameTypeRule<T>(this AbstractValidator<T> validator, Expression<Func<T, string>> nameType) =>
        validator.RuleFor(nameType)
            .Must(t => t is NameTypes.Person or NameTypes.Business)
            .WithMessage(NameTypeMessage);

    public static void AddIdentityLengthRules<T>(
        this AbstractValidator<T> validator,
        Expression<Func<T, string?>> placeOfBirth,
        Expression<Func<T, string?>> fbiNumber,
        Expression<Func<T, string?>> localNumber)
    {
        validator.RuleFor(placeOfBirth).MaximumLength(100).WithMessage("Place of birth must not exceed 100 characters.");
        validator.RuleFor(fbiNumber).MaximumLength(20).WithMessage("FBI number must not exceed 20 characters.");
        validator.RuleFor(localNumber).MaximumLength(20).WithMessage("Local number must not exceed 20 characters.");
    }

    /// <summary>A date of death before the date of birth is a keying error.</summary>
    /// <summary>
    /// A date of birth is not after today in the agency's zone, as the Names pages' date inputs allow (their
    /// <c>max</c>). Without a clock (a test constructing the validator by hand) the rule is left out.
    /// </summary>
    public static void AddBirthNotInFutureRule<T>(
        this AbstractValidator<T> validator, Expression<Func<T, DateTime?>> dateOfBirth, IAgencyWallClock? agencyClock)
    {
        if (agencyClock is null)
            return;
        validator.RuleFor(dateOfBirth)
            .Must(dob => dob is not { } d || d.Date <= agencyClock.Now.Date)
            .WithMessage("Date of birth cannot be in the future.");
    }

    public static void AddDeceasedAfterBirthRule<T>(
        this AbstractValidator<T> validator, Func<T, DateTime?> dateOfBirth, Expression<Func<T, DateTime?>> deceasedDate) =>
        validator.RuleFor(deceasedDate)
            .Must((x, deceased) => deceased is not { } d || dateOfBirth(x) is not { } dob || d.Date >= dob.Date)
            .WithMessage("Date of death must not be before the date of birth.");

    /// <summary>
    /// Each field must be empty (null, blank, or false) unless the name is a person. The message names the field.
    /// </summary>
    public static void AddPersonOnlyRule<T, TField>(
        this AbstractValidator<T> validator, Func<T, string> nameType, Expression<Func<T, TField>> field) =>
        validator.RuleFor(field)
            .Must(value => IsEmpty(value))
            .WithMessage("{PropertyName} applies to a person, not a business.")
            .When(x => nameType(x) == NameTypes.Business);

    private static bool IsEmpty<TField>(TField value) => value switch
    {
        null => true,
        string s => string.IsNullOrWhiteSpace(s),
        bool b => !b,
        _ => false,
    };
}
