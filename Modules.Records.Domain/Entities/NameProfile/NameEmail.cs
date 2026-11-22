using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>An email address for the person or business, displayed as entered.</summary>
public sealed class NameEmail : NameProfileItem
{
    public string Address { get; private set; } = string.Empty;

    public override string Kind => NameProfileItemKinds.Email;

    private NameEmail() { } // EF Core materialization

    internal NameEmail(Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source, string address)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        Address = Required(address, "Email address");
    }

    internal void Update(string address, SourceReport? source)
    {
        Address = Required(address, "Email address");
        TakeSource(source);
    }

    internal bool IsSameAs(string address) =>
        string.Equals(Address, address?.Trim(), StringComparison.OrdinalIgnoreCase);
}
