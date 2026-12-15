using FluentValidation;

namespace Modules.Records.Application.Picklists.Commands.SetPicklistSetting;

/// <summary>A setting is kept only for a picklist the application has (roadmap 1.25 PR 14).</summary>
public sealed class SetPicklistSettingCommandValidator : AbstractValidator<SetPicklistSettingCommand>
{
    public SetPicklistSettingCommandValidator()
    {
        RuleFor(x => x.PicklistType).PicklistType();
    }
}
