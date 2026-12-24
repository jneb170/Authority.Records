using FluentValidation;
using Modules.Records.Application.Locations.Commands;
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
    public const int AddressMaxLength = 500;

    /// <summary>No value longer than its column.</summary>
    public static void AddLengths<T>(AbstractValidator<T> validator) where T : ILocationFields
    {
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
            .MaximumLength(100).WithMessage("Coordinates must not exceed 100 characters.");
        validator.RuleFor(x => x.CommonPlaceName)
            .MaximumLength(LocationPlaceName.NameMaxLength).WithMessage("Common place name must not exceed 250 characters.");
        validator.RuleFor(x => x.Comments)
            .MaximumLength(500).WithMessage("Comments must not exceed 500 characters.");
        validator.RuleFor(x => x.Address)
            .MaximumLength(AddressMaxLength).WithMessage("Address must not exceed 500 characters.");
    }

    /// <summary>What the location's kind needs and refuses, and the new fields' own limits.</summary>
    /// <param name="asksForName">False for a save whose handler asks a named place for its name itself, since whoever is shown none of a
    /// place's names (<see cref="Release.Pseudonyms.PlaceWords"/>) can send none.</param>
    public static void AddKindRules<T>(AbstractValidator<T> validator, bool asksForName = true) where T : ILocationContentFields =>
        validator.RuleFor(x => x).Custom((command, context) =>
        {
            var content = LocationContents.Of(command);
            foreach (var problem in LocationRules.Check(content))
            {
                if (!asksForName && LocationContents.LacksName(content, problem))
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
