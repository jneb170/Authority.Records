namespace Modules.Records.Application.Names.Profile;

/// <summary>A command that adds or corrects one row of a name's repeating detail.</summary>
public interface INameProfileCommand
{
    Guid NameId { get; }

    /// <summary>The report the detail came from (an <c>InvolvementOwnerTypes</c> value), if any.</summary>
    string? SourceOwnerType { get; }

    Guid? SourceOwnerId { get; }
}
