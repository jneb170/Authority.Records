using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An address the person or business has had, linked to the Master Location Index rather than
/// stored as text, with a type (<see cref="PicklistTypes.NameAddressType"/>: home, mailing, work,
/// temporary, transient) and the dates it applied. A name can have several at once. The name's
/// primary and secondary location fields stay as the quick "current address" on the record.
/// </summary>
public sealed class NameAddress : NameProfileItem
{
    public Guid LocationId { get; private set; }
    public Guid? AddressTypeId { get; private set; }
    public DateTime? FromDate { get; private set; }
    public DateTime? ToDate { get; private set; }

    public override string Kind => NameProfileItemKinds.Address;

    private NameAddress() { } // EF Core materialization

    internal NameAddress(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source,
        Guid locationId, Guid? addressTypeId, DateTime? fromDate, DateTime? toDate)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        Set(locationId, addressTypeId, fromDate, toDate);
    }

    internal void Update(Guid locationId, Guid? addressTypeId, DateTime? fromDate, DateTime? toDate, SourceReport? source)
    {
        Set(locationId, addressTypeId, fromDate, toDate);
        TakeSource(source);
    }

    internal bool IsSameAs(Guid locationId, Guid? addressTypeId) =>
        LocationId == locationId && AddressTypeId == addressTypeId && ToDate is null;

    private void Set(Guid locationId, Guid? addressTypeId, DateTime? fromDate, DateTime? toDate)
    {
        if (locationId == Guid.Empty)
            throw new Common.Exceptions.DomainException("name.profile.required", "Location is required.");

        EnsureDateRange(fromDate, toDate);
        LocationId = locationId;
        AddressTypeId = addressTypeId;
        FromDate = fromDate?.Date;
        ToDate = toDate?.Date;
    }
}
