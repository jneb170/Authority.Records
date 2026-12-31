using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// An <see cref="ISender"/> for the audit viewer's tests (roadmap 1.4 PR 6c): keeps every request sent and answers each with
/// <see cref="Answer"/>, which may throw as the pipeline would.
/// </summary>
internal sealed class AuditSender : ISender
{
    public List<object> Sent { get; } = [];

    public Func<object, object?> Answer { get; set; } = request => throw new NotSupportedException(request.GetType().Name);

    public IEnumerable<T> SentOf<T>() => Sent.OfType<T>();

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        Sent.Add(request);
        try
        {
            return Task.FromResult((TResponse)Answer(request)!);
        }
        catch (Exception ex)
        {
            return Task.FromException<TResponse>(ex);
        }
    }

    public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
        => throw new NotSupportedException();

    public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
}

/// <summary>A user holding exactly <see cref="Permissions"/>.</summary>
internal sealed class AuditUser : ICurrentUserContext
{
    public IReadOnlyCollection<string> Permissions { get; set; } = [];
    public bool IsInRole(string roleName) => false;
    public bool IsDemoUser => false;
    public bool HasPermission(string permission) => Permissions.Contains(permission);
}

/// <summary>Audit statuses as <c>GetAuditStatusQuery</c> answers them.</summary>
internal static class AuditStatuses
{
    public static readonly DateTime Checked = new(2026, 12, 9, 7, 0, 0, DateTimeKind.Utc);

    public static AuditAlertView Alert(string description = "An audit write failed", bool acknowledgeable = true, string? detail = null) =>
        new(Guid.NewGuid(), "WriteFailed", description, "access:j:a", "the agency's access log", null, detail,
            Checked.AddHours(-2), Checked.AddHours(-1), 2, acknowledgeable, RecordAltered: false);

    public static AuditStatusView Status(params AuditAlertView[] alerts) => new(
        alerts.Length == 0,
        Checked,
        Checked.AddHours(-6),
        [new AuditLogStatus("access:j:a", "the agency's access log", Guid.Empty, Guid.Empty, alerts.Length == 0,
            120, Checked.AddMinutes(-1), 118, Checked.AddHours(-6), Checked.AddDays(-2), null, [], [])],
        [new AuditSharedLogStatus("The jurisdiction's change log", true)],
        alerts,
        ShowsEntryNumbers: true);
}
