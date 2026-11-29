using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Commands.AssessCaseSolvability;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Cases.Commands.ChangeCaseTask;
using Modules.Records.Application.Cases.Commands.CompleteCaseTask;
using Modules.Records.Application.Cases.Commands.ChangeCaseStatus;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.ReopenCase;
using Modules.Records.Application.Cases.Commands.ScreenInCase;
using Modules.Records.Application.Cases.Commands.ScreenOutCase;
using Modules.Records.Application.Cases.Commands.StrikeCaseActivity;
using Modules.Records.Application.Cases.Commands.SuspendCase;
using Modules.Records.Application.Cases.Commands.UnassignCase;
using Modules.Records.Application.Cases.Commands.ApproveCaseClosure;
using Modules.Records.Application.Cases.Commands.RequestCaseClosure;
using Modules.Records.Application.Cases.Commands.RequestCaseSuspension;
using Modules.Records.Application.Cases.Commands.ReturnCaseClosure;
using Modules.Records.Application.Cases.Commands.WithdrawCaseClosureRequest;
using Modules.Records.Application.Cases.Commands.DiscardCaseFiling;
using Modules.Records.Application.Cases.Commands.DiscloseToProsecutor;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.RecordFilingDecision;
using Modules.Records.Application.Cases.Commands.SetFilingCaseNumber;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Commands.UpdateCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Cases.Queries.GetCaseAssignees;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

public interface ICaseService
{
    Task<CaseDetailDto?> GetByIncidentAsync(long incidentRecordNumber);
    Task<IReadOnlyList<CaseListItemDto>> GetQueueAsync(CaseQueue queue, Guid? investigatorUserId = null, string? search = null);
    Task<CaseQueueCountsDto> GetCountsAsync();
    Task<IReadOnlyList<CaseloadRowDto>> GetCaseloadAsync();
    Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync();

    Task<Guid> OpenAsync(Guid incidentId);
    Task AssignAsync(Guid caseId, Guid investigatorUserId, Guid? unitId, string? reason);
    Task UnassignAsync(Guid caseId, string reason);
    Task ChangeStatusAsync(Guid caseId, CaseStatus status, string? reason);
    Task SuspendAsync(Guid caseId, string suspensionReason, string reason);
    /// <param name="exceptionalClearance">With "Cleared by exceptional means": the NIBRS reason, date and the four conditions confirmed.</param>
    Task CloseAsync(Guid caseId, string disposition, string reason, CaseClearanceInput? exceptionalClearance = null);
    Task ReopenAsync(Guid caseId, string reason);
    Task<Guid> RequestSuspensionAsync(Guid caseId, string suspensionReason, string reason);
    /// <param name="exceptionalClearance">As for <see cref="CloseAsync"/>: what the approver approves.</param>
    Task<Guid> RequestClosureAsync(Guid caseId, string disposition, string reason, CaseClearanceInput? exceptionalClearance = null);
    /// <param name="requestId">The request shown on the page: refused when another is waiting now.</param>
    Task ApproveClosureAsync(Guid caseId, string? note, Guid? requestId = null);
    /// <param name="requestId">The request shown on the page: refused when another is waiting now.</param>
    Task ReturnClosureAsync(Guid caseId, string note, Guid? requestId = null);
    Task WithdrawClosureRequestAsync(Guid caseId);

    Task<Guid> LogActivityAsync(Guid caseId, string typeCode, DateTime performedOnUtc, string summary, Guid? narrativeId);
    Task StrikeActivityAsync(Guid activityId, string reason);

    Task<IReadOnlyList<CaseTaskListItemDto>> GetMyTasksAsync();
    Task<Guid> AssignTaskAsync(Guid caseId, string typeCode, string instructions, Guid assigneeUserId, DateOnly dueOn);
    Task ChangeTaskAsync(Guid taskId, Guid assigneeUserId, DateOnly dueOn);
    Task<Guid> CompleteTaskAsync(Guid taskId, DateTime performedOnUtc, string summary, Guid? narrativeId);
    Task CancelTaskAsync(Guid taskId, string reason);

    Task<Guid> AssessSolvabilityAsync(Guid caseId, IReadOnlyList<string> presentFactors);
    Task ScreenInAsync(Guid caseId, Guid? unitId, Guid? investigatorUserId, string? reason);
    Task ScreenOutAsync(Guid caseId, string declineReason, string explanation, string? victimNotifiedBy);

    Task<CaseFilingsDto?> GetFilingsAsync(Guid caseId);
    Task<Guid> StartFilingAsync(StartCaseFilingCommand command);
    Task UpdateFilingAsync(UpdateCaseFilingCommand command);
    Task DiscardFilingAsync(Guid filingId);
    Task<int> FileAsync(Guid filingId, string method, bool certified, string? prosecutorCaseNumber);
    Task<int> DiscloseAsync(Guid filingId, bool certified);
    Task RecordFilingDecisionAsync(RecordFilingDecisionCommand command);
    Task SetFilingCaseNumberAsync(Guid filingId, string? prosecutorCaseNumber);
    Task<FilingPacket> ExportFilingPacketAsync(Guid filingId, int? disclosureNumber);
}

/// <summary>Thin wrapper over the case commands and queries.</summary>
public sealed class CaseService(ISender sender) : ICaseService
{
    public Task<CaseDetailDto?> GetByIncidentAsync(long incidentRecordNumber) =>
        sender.Send(new GetCaseByIncidentQuery(incidentRecordNumber));

    public Task<IReadOnlyList<CaseListItemDto>> GetQueueAsync(CaseQueue queue, Guid? investigatorUserId = null, string? search = null) =>
        sender.Send(new GetCasesQuery(queue, investigatorUserId, search));

    public Task<CaseQueueCountsDto> GetCountsAsync() => sender.Send(new GetCaseQueueCountsQuery());

    public Task<IReadOnlyList<CaseloadRowDto>> GetCaseloadAsync() => sender.Send(new GetCaseloadQuery());

    public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync() => sender.Send(new GetCaseAssigneesQuery());

    public Task<Guid> OpenAsync(Guid incidentId) => sender.Send(new OpenCaseCommand(incidentId));

    public Task AssignAsync(Guid caseId, Guid investigatorUserId, Guid? unitId, string? reason) =>
        sender.Send(new AssignCaseCommand(caseId, investigatorUserId, unitId, reason));

    public Task UnassignAsync(Guid caseId, string reason) => sender.Send(new UnassignCaseCommand(caseId, reason));

    public Task ChangeStatusAsync(Guid caseId, CaseStatus status, string? reason) =>
        sender.Send(new ChangeCaseStatusCommand(caseId, status, reason));

    public Task SuspendAsync(Guid caseId, string suspensionReason, string reason) =>
        sender.Send(new SuspendCaseCommand(caseId, suspensionReason, reason));

    public Task CloseAsync(Guid caseId, string disposition, string reason, CaseClearanceInput? exceptionalClearance = null) =>
        sender.Send(new CloseCaseCommand(caseId, disposition, reason, exceptionalClearance));

    public Task ReopenAsync(Guid caseId, string reason) => sender.Send(new ReopenCaseCommand(caseId, reason));

    public Task<Guid> RequestSuspensionAsync(Guid caseId, string suspensionReason, string reason) =>
        sender.Send(new RequestCaseSuspensionCommand(caseId, suspensionReason, reason));

    public Task<Guid> RequestClosureAsync(Guid caseId, string disposition, string reason, CaseClearanceInput? exceptionalClearance = null) =>
        sender.Send(new RequestCaseClosureCommand(caseId, disposition, reason, exceptionalClearance));

    public Task ApproveClosureAsync(Guid caseId, string? note, Guid? requestId = null) => sender.Send(new ApproveCaseClosureCommand(caseId, note, requestId));

    public Task ReturnClosureAsync(Guid caseId, string note, Guid? requestId = null) => sender.Send(new ReturnCaseClosureCommand(caseId, note, requestId));

    public Task WithdrawClosureRequestAsync(Guid caseId) => sender.Send(new WithdrawCaseClosureRequestCommand(caseId));

    public Task<Guid> LogActivityAsync(Guid caseId, string typeCode, DateTime performedOnUtc, string summary, Guid? narrativeId) =>
        sender.Send(new LogCaseActivityCommand(caseId, typeCode, performedOnUtc, summary, narrativeId));

    public Task StrikeActivityAsync(Guid activityId, string reason) =>
        sender.Send(new StrikeCaseActivityCommand(activityId, reason));

    public Task<IReadOnlyList<CaseTaskListItemDto>> GetMyTasksAsync() => sender.Send(new GetMyCaseTasksQuery());

    public Task<Guid> AssignTaskAsync(Guid caseId, string typeCode, string instructions, Guid assigneeUserId, DateOnly dueOn) =>
        sender.Send(new AssignCaseTaskCommand(caseId, typeCode, instructions, assigneeUserId, dueOn));

    public Task ChangeTaskAsync(Guid taskId, Guid assigneeUserId, DateOnly dueOn) =>
        sender.Send(new ChangeCaseTaskCommand(taskId, assigneeUserId, dueOn));

    public Task<Guid> CompleteTaskAsync(Guid taskId, DateTime performedOnUtc, string summary, Guid? narrativeId) =>
        sender.Send(new CompleteCaseTaskCommand(taskId, performedOnUtc, summary, narrativeId));

    public Task CancelTaskAsync(Guid taskId, string reason) => sender.Send(new CancelCaseTaskCommand(taskId, reason));

    public Task<Guid> AssessSolvabilityAsync(Guid caseId, IReadOnlyList<string> presentFactors) =>
        sender.Send(new AssessCaseSolvabilityCommand(caseId, presentFactors));

    public Task ScreenInAsync(Guid caseId, Guid? unitId, Guid? investigatorUserId, string? reason) =>
        sender.Send(new ScreenInCaseCommand(caseId, unitId, investigatorUserId, reason));

    public Task ScreenOutAsync(Guid caseId, string declineReason, string explanation, string? victimNotifiedBy) =>
        sender.Send(new ScreenOutCaseCommand(caseId, declineReason, explanation, string.IsNullOrEmpty(victimNotifiedBy) ? null : victimNotifiedBy));

    public Task<CaseFilingsDto?> GetFilingsAsync(Guid caseId) => sender.Send(new GetCaseFilingsQuery(caseId));

    public Task<Guid> StartFilingAsync(StartCaseFilingCommand command) => sender.Send(command);

    public Task UpdateFilingAsync(UpdateCaseFilingCommand command) => sender.Send(command);

    public Task DiscardFilingAsync(Guid filingId) => sender.Send(new DiscardCaseFilingCommand(filingId));

    public Task<int> FileAsync(Guid filingId, string method, bool certified, string? prosecutorCaseNumber) =>
        sender.Send(new FileCaseCommand(filingId, method, certified, prosecutorCaseNumber));

    public Task<int> DiscloseAsync(Guid filingId, bool certified) => sender.Send(new DiscloseToProsecutorCommand(filingId, certified));

    public Task RecordFilingDecisionAsync(RecordFilingDecisionCommand command) => sender.Send(command);

    public Task SetFilingCaseNumberAsync(Guid filingId, string? prosecutorCaseNumber) =>
        sender.Send(new SetFilingCaseNumberCommand(filingId, prosecutorCaseNumber));

    public Task<FilingPacket> ExportFilingPacketAsync(Guid filingId, int? disclosureNumber) =>
        sender.Send(new ExportFilingPacketCommand(filingId, disclosureNumber));
}

public static class UiErrors
{
    /// <summary>A message fit for the page: validation failures as plain sentences, otherwise the exception's message.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        ValidationException v when v.Errors.Any() => string.Join(" ", v.Errors.Select(e => e.ErrorMessage).Distinct()),
        _ => ex.Message,
    };
}
