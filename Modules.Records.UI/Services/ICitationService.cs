using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Violations;

namespace Modules.Records.UI.Services;

public interface ICitationService
{
    Task<CitationDto?> GetByIdAsync(Guid id);
    Task<CitationDto?> GetByRecordNumberAsync(long recordNumber);
    Task<IReadOnlyList<CitationDto>> GetByJurisdictionAsync();
    Task<IReadOnlyList<CitationDto>> GetByIncidentAsync(Guid incidentId);
    Task<IReadOnlyList<IncidentCitationLinkDto>> GetLinkedIncidentsAsync(Guid citationId);
    Task LinkToIncidentAsync(Guid citationId, Guid incidentId);
    Task UnlinkFromIncidentAsync(Guid citationId, Guid incidentId);
    Task IssueAsync(Guid id);

    /// <summary>What keeps the citation from being issued (empty when it can be); null when not found.</summary>
    Task<IReadOnlyList<CitationIssueProblem>?> GetIssueProblemsAsync(Guid id);
    /// <summary>Warnings on an issued citation that do not make it invalid, such as an appearance under the state's floor.</summary>
    Task<IReadOnlyList<CitationIssueProblem>?> GetIssueWarningsAsync(Guid id);
    /// <summary>The statute and section the citation's linked charges give, printed when its own section is blank; null when none.</summary>
    Task<CitationChargeStatuteDto?> GetChargeStatuteAsync(Guid id);
    /// <summary>The legal notices the active agency's printed citation carries (none outside Texas).</summary>
    Task<Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.CitationPrintNoticesDto> GetPrintNoticesAsync();
    Task UpdateDetailsAsync(Guid id, Guid? defendantNameId, string description, DateTime issueDate, Guid? courtId = null, string citationNum = "", Guid? locationId = null, NameSnapshotInput? atTimeOfName = null, CitationOfficerProfileInput? officerProfile = null, CitationTexasDetailsInput? texasDetails = null, CitationVehicleInput? vehicle = null, string? correctionReason = null);
    Task SavePageAsync(
        Guid id,
        Guid? defendantNameId,
        string description,
        DateTime issueDate,
        Guid? courtId = null,
        string citationNum = "",
        Guid? locationId = null,
        NameSnapshotInput? atTimeOfName = null,
        CitationOfficerProfileInput? officerProfile = null,
        CitationTexasDetailsInput? texasDetails = null,
        CitationVehicleInput? vehicle = null,
        CitationOffenseDetailsInput? offenseDetails = null,
        IReadOnlyCollection<ViolationFlagKey>? violationFlags = null,
        IReadOnlyCollection<Guid>? incidentIdsToAdd = null,
        IReadOnlyCollection<Guid>? incidentIdsToRemove = null,
        IReadOnlyCollection<Guid>? chargeIdsToAdd = null,
        IReadOnlyCollection<Guid>? chargeIdsToRemove = null,
        string? entryTimeZoneId = null,
        AmbiguousTimeChoice? issueDateChoice = null,
        // 1.25 slice C: the version the page loaded the record with; a save over a newer one is refused.
        Guid? expectedVersion = null,
        // Why an issued citation is being changed; required while the agency's CitationCorrectionReason setting says so.
        string? correctionReason = null);
    /// <summary>The changes saved to the citation after it was issued, newest first; null when it cannot be seen.</summary>
    Task<IReadOnlyList<Modules.Records.Application.Citations.Queries.GetCitationCorrections.CitationCorrectionDto>?> GetCorrectionsAsync(Guid id);
    Task AcquireLockAsync(Guid id);
    Task RenewLockAsync(Guid id);
    Task ReleaseLockAsync(Guid id);
    Task SoftDeleteAsync(Guid id);
    Task RestoreAsync(Guid id);
}
