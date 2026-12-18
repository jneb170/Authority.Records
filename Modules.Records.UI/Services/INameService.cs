using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public interface INameService
{
    Task<NameDto?> GetByIdAsync(Guid id);
    Task<NameDto?> GetByRecordNumberAsync(long recordNumber);
    /// <summary>Logs a print of the name record (1.7) and returns its output number and handling line.</summary>
    Task<Modules.Records.Application.Printing.Reports.RecordedPrint> RecordPrintAsync(long recordNumber);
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
}
