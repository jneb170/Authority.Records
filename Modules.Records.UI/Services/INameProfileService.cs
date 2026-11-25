using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

/// <summary>
/// A name's repeating detail (aliases, identifiers, addresses, ...) and dated description.
/// Each call saves at once; the name page offers them while the user holds the name's lock.
/// </summary>
public interface INameProfileService
{
    Task<NameProfileDto?> GetAsync(Guid nameId);

    Task<Guid> SaveAliasAsync(Guid nameId, Guid? itemId, Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName);
    Task<Guid> SaveAdditionalDateOfBirthAsync(Guid nameId, Guid? itemId, DateTime dateOfBirth);
    Task<Guid> SaveIdentifierAsync(
        Guid nameId, Guid? itemId, Guid identifierTypeId, string value, string? issuingAuthority,
        IReadOnlyList<Guid>? reviewedMatchNameIds = null, string? notDuplicateReason = null);
    Task<Guid> SaveScarMarkTattooAsync(Guid nameId, Guid? itemId, Guid? typeId, Guid? bodyLocationId, string description);
    Task<Guid> SaveAddressAsync(Guid nameId, Guid? itemId, Guid locationId, Guid? addressTypeId, DateTime? fromDate, DateTime? toDate);
    Task<Guid> SaveEmailAsync(Guid nameId, Guid? itemId, string address);
    Task<Guid> SaveEmployerAsync(Guid nameId, Guid? itemId, string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate);
    Task RemoveAsync(Guid nameId, string kind, Guid itemId);

    Task<Guid?> RecordDescriptorsAsync(Guid nameId, DateTime effectiveDate, int? heightInches, int? weightLbs,
        Guid? hairColorId, Guid? eyeColorId, Guid? skinToneId);
}
