using System.Text;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Roadmap 1.6D: PostgreSQL enforces the length of a text column, which SQLite never did. A change row is saved with
/// the change it describes, so the row cuts each value to its column (a message that quotes a setting's value or a
/// typed reason, an account's name, which has no limit) rather than have the user's save refused.
/// </summary>
public sealed class AuditLogReadModelTests
{
    [Fact]
    public void AChangeRow_CutsAUserNameLongerThanItsColumn()
    {
        var row = Create(userDisplayName: new string('n', 300));

        Assert.Equal(256, row.UserDisplayName!.Length);
        Assert.EndsWith("…", row.UserDisplayName);
    }

    [Fact]
    public void AChangeRow_KeepsAUserNameThatFits()
    {
        Assert.Equal(new string('n', 256), Create(userDisplayName: new string('n', 256)).UserDisplayName);
        Assert.Null(Create(userDisplayName: null).UserDisplayName);
    }

    [Fact]
    public void AChangeRow_CutsAMessageATypeAndAnActionLongerThanTheirColumns()
    {
        var row = Create(message: new string('m', 900), recordType: new string('r', 70), actionType: new string('a', 70));

        Assert.Equal(512, row.Message.Length);
        Assert.EndsWith("…", row.Message);
        Assert.Equal(64, row.RecordType.Length);
        Assert.Equal(64, row.ActionType.Length);
    }

    [Fact]
    public void AChangeRow_KeepsAMessageThatFits()
    {
        Assert.Equal(new string('m', 512), Create(message: new string('m', 512)).Message);
    }

    [Fact]
    public void ACut_NeverLeavesHalfACharacter()
    {
        // The emoji's two UTF-16 units sit at positions 510 and 511, where a plain cut at 511 would keep only the first.
        var row = Create(message: new string('m', 510) + "🚓" + new string('m', 100));

        Assert.True(row.Message.Length <= 512);
        Assert.EndsWith("…", row.Message);
        Assert.False(char.IsHighSurrogate(row.Message[^2]));
        // Npgsql encodes strictly, so half a character would throw on the way to the database.
        _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetBytes(row.Message);
    }

    private static AuditLogReadModel Create(
        string? userDisplayName = "Officer",
        string message = "Incident updated.",
        string recordType = "Incident",
        string actionType = "Updated") => AuditLogReadModel.Create(
        id: Guid.NewGuid(),
        eventId: Guid.NewGuid(),
        eventType: "IncidentUpdated",
        severity: "Information",
        occurredOnUtc: DateTime.UtcNow,
        jurisdictionId: Guid.NewGuid(),
        aggregateId: Guid.NewGuid(),
        aggregateVersion: 1,
        recordType: recordType,
        actionType: actionType,
        userId: Guid.NewGuid(),
        message: message,
        payload: "{}",
        userDisplayName: userDisplayName);
}
