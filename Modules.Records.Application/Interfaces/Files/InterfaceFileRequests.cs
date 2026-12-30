using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Files;

// Files a signed-in person uploads to a connection (roadmap 1G.0 PR 5a, "Inbound, step by step" step 1): the daily import to a
// live connection takes interface.review, a file for a connection in test takes interface.configure. The file is read whole,
// checked and split before anything is stored; each item becomes a message of one batch, which the inbound worker processes.
// Both uploads are audited as administration, so always recorded, by size: a call an import adds raises no event of its own.

/// <summary>A live connection a file can be imported to, and what the file may be.</summary>
public sealed record InterfaceFileConnectionDto(Guid Id, string Name, string ConnectorName, int MaxBytes, int MaxItems);

/// <summary>An uploaded file, stored to be processed: its batch, and how many items it held.</summary>
public sealed record InterfaceFileReceiptDto(Guid BatchId, int Items);

/// <summary>How many messages of a batch ended one way. <paramref name="HeldCause"/> says why, for those held.</summary>
public sealed record InterfaceBatchCountDto(InterfaceMessageOutcome Outcome, InterfaceHeldCause? HeldCause, int Messages);

/// <summary>What has become of an uploaded file so far. <paramref name="Finished"/> once none of its messages is waiting.</summary>
/// <param name="Acceptance">What of it is accepted automatically, and the count that waits to be confirmed (PR 23, A28); null where the engine considers nothing of it.</param>
public sealed record InterfaceBatchDto(
    Guid BatchId, Guid ConnectionId, string ConnectionName, bool TestMode, DateTime ReceivedUtc, string UploadedBy, int Messages, bool Finished,
    IReadOnlyList<InterfaceBatchCountDto> Counts, InterfaceAcceptanceBatchDto? Acceptance = null);

/// <summary>The agency's live connections a file can be uploaded to, for the daily import.</summary>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceFileConnectionsQuery : IRequest<IReadOnlyList<InterfaceFileConnectionDto>>;

/// <summary>Imports a file to a live connection: the daily import. Refused for a connection that is not live.</summary>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Admin)]
public sealed record ImportInterfaceFileCommand(
    Guid ConnectionId,
    [property: AuditRedact(AuditMask.Omit)] byte[] Content) : IRequest<InterfaceFileReceiptDto>, IExemptFromDemoWriteSizeLimit
{
    /// <summary>The file by size only: never its content.</summary>
    public override string ToString() => $"File for connection {ConnectionId} ({Content?.Length ?? 0} bytes)";
}

/// <summary>Uploads a file to a connection in test (D4): each item is mapped and ends as tested or held, and adds nothing.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record TestInterfaceFileCommand(
    Guid ConnectionId,
    [property: AuditRedact(AuditMask.Omit)] byte[] Content) : IRequest<InterfaceFileReceiptDto>, IExemptFromDemoWriteSizeLimit
{
    /// <summary>The file by size only: never its content.</summary>
    public override string ToString() => $"Test file for connection {ConnectionId} ({Content?.Length ?? 0} bytes)";
}

/// <summary>What has become of an uploaded file: counts by outcome, never what its items hold. Null when the agency has no such batch.</summary>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceBatchQuery(Guid BatchId) : IRequest<InterfaceBatchDto?>;

/// <summary>
/// The same for a file uploaded to a connection in test, for whoever may upload one: someone who sets connections up and does
/// not review what live ones bring. Null for a live connection's file too.
/// </summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceTestBatchQuery(Guid BatchId) : IRequest<InterfaceBatchDto?>;

public sealed class ImportInterfaceFileValidator : AbstractValidator<ImportInterfaceFileCommand>
{
    public ImportInterfaceFileValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Content).Cascade(CascadeMode.Stop).NotNull().Must(c => c.Length > 0).WithMessage(InterfaceFileRules.Empty);
    }
}

public sealed class TestInterfaceFileValidator : AbstractValidator<TestInterfaceFileCommand>
{
    public TestInterfaceFileValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Content).Cascade(CascadeMode.Stop).NotNull().Must(c => c.Length > 0).WithMessage(InterfaceFileRules.Empty);
    }
}

/// <summary>What the two uploads share: the connection, the file's checks and the store.</summary>
internal static class InterfaceFileRules
{
    public const string Empty = "The file is empty.";

    /// <summary>
    /// The most a file's items may come to once split. Each item is stored with its fields' names (<see cref="InterfaceFileItem"/>),
    /// which a CSV holds once, so a small file of many wide and nearly empty rows would otherwise be hundreds of times its size in
    /// memory and in the store. Four times the largest file: a real day's calls, 5,000 of them with 200 fields each, are within it.
    /// </summary>
    public const long MaxSplitBytes = 4L * InterfaceMessage.MaxContentBytes;

    /// <summary>
    /// Checks and splits the file and stores its items as one batch on the agency's connection, which must be in
    /// <paramref name="status"/>. The connection is found through the agency's own filters before the file is looked at or
    /// anything is stored: another agency's is not found.
    /// </summary>
    public static async Task<InterfaceFileReceiptDto> ReceiveAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
        IFieldProtector protector, TimeProvider clock, Guid connectionId, byte[] content, InterfaceConnectionStatus status,
        CancellationToken cancellationToken)
    {
        // A day's file is thousands of records, and the demo counts a visitor's records one at a time.
        if (currentUser.IsDemoUser)
            throw new DomainException("interface.file.demo", "The demo takes no file uploads to a connection.");

        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, connectionId, cancellationToken);
        if (connection.Status != status)
            throw new DomainException("interface.file.status", status == InterfaceConnectionStatus.Live
                ? "A file is imported to a live connection, and this one is not live."
                : "A test file is uploaded to a connection in test, and this one is not in test.");
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        if (InterfaceConnectionRules.RequireConnector(registry, connection, settings.State) is not IInterfaceFileImporter importer)
            throw new DomainException("interface.file.connector", "This connection's connector takes no uploaded file.");
        if (content.Length > importer.FileLimits.MaxBytes)
            throw new DomainException("interface.file.size", $"A file is at most {importer.FileLimits.MaxBytes / 1024 / 1024} MB.");

        var reading = importer.ReadFile(content);
        if (!reading.Readable)
            throw new DomainException("interface.file.unreadable", "The file cannot be read: " + reading.UnreadableReason);
        if (reading.Items.Count == 0)
            throw new DomainException("interface.file.empty", "The file holds no items.");

        var type = importer.Descriptor.MessageTypes.Single(t => t.Direction == InterfaceDirection.Inbound);
        var receipt = await InterfaceMessageStore.ReceiveBatchAsync(
            db, protector, registry, connection, type, Split(reading.Items),
            InterfaceHandedInBy.Person(tenant.GetUserId()), clock.GetUtcNow().UtcDateTime, cancellationToken);
        return new InterfaceFileReceiptDto(receipt.BatchId, receipt.Messages);
    }

    /// <summary>Each item as its message stores it, counted as it is made: a file over the limit is refused before the rest is.</summary>
    private static List<ReadOnlyMemory<byte>> Split(IReadOnlyList<InterfaceReadItem> items)
    {
        var contents = new List<ReadOnlyMemory<byte>>(items.Count);
        var total = 0L;
        foreach (var item in items)
        {
            var content = InterfaceFileItem.ToContent(item);
            total += content.Length;
            if (total > MaxSplitBytes)
                throw new DomainException("interface.file.size",
                    "The file holds too much once each item is stored with the names of its fields: send a shorter period, or fewer fields.");
            contents.Add(content);
        }
        return contents;
    }
}

public sealed class ImportInterfaceFileHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
    IFieldProtector protector, TimeProvider clock) : IRequestHandler<ImportInterfaceFileCommand, InterfaceFileReceiptDto>
{
    public Task<InterfaceFileReceiptDto> Handle(ImportInterfaceFileCommand request, CancellationToken cancellationToken) =>
        InterfaceFileRules.ReceiveAsync(db, tenant, currentUser, registry, protector, clock, request.ConnectionId, request.Content,
            InterfaceConnectionStatus.Live, cancellationToken);
}

public sealed class TestInterfaceFileHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
    IFieldProtector protector, TimeProvider clock) : IRequestHandler<TestInterfaceFileCommand, InterfaceFileReceiptDto>
{
    public Task<InterfaceFileReceiptDto> Handle(TestInterfaceFileCommand request, CancellationToken cancellationToken) =>
        InterfaceFileRules.ReceiveAsync(db, tenant, currentUser, registry, protector, clock, request.ConnectionId, request.Content,
            InterfaceConnectionStatus.Test, cancellationToken);
}

public sealed class GetInterfaceFileConnectionsHandler(IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry)
    : IRequestHandler<GetInterfaceFileConnectionsQuery, IReadOnlyList<InterfaceFileConnectionDto>>
{
    public async Task<IReadOnlyList<InterfaceFileConnectionDto>> Handle(GetInterfaceFileConnectionsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var state = (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).State;
        var live = await db.InterfaceConnections.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Status == InterfaceConnectionStatus.Live)
            .OrderBy(c => c.Name).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.ConnectorKey })
            .ToListAsync(cancellationToken);
        return live
            .Select(c => (c.Id, c.Name, Importer: InterfaceConnectionRules.Available(registry, c.ConnectorKey, state) as IInterfaceFileImporter))
            .Where(c => c.Importer is not null)
            .Select(c => new InterfaceFileConnectionDto(c.Id, c.Name, c.Importer!.Descriptor.Name, c.Importer.FileLimits.MaxBytes, c.Importer.FileLimits.MaxItems))
            .ToList();
    }
}

public sealed class GetInterfaceBatchHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, ICurrentUserContext currentUser)
    : IRequestHandler<GetInterfaceBatchQuery, InterfaceBatchDto?>, IRequestHandler<GetInterfaceTestBatchQuery, InterfaceBatchDto?>
{
    public Task<InterfaceBatchDto?> Handle(GetInterfaceBatchQuery request, CancellationToken cancellationToken) =>
        ReadAsync(request.BatchId, testOnly: false, cancellationToken);

    public Task<InterfaceBatchDto?> Handle(GetInterfaceTestBatchQuery request, CancellationToken cancellationToken) =>
        ReadAsync(request.BatchId, testOnly: true, cancellationToken);

    private async Task<InterfaceBatchDto?> ReadAsync(Guid batchId, bool testOnly, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var messages = db.InterfaceMessages.AsNoTracking()
            .Where(m => m.AgencyId == agencyId && m.BatchId == batchId && (m.TestMode || !testOnly));
        var first = await messages.OrderBy(m => m.BatchPosition)
            .Select(m => new { m.ConnectionId, m.TestMode, m.ReceivedUtc, m.ReceivedByUserId }).FirstOrDefaultAsync(cancellationToken);
        if (first is null)
            return null;
        var counts = await messages.GroupBy(m => new { m.Outcome, m.HeldCause })
            .Select(g => new { g.Key.Outcome, g.Key.HeldCause, Messages = g.Count() })
            .ToListAsync(cancellationToken);
        var connection = await db.InterfaceConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == first.ConnectionId && c.AgencyId == agencyId, cancellationToken);
        var acceptance = first.TestMode || connection is null
            ? null
            : await db.InterfaceAcceptanceBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId && b.AgencyId == agencyId, cancellationToken);
        return new InterfaceBatchDto(
            batchId, first.ConnectionId, connection?.Name ?? string.Empty, first.TestMode, first.ReceivedUtc,
            first.ReceivedByUserId is { } by ? await users.GetDisplayNameAsync(by, cancellationToken) ?? "A former user" : "A connected system",
            counts.Sum(c => c.Messages),
            counts.All(c => c.Outcome != InterfaceMessageOutcome.Waiting),
            counts.OrderBy(c => c.Outcome).ThenBy(c => c.HeldCause)
                .Select(c => new InterfaceBatchCountDto(c.Outcome, c.HeldCause == InterfaceHeldCause.None ? null : c.HeldCause, c.Messages)).ToList(),
            acceptance is null ? null : (await AcceptanceBatches.ReadAsync(db, connection!, [acceptance], users, currentUser, cancellationToken))[0]);
    }
}
