using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.DriversLicenseScan;

/// <summary>
/// Adds the address printed on a scanned driver licence to a name (roadmap 2.1), once the user has
/// reviewed it and kept it. The address is looked up in the Master Location Index first, matching
/// street number, street, directions, type, unit, city and ZIP, so a known address is reused; only
/// an address not in the index is added to it. The name address has no type, because a card does
/// not say whether it is a home or a mailing address, and it runs from <see cref="AsOf"/>, the
/// card's issue date: the address on the card was the person's as of then, which may not be where
/// they live now. Like any change to a name's detail, it needs the name's lock.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record AddLicenseAddressToNameCommand(
    Guid NameId,
    [property: AuditRedact(AuditMask.Omit)] string Street1,
    [property: AuditRedact(AuditMask.Omit)] string? Street2,
    string City,
    Guid? StateId,
    string? PostalCode,
    Guid? CountryId,
    DateTime? AsOf) : IRequest<AddLicenseAddressResult>, INameProfileCommand, IRateLimitedCommand
{
    public string? SourceOwnerType => null;
    public Guid? SourceOwnerId => null;

    /// <summary>Never prints the address, so the command is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(AddLicenseAddressToNameCommand)} {{ NameId = {NameId} }}";
}

/// <param name="AddressId">The name's address row.</param>
/// <param name="LocationRecordNumber">The location record the address points to.</param>
/// <param name="LocationCreated">True when the address was not in the location index and was added to it.</param>
public sealed record AddLicenseAddressResult(Guid AddressId, long LocationRecordNumber, bool LocationCreated);
