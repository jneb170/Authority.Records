using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One number in use (roadmap 3.10, <c>Documents/specs/3.10-record-numbers.md</c>): the number of one incident, arrest or citation, by agency
/// and type of record, so the database refuses a second use. Kept by the save pipeline and brought up to date at every start; derived from the
/// records and holding nothing of its own, so a change to it writes no audit row.
/// </summary>
public sealed class RecordNumberInUse : IMultiTenant, IAgencyOwned
{
    /// <summary>The occurrence of the record that holds its number.</summary>
    public const int Holder = 1;

    /// <summary>The record that has the number; it has one at a time, so this is the key.</summary>
    public Guid RecordId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>One of <see cref="InvolvementOwnerTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The number as it is compared (<see cref="RecordNumberKey.Of"/>). The record keeps it as it was typed.</summary>
    public string Number { get; private set; } = string.Empty;

    /// <summary>
    /// <see cref="Holder"/> for the record that holds the number; 2, 3, ... for the others that already had it when the list was made. Whatever is
    /// written since asks to be the holder, so a second use collides.
    /// </summary>
    public int Occurrence { get; private set; }

    private RecordNumberInUse() { } // EF

    /// <param name="number">The number as it is compared (<see cref="RecordNumberKey.Of"/>).</param>
    public RecordNumberInUse(Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, string number)
    {
        if (!InvolvementOwnerTypes.IsSupported(recordType))
            throw new ArgumentException($"'{recordType}' has no agency number.", nameof(recordType));
        if (number.Length == 0 || RecordNumberKey.Of(number) != number)
            throw new ArgumentException("Not a number as it is compared.", nameof(number));
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        RecordType = recordType;
        RecordId = recordId;
        Number = number;
        Occurrence = Holder;
    }

    /// <summary>The record has another number now, and asks to hold it.</summary>
    public void Renumber(string number)
    {
        if (number.Length == 0 || RecordNumberKey.Of(number) != number)
            throw new ArgumentException("Not a number as it is compared.", nameof(number));
        Number = number;
        Occurrence = Holder;
    }

    /// <summary>The record that held the number has another one or is gone: this one holds it now.</summary>
    public void BecomeHolder() => Occurrence = Holder;
}
