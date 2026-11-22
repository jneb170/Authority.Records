using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Another name the person or business is known by: an alias (AKA), a maiden or prior name,
/// a moniker, or a misspelling seen on a document. The type is an
/// <see cref="PicklistTypes.AliasType"/> item. For a business, an alias is a trade name.
/// </summary>
public sealed class NameAlias : NameProfileItem
{
    public Guid? AliasTypeId { get; private set; }
    public string LastOrBusinessName { get; private set; } = string.Empty;
    public string? FirstName { get; private set; }
    public string? MiddleName { get; private set; }

    public override string Kind => NameProfileItemKinds.Alias;

    private NameAlias() { } // EF Core materialization

    internal NameAlias(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source,
        Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        Set(aliasTypeId, lastOrBusinessName, firstName, middleName);
    }

    internal void Update(Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName, SourceReport? source)
    {
        Set(aliasTypeId, lastOrBusinessName, firstName, middleName);
        TakeSource(source);
    }

    internal bool IsSameAs(string lastOrBusinessName, string? firstName, string? middleName) =>
        Same(LastOrBusinessName, lastOrBusinessName) && Same(FirstName, firstName) && Same(MiddleName, middleName);

    private void Set(Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName)
    {
        AliasTypeId = aliasTypeId;
        LastOrBusinessName = Required(lastOrBusinessName, "Alias last or business name");
        FirstName = Optional(firstName);
        MiddleName = Optional(middleName);
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(a?.Trim() ?? string.Empty, b?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}
