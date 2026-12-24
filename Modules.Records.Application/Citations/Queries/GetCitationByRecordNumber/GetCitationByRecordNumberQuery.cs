using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;

[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(RecordNumber), OpensRecord = true)]
public sealed record GetCitationByRecordNumberQuery(long RecordNumber) : IRequest<CitationDto?>
{
    /// <summary>The addresses copied with the defendant as recorded, with no protected person's name left out (<c>CopiedAddressWords</c>). Set only from this assembly.</summary>
    internal bool AsRecorded { get; init; }

    /// <summary>
    /// For the Texas citation form, which gives a place's words as recorded whoever prints it, as it does the citation's location
    /// (<c>GetLocationByIdQuery.ForCitationForm</c>). Never for a screen.
    /// </summary>
    public static GetCitationByRecordNumberQuery ForCitationForm(long recordNumber) => new(recordNumber) { AsRecorded = true };
}
