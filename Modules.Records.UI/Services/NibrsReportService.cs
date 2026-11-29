using MediatR;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.UI.Services;

public sealed class NibrsReportService(ISender sender) : INibrsReportService
{
    public Task RecordAcceptanceAsync(NibrsReportSourceKind sourceKind, Guid sourceId, string expectedFingerprint, DateOnly acceptedOn, string? reference) =>
        sender.Send(new RecordNibrsAcceptanceCommand(sourceKind, sourceId, expectedFingerprint, acceptedOn, reference));

    public Task RecordDeletionAsync(NibrsReportSourceKind sourceKind, Guid sourceId, DateOnly deletedOn) =>
        sender.Send(new RecordNibrsDeletionCommand(sourceKind, sourceId, deletedOn));
}
