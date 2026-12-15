using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists;

/// <summary>
/// The rules the picklist administration requests share (roadmap 1.25 PR 14): the widths of an item's columns
/// (<c>PicklistItemConfiguration</c>) and that a type named is one the application has.
/// </summary>
public static class PicklistItemRules
{
    public const int ValueMaxLength = 100;
    public const int LabelMaxLength = 200;

    /// <summary>A picklist type in <see cref="PicklistTypes.All"/>; a retired one, or any other text, is refused.</summary>
    public static IRuleBuilderOptions<T, string> PicklistType<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .Must(type => type is null || PicklistTypes.All.Contains(type, StringComparer.Ordinal))
            .WithMessage(x => "There is no such picklist.");
}
