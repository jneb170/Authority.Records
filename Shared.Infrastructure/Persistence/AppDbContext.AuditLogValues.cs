using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Records.Application.ReadModels;

namespace Shared.Infrastructure.Persistence;

public partial class AppDbContext
{
    /// <inheritdoc />
    public Task<List<string>> AuditLogValuesAsync(Expression<Func<AuditLogReadModel, string>> column, CancellationToken cancellationToken)
    {
        var log = Model.FindEntityType(typeof(AuditLogReadModel))!;
        var property = log.FindProperty(((MemberExpression)column.Body).Member.Name)!;
        // Both from the model, never text from outside.
        var sql = Database.GetService<ISqlGenerationHelper>();
        var (table, value) = (sql.DelimitIdentifier(log.GetTableName()!), sql.DelimitIdentifier(property.GetColumnName()));
        // The least value, then the least after it, until there is none: PostgreSQL has no other way to skip an index's equal entries.
#pragma warning disable EF1002
        return Database.SqlQueryRaw<string>(
                $"""
                WITH RECURSIVE held AS (
                    SELECT min({value}) AS "Value" FROM {table}
                    UNION ALL
                    SELECT (SELECT min({value}) FROM {table} WHERE {value} > held."Value") FROM held WHERE held."Value" IS NOT NULL)
                SELECT "Value" FROM held WHERE "Value" IS NOT NULL ORDER BY "Value"
                """)
            .ToListAsync(cancellationToken);
#pragma warning restore EF1002
    }
}
