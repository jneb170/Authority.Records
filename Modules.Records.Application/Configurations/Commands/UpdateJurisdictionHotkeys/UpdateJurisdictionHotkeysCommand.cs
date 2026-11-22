using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.UpdateJurisdictionHotkeys;

/// <summary>Saves keyboard shortcut overrides for the current jurisdiction. Null = reset to application default.</summary>
[RequiresRole(RoleNames.Admin)]
public sealed record UpdateJurisdictionHotkeysCommand(
    string? HotkeyNew,
    string? HotkeyModify,
    string? HotkeySave,
    string? HotkeyRelease) : IRequest;
