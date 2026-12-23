using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common.Exceptions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// Writes the carried-out journal's intents, before the records' own commit (roadmap 1.20, A4): written only afterwards, a crash between the
/// two and a restore to before the order would bring back what was there with nothing knowing. If either home cannot be written, nothing happens.
/// </summary>
internal static class CourtOrderIntents
{
    /// <param name="entries">The entries, given the records database's epoch and the time.</param>
    /// <param name="undone">What did not happen when they cannot be written, for whoever carries the order out.</param>
    public static async Task WriteAsync(
        IServiceScopeFactory scopes, ICourtOrderJournalStore journal, ILogger logger, Guid orderId,
        Func<long, DateTime, IEnumerable<CourtOrderJournalEntry>> entries, string undone, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var epoch = await accounts.AuditEpochs.MaxAsync(e => (long?)e.Number, cancellationToken) ?? 0;
            var written = entries(epoch, DateTime.UtcNow).ToList();
            foreach (var entry in written)
                await journal.WriteIntentAsync(entry, cancellationToken);
            accounts.CourtOrderJournalEntries.AddRange(written);
            await accounts.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The carried-out journal could not be written, so court order {OrderId} was not carried out or lifted.", orderId);
            throw new DomainException("court-order.journal",
                $"The journal of carried-out orders could not be written, so {undone}. Tell whoever runs the system.");
        }
    }
}
