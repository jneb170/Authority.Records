using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A scar, mark, tattoo or other physical characteristic. The type and body location are
/// <see cref="PicklistTypes.ScarMarkTattooType"/> and <see cref="PicklistTypes.ScarMarkTattooLocation"/>
/// items (NCIC SMT codes, which an agency loads from the Code Manual); the description holds the
/// useful detail ("eagle with banner reading MOM").
/// </summary>
public sealed class NameScarMarkTattoo : NameProfileItem
{
    public Guid? TypeId { get; private set; }
    public Guid? BodyLocationId { get; private set; }
    public string Description { get; private set; } = string.Empty;

    public override string Kind => NameProfileItemKinds.ScarMarkTattoo;

    private NameScarMarkTattoo() { } // EF Core materialization

    internal NameScarMarkTattoo(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source,
        Guid? typeId, Guid? bodyLocationId, string description)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        Set(typeId, bodyLocationId, description);
    }

    internal void Update(Guid? typeId, Guid? bodyLocationId, string description, SourceReport? source)
    {
        Set(typeId, bodyLocationId, description);
        TakeSource(source);
    }

    private void Set(Guid? typeId, Guid? bodyLocationId, string description)
    {
        TypeId = typeId;
        BodyLocationId = bodyLocationId;
        Description = Required(description, "Description");
    }
}
