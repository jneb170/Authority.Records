using FluentValidation;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Picklists;

/// <summary>
/// The rules the picklist administration requests share (roadmap 1.25 PR 14): the widths of an item's columns
/// (<c>PicklistItemConfiguration</c>) and that a type named is one the application has.
/// </summary>
public static class PicklistItemRules
{
    public const int ValueMaxLength = 100;
    public const int LabelMaxLength = 200;

    /// <summary>
    /// A picklist type in <see cref="PicklistTypes.All"/>, or a retired list whose items are kept
    /// (<see cref="PicklistTypes.Retired.SwitchedOff"/>), which the command's handler then refuses with its own code
    /// (<see cref="EnsureNotRetired"/>). Any other text, an older retired list among it, is refused here.
    /// </summary>
    public static IRuleBuilderOptions<T, string> PicklistType<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .Must(type => type is null
                          || PicklistTypes.All.Contains(type, StringComparer.Ordinal)
                          || PicklistTypes.Retired.SwitchedOff.Contains(type))
            .WithMessage(x => "There is no such picklist.");

    /// <summary>The refusal of a change to a retired list (roadmap 1.13, A2): 422 over HTTP.</summary>
    public const string RetiredCode = "picklist.retired";

    /// <summary>
    /// Refuses adding, changing, switching on or seeding an item of a retired list, or setting its "required" setting
    /// (roadmap 1.13, A2). Hiding the list is not enough: an item is switched on by its id alone, and an older image's
    /// Picklists page or an HTTP client can name the list. Switching an item off is never refused.
    /// </summary>
    public static void EnsureNotRetired(string picklistType)
    {
        if (PicklistTypes.Retired.SwitchedOff.Contains(picklistType))
            throw new DomainException(RetiredCode,
                $"The {picklistType} list is retired: its items stay switched off and cannot be added, changed or switched on.");
    }
}
