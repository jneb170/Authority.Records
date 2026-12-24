using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Other requests, answered while the next one that takes an arrest or a citation off an incident has asked everything and not yet saved. Before its
/// save opens a transaction (one that unlinks either always does, to restamp who may see it), since the tests' one SQLite connection holds one at a time.
/// </summary>
internal sealed class SavesDuringAnUnlink : DbTransactionInterceptor
{
    public Func<Task>? Next { get; set; }

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        if (Next is { } saves && (eventData.Context!.ChangeTracker.Entries<IncidentArrestLink>().Any(e => e.State == EntityState.Deleted)
                || eventData.Context.ChangeTracker.Entries<IncidentCitationLink>().Any(e => e.State == EntityState.Deleted)))
        {
            Next = null;
            await saves();
        }
        return result;
    }
}
