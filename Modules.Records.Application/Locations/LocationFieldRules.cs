using FluentValidation;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations;

/// <summary>
/// The rules the validators of a location's create and its two saves share: how long each field may be, and, for the commands
/// that can say a location's kind, what each kind needs and refuses, field by field (<see cref="LocationRules"/>, which the
/// aggregate refuses on too).
/// </summary>
internal static class LocationFieldRules
{
    /// <summary>The longest one-line address, comments or description.</summary>
    public const int TextMaxLength = LocationRules.PlaceDescriptionMaxLength;

    /// <summary>
    /// The length of a text that a save sends, without the marks that stand for a protected person's name in it (<see cref="PseudonymText.Withheld"/>):
    /// the recorded text can have room for the name and not for the mark. It comes back as it was shown and is kept
    /// (<see cref="PlaceWords.Save"/>), which refuses one that is too long all the same.
    /// </summary>
    internal static int LengthSent(string? text) => text?.Replace(PseudonymText.Withheld, "", StringComparison.Ordinal).Length ?? 0;

    /// <summary>No value longer than its column.</summary>
    /// <param name="isSave">A location is saved, whose texts were shown before: <see cref="LengthSent"/>.</param>
    public static void AddLengths<T>(AbstractValidator<T> validator, bool isSave = false) where T : ILocationFields
    {
        bool Fits(string? text, int max) => (isSave ? LengthSent(text) : text?.Length ?? 0) <= max;
        validator.RuleFor(x => x.StreetAddress)
            .MaximumLength(200).WithMessage("Street address must not exceed 200 characters.");
        validator.RuleFor(x => x.City)
            .MaximumLength(100).WithMessage("City must not exceed 100 characters.");
        validator.RuleFor(x => x.StreetNumber)
            .MaximumLength(20).WithMessage("Street number must not exceed 20 characters.");
        validator.RuleFor(x => x.Zip)
            .MaximumLength(10).WithMessage("Zip code must not exceed 10 characters.");
        validator.RuleFor(x => x.AptSuite)
            .MaximumLength(50).WithMessage("Apt/Suite must not exceed 50 characters.");
        validator.RuleFor(x => x.Coordinates)
            .Must(text => Fits(text, 100)).WithMessage("Coordinates must not exceed 100 characters.");
        validator.RuleFor(x => x.CommonPlaceName)
            .MaximumLength(LocationPlaceName.NameMaxLength).WithMessage("Common place name must not exceed 250 characters.");
        validator.RuleFor(x => x.Comments)
            .Must(text => Fits(text, TextMaxLength)).WithMessage("Comments must not exceed 500 characters.");
        validator.RuleFor(x => x.Address)
            .Must(text => Fits(text, TextMaxLength)).WithMessage("Address must not exceed 500 characters.");
    }

    /// <summary>What the location's kind needs and refuses, and the new fields' own limits.</summary>
    /// <param name="isSave">A location is saved: whoever was shown none of a place's names (<see cref="PlaceWords"/>) can send none, so the
    /// handler asks a named place for its name itself; and a description's length is <see cref="LengthSent"/>.</param>
    public static void AddKindRules<T>(AbstractValidator<T> validator, bool isSave = false) where T : ILocationContentFields =>
        validator.RuleFor(x => x).Custom((command, context) =>
        {
            var content = LocationContents.Of(command);
            foreach (var problem in LocationRules.Check(content))
            {
                if (isSave && (LocationContents.LacksName(content, problem)
                    || (problem.Field == nameof(content.PlaceDescription) && content.PlaceDescription?.Length > TextMaxLength
                        && LengthSent(content.PlaceDescription) <= TextMaxLength)))
                    continue;
                // One name sent as the common place name is that field's to refuse, and its length already is.
                var isCommonName = problem.Field == nameof(command.PlaceNames) && command.PlaceNames is null;
                if (isCommonName && !string.IsNullOrWhiteSpace(command.CommonPlaceName))
                    continue;
                context.AddFailure(problem.Field, problem.Message);
            }

            // Two answers to "what is it called first" cannot both be saved, and either guess would lose a name.
            if (command.PlaceNames is { } names
                && !string.IsNullOrWhiteSpace(command.CommonPlaceName)
                && !string.Equals(names.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim(), command.CommonPlaceName.Trim(), StringComparison.Ordinal))
                context.AddFailure(nameof(command.PlaceNames), "The common place name is the first of the place names. Send the same name first, or leave it out.");
        });
}
