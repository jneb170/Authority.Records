using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Carries out the disposal of expired field contacts (roadmap 1.17, D20): the only code that takes away what a contact says, everywhere it is
/// kept. It decides nothing: that each contact is expired, and that the disposal is confirmed, is its one caller's to have checked, in the
/// transaction it opens.
/// </summary>
public interface IFieldContactRemoval
{
    /// <summary>
    /// Opens the transaction and holds the contacts against every other writer, and with them the deleted reports they are tied to: a hold
    /// placed, or a report restored, at the same moment is seen by what the caller reads next, or fails on what this wrote. Disposed without
    /// <see cref="IFieldContactRemovalRun.CommitAsync"/>, everything is undone.
    /// </summary>
    /// <param name="db">The handler's context, on which the checks, the removal and the disposal's own save all run.</param>
    Task<IFieldContactRemovalRun> BeginAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken);
}

/// <summary>One disposal being carried out.</summary>
public interface IFieldContactRemovalRun : IAsyncDisposable
{
    /// <summary>
    /// Empties <paramref name="contacts"/>, read from the caller's context after it was opened, and removes what other tables keep of them;
    /// writes again which of the people on them are found by whom; and takes them out of the audit log. The caller then saves the disposal.
    /// </summary>
    Task RemoveAsync(IReadOnlyCollection<FieldContact> contacts, TimeZoneInfo agencyZone, DateTime nowUtc, CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);
}
