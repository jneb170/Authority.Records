using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Roadmap 1.6D: PostgreSQL enforces the length of a text column, which SQLite never did. An account's name has no
/// limit, and a change row's copy of it has one, so the row cuts the name rather than have every audited save by that
/// user refused.
/// </summary>
public sealed class AuditLogReadModelTests
{
    [Fact]
    public void AChangeRow_CutsAUserNameLongerThanItsColumn()
    {
        var row = Create(new string('n', 300));

        Assert.Equal(256, row.UserDisplayName!.Length);
        Assert.EndsWith("…", row.UserDisplayName);
    }

    [Fact]
    public void AChangeRow_KeepsAUserNameThatFits()
    {
        Assert.Equal(new string('n', 256), Create(new string('n', 256)).UserDisplayName);
        Assert.Null(Create(null).UserDisplayName);
    }

    private static AuditLogReadModel Create(string? userDisplayName) => AuditLogReadModel.Create(
        id: Guid.NewGuid(),
        eventId: Guid.NewGuid(),
        eventType: "IncidentUpdated",
        severity: "Information",
        occurredOnUtc: DateTime.UtcNow,
        jurisdictionId: Guid.NewGuid(),
        aggregateId: Guid.NewGuid(),
        aggregateVersion: 1,
        recordType: "Incident",
        actionType: "Updated",
        userId: Guid.NewGuid(),
        message: "Incident updated.",
        payload: "{}",
        userDisplayName: userDisplayName);
}
