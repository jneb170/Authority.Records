using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands.UpdateJurisdictionHotkeys;

/// <summary>Saves keyboard shortcut overrides for the current jurisdiction. Null = reset to application default.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record UpdateJurisdictionHotkeysCommand(
    string? HotkeyNew,
    string? HotkeyModify,
    string? HotkeySave,
    string? HotkeyRelease) : IRequest;

/// <summary>
/// Only that each value fits the settings table, which the columns before it did not limit (roadmap 3.11 PR 4a): what makes a
/// good shortcut is judged when an agency may set its own (PR 5).
/// </summary>
public sealed class UpdateJurisdictionHotkeysCommandValidator : AbstractValidator<UpdateJurisdictionHotkeysCommand>
{
    private const string TooLong = "That is too long to be a shortcut.";

    public UpdateJurisdictionHotkeysCommandValidator()
    {
        RuleFor(c => c.HotkeyNew).MaximumLength(ConfigurationKeys.MaxValueLength).WithMessage(TooLong);
        RuleFor(c => c.HotkeyModify).MaximumLength(ConfigurationKeys.MaxValueLength).WithMessage(TooLong);
        RuleFor(c => c.HotkeySave).MaximumLength(ConfigurationKeys.MaxValueLength).WithMessage(TooLong);
        RuleFor(c => c.HotkeyRelease).MaximumLength(ConfigurationKeys.MaxValueLength).WithMessage(TooLong);
    }
}
