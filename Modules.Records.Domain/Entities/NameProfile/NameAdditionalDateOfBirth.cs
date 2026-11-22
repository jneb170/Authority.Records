using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A date of birth the person has given besides the primary one. People give false dates of
/// birth, so these are kept like aliases and searched with them.
/// </summary>
public sealed class NameAdditionalDateOfBirth : NameProfileItem
{
    public DateTime DateOfBirth { get; private set; }

    public override string Kind => NameProfileItemKinds.AdditionalDateOfBirth;

    private NameAdditionalDateOfBirth() { } // EF Core materialization

    internal NameAdditionalDateOfBirth(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source, DateTime dateOfBirth)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        DateOfBirth = dateOfBirth.Date;
    }

    internal void Update(DateTime dateOfBirth, SourceReport? source)
    {
        DateOfBirth = dateOfBirth.Date;
        TakeSource(source);
    }
}
