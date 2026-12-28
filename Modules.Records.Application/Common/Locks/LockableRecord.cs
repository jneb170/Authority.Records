namespace Modules.Records.Application.Common.Locks;

/// <summary>The record types whose lock can be taken over (issue #127).</summary>
public enum LockableRecord
{
    Incident,
    Arrest,
    Citation,
    Name,
    Location,
    Narrative,
    PropertyItem,
    ProtectionOrder,
    Warrant,
    Vehicle,
    FieldContact,
}
