using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Cases;

internal static class CaseTaskSave
{
    /// <summary>Saves a change to a task, turning a lost race (two people acting on it at once) into a message.</summary>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new InvalidOperationException("Someone else changed this task at the same time. Reload the case and try again.");
        }
    }
}
