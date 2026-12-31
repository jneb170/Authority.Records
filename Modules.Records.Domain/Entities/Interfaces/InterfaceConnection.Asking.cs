using System.Text.RegularExpressions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>What a connection to the state's switch holds besides (roadmap 1G.1, D8).</summary>
public sealed partial class InterfaceConnection
{
    /// <summary>
    /// The name the state gave this system on its switch (in Texas a mnemonic), sent with each ask; null until it is recorded. A connection to a real switch asks nothing
    /// without it.
    /// </summary>
    public string? DeviceName { get; private set; }

    /// <summary>Records the device name, or takes it off with null. One that does not change records nothing.</summary>
    public void NameDevice(string? deviceName, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (SystemKind != InterfaceSystemKind.StateSwitch)
            throw new DomainException("interface.device-name", "Only a connection to the state's system has a device name.");
        var next = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim().ToUpperInvariant();
        if (next is not null && (next.Length > Lookup.DeviceNameMaxLength || !DeviceNamePattern().IsMatch(next)))
            throw new DomainException("interface.device-name",
                $"A device name is 1 to {Lookup.DeviceNameMaxLength} letters, digits, periods, hyphens and underscores.");
        if (next == DeviceName)
            return;
        DeviceName = next;
        LastEditedByUserId = byUserId;
        AddDomainEvent(new InterfaceConnectionChangedDomainEvent(Id, AgencyId, Name, next is null ? "device name taken off" : "device name changed"));
        Record(InterfaceConnectionChangeKinds.DeviceNameChanged, next is null ? "Device name taken off." : $"Device name set to {next}.", byUserId, atUtc);
    }

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9._\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceNamePattern();
}
