using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Queries.GetNamesPage;

namespace Modules.Records.UI.Services;

public interface INameService
{
    Task<NameDto?> GetByIdAsync(Guid id);
    Task<NameDto?> GetByRecordNumberAsync(long recordNumber);
    /// <summary>Logs a print of the name record (1.7) and returns its output number and handling line.</summary>
    Task<Modules.Records.Application.Printing.Reports.RecordedPrint> RecordPrintAsync(long recordNumber);
    Task<IReadOnlyList<NameDto>> GetByJurisdictionAsync();
    /// <summary>One page of the Names list, filtered and sorted in the database (issue #130).</summary>
    Task<PagedResult<NameDto>> GetPageAsync(GetNamesPageQuery query);
    Task<IReadOnlyList<NameDto>> SearchAsync(
        string? nameType             = null,
        string? nameContains         = null,
        Guid?   sexId                = null,
        Guid?   raceId               = null,
        DateTime? dateOfBirthFrom    = null,
        DateTime? dateOfBirthTo      = null,
        int?    heightInchesMin      = null,
        int?    heightInchesMax      = null,
        int?    weightLbsMin         = null,
        int?    weightLbsMax         = null,
        Guid?   hairColorId          = null,
        Guid?   eyeColorId           = null,
        string? driversLicenseNumber = null,
        Guid?   driversLicenseStateId = null);
    Task<CreateNameResult> CreateAsync(
        string nameType,
        string lastOrBusinessName,
        string? firstName,
        string? middleName,
        Guid? sexId,
        Guid? raceId,
        DateTime? dateOfBirth,
        string? driversLicenseNumber,
        Guid? driversLicenseStateId,
        int? heightInches,
        int? weightLbs,
        Guid? hairColorId,
        Guid? eyeColorId,
        Guid? suffixId = null,
        string? placeOfBirth = null,
        string? fbiNumber = null,
        string? localNumber = null,
        string? socialSecurityNumber = null,
        bool isCitizen = false,
        DateTime? deceasedDate = null,
        string? primaryPhone = null,
        string? primaryPhoneExtension = null,
        string? workPhone = null,
        string? workPhoneExtension = null,
        string? otherPhone = null,
        string? otherPhoneExtension = null,
        Guid? ethnicityId = null,
        Guid? skinToneId = null,
        bool isUnidentified = false,
        string? fingerprintClassification = null,
        string? modusOperandi = null,
        IReadOnlyList<Guid>? reviewedMatchNameIds = null,
        string? notDuplicateReason = null);
    Task UpdateDetailsAsync(
        Guid id,
        string nameType,
        string lastOrBusinessName,
        string? firstName,
        string? middleName,
        Guid? sexId,
        Guid? raceId,
        DateTime? dateOfBirth,
        string? driversLicenseNumber,
        Guid? driversLicenseStateId,
        int? heightInches,
        int? weightLbs,
        Guid? hairColorId,
        Guid? eyeColorId,
        Guid? suffixId = null,
        string? placeOfBirth = null,
        string? fbiNumber = null,
        string? localNumber = null,
        string? socialSecurityNumber = null,
        bool isCitizen = false,
        DateTime? deceasedDate = null,
        Guid? primaryLocationId = null,
        Guid? secondaryLocationId = null,
        string? primaryPhone = null,
        string? primaryPhoneExtension = null,
        string? workPhone = null,
        string? workPhoneExtension = null,
        string? otherPhone = null,
        string? otherPhoneExtension = null,
        Guid? ethnicityId = null,
        Guid? skinToneId = null,
        bool isUnidentified = false,
        string? fingerprintClassification = null,
        string? modusOperandi = null,
        IReadOnlyList<Guid>? reviewedMatchNameIds = null,
        string? notDuplicateReason = null,
        // 1.25 PR 5: the version the page loaded the record with; a save over a newer one is refused.
        Guid? expectedVersion = null);
    Task AcquireLockAsync(Guid id);
    Task RenewLockAsync(Guid id);
    Task ReleaseLockAsync(Guid id);
    Task SoftDeleteAsync(Guid id);
    Task RestoreAsync(Guid id);

    /// <summary>The proposed updates waiting on a name record, oldest first.</summary>
    Task<IReadOnlyList<NameProposedUpdateDto>> GetProposedUpdatesAsync(Guid nameId);

    /// <summary>Marks a proposed update applied (its details were saved to the record, under the record's lock) or dismissed.</summary>
    Task ResolveProposedUpdateAsync(Guid proposalId, bool applied);
}
