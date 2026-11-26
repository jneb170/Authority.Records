using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Queries.GetMugshotContent;

/// <summary>
/// Opens a mugshot's image for streaming. Returns null when the mugshot does not exist,
/// is soft-deleted, belongs to another tenant (query filters), or its file is missing.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Mugshot, SubjectKey = nameof(MugshotId))]
public sealed record GetMugshotContentQuery(Guid MugshotId) : IRequest<MugshotContent?>;

/// <summary>
/// An open mugshot image. The caller owns <see cref="Content"/> and must dispose it; disposing this disposes it, which
/// is how a read refused after the file was opened (its audit row could not be written, roadmap 1.4) releases it.
/// </summary>
public sealed record MugshotContent(Stream Content, string ContentType) : IDisposable, IAsyncDisposable
{
    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}
