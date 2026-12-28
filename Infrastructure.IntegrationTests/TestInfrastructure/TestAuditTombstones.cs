using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>What a test database built from the model lacks of the migrations' for emptying audit entries (roadmap 1.20 PR 9).</summary>
internal static class TestAuditTombstones
{
    /// <summary>The function, on PostgreSQL; on SQLite there is none, and a database the migrations build gets it from them.</summary>
    public static void CreateFunction(AppDbContext db)
    {
        if (!db.Database.IsNpgsql() || db.Database.GetAppliedMigrations().Any())
            return;
        // As a migration runs it: the text holds braces, which ExecuteSqlRaw would read as parameters.
        var command = db.GetService<IRawSqlCommandBuilder>().Build(AuditTombstoneFunction.Create());
        db.Database.OpenConnection();
        try
        {
            command.ExecuteNonQuery(new RelationalCommandParameterObject(db.GetService<IRelationalConnection>(), null, null, db, null));
        }
        finally
        {
            db.Database.CloseConnection();
        }
    }
}
