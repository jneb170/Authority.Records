using MediatR;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.IssueCitation;
using Modules.Records.Application.Citations.Commands.LinkCitationToIncident;
using Modules.Records.Application.Citations.Commands.ReleaseCitationLock;
using Modules.Records.Application.Citations.Commands.RenewCitationLock;
using Modules.Records.Application.Citations.Commands.RestoreCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;
using Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;
using Modules.Records.Application.Citations.Queries.GetCitationIssueWarnings;
using Modules.Records.Application.Citations.Queries.GetCitationPrintNotices;
using Modules.Records.Application.Citations.Queries.GetCitationsByIncident;
using Modules.Records.Application.Citations.Queries.GetCitationsByJurisdiction;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Violations;

namespace Modules.Records.UI.Services;

public sealed class CitationService : ICitationService
{
    private readonly ISender _sender;

    public CitationService(ISender sender)
    {
        _sender = sender;
    }

    public Task<CitationDto?> GetByIdAsync(Guid id) =>
        _sender.Send(new GetCitationByIdQuery(id));

    public Task<CitationDto?> GetByRecordNumberAsync(long recordNumber) =>
        _sender.Send(new GetCitationByRecordNumberQuery(recordNumber));

    public Task<IReadOnlyList<CitationDto>> GetByJurisdictionAsync() =>
        _sender.Send(new GetCitationsByJurisdictionQuery());

    public Task<PagedResult<CitationDto>> GetPageAsync(GetCitationsPageQuery query, CancellationToken cancellationToken = default) =>
        _sender.Send(query, cancellationToken);

    public Task<IReadOnlyList<CitationDto>> GetByIncidentAsync(Guid incidentId) =>
        _sender.Send(new GetCitationsByIncidentQuery(incidentId));

    public Task<IReadOnlyList<IncidentCitationLinkDto>> GetLinkedIncidentsAsync(Guid citationId) =>
        _sender.Send(new GetIncidentsByCitationQuery(citationId));

    public Task<long> CreateAsync(string description, DateTime issueDate, IReadOnlyList<long> incidentRecordNumbers, string citationNum = "",
        string? entryTimeZoneId = null, AmbiguousTimeChoice? issueDateChoice = null, bool issueTimeUnknown = false) =>
        _sender.Send(new CreateCitationCommand(description, issueDate, incidentRecordNumbers, citationNum,
            EntryTimeZoneId: entryTimeZoneId, IssueDateChoice: issueDateChoice, IssueTimeUnknown: issueTimeUnknown));

    public async Task<long> CreateAsync(Guid incidentId, string description, DateTime issueDate)
    {
        var incident = await _sender.Send(new GetIncidentByIdQuery(incidentId));
        var recordNumbers = incident is not null
            ? new List<long> { incident.RecordNumber } as IReadOnlyList<long>
            : new List<long>() as IReadOnlyList<long>;
        return await _sender.Send(new CreateCitationCommand(description, issueDate, recordNumbers));
    }

    public Task LinkToIncidentAsync(Guid citationId, Guid incidentId) =>
        _sender.Send(new LinkCitationToIncidentCommand(citationId, incidentId));

    public Task UnlinkFromIncidentAsync(Guid citationId, Guid incidentId) =>
        _sender.Send(new UnlinkCitationFromIncidentCommand(citationId, incidentId));

    public Task IssueAsync(Guid id) =>
        _sender.Send(new IssueCitationCommand(id));

    public Task<IReadOnlyList<CitationIssueProblem>?> GetIssueProblemsAsync(Guid id) =>
        _sender.Send(new GetCitationIssueProblemsQuery(id));

    public Task<IReadOnlyList<CitationIssueProblem>?> GetIssueWarningsAsync(Guid id) =>
        _sender.Send(new GetCitationIssueWarningsQuery(id));

    public Task<CitationChargeStatuteDto?> GetChargeStatuteAsync(Guid id) =>
        _sender.Send(new GetCitationChargeStatuteQuery(id));

    public Task<CitationPrintNoticesDto> GetPrintNoticesAsync() =>
        _sender.Send(new GetCitationPrintNoticesQuery());

    public Task UpdateDetailsAsync(Guid id, Guid? defendantNameId, string description, DateTime issueDate, Guid? courtId = null, string citationNum = "", Guid? locationId = null, NameSnapshotInput? atTimeOfName = null, CitationOfficerProfileInput? officerProfile = null, CitationTexasDetailsInput? texasDetails = null, CitationVehicleInput? vehicle = null, string? correctionReason = null) =>
        _sender.Send(new UpdateCitationDetailsCommand(id, defendantNameId, description, issueDate, courtId, citationNum, locationId, atTimeOfName, officerProfile, texasDetails, vehicle,
            CorrectionReason: correctionReason));

    public Task SavePageAsync(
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
        string? correctionReason = null) =>
        _sender.Send(new SaveCitationPageCommand(
            id,
            defendantNameId,
            description,
            issueDate,
            courtId,
            citationNum,
            locationId,
            atTimeOfName,
            officerProfile,
            texasDetails,
            vehicle,
            offenseDetails,
            violationFlags,
            incidentIdsToAdd,
            incidentIdsToRemove,
            chargeIdsToAdd,
            chargeIdsToRemove,
            entryTimeZoneId,
            issueDateChoice,
            expectedVersion,
            CorrectionReason: correctionReason));

    public Task<IReadOnlyList<Modules.Records.Application.Citations.Queries.GetCitationCorrections.CitationCorrectionDto>?> GetCorrectionsAsync(Guid id) =>
        _sender.Send(new Modules.Records.Application.Citations.Queries.GetCitationCorrections.GetCitationCorrectionsQuery(id));

    public Task AcquireLockAsync(Guid id) =>
        _sender.Send(new AcquireCitationLockCommand(id));

    public Task RenewLockAsync(Guid id) =>
        _sender.Send(new RenewCitationLockCommand(id));

    public Task ReleaseLockAsync(Guid id) =>
        _sender.Send(new ReleaseCitationLockCommand(id));

    public Task SoftDeleteAsync(Guid id) =>
        _sender.Send(new SoftDeleteCitationCommand(id));

    public Task RestoreAsync(Guid id) =>
        _sender.Send(new RestoreCitationCommand(id));
}
