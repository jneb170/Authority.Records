using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.History;
using Shared.Infrastructure.Audit.Values;

namespace Shared.Infrastructure.Persistence;

/// <summary>The past values of index records (roadmap 1.29), in a file of their own for the reason <c>AppDbContext.ChangedValues.cs</c> gives.</summary>
public partial class AppDbContext
{
    public DbSet<IndexFact> IndexFacts => Set<IndexFact>();

    // Read only to the application: the save below is what writes it.
    IQueryable<IndexFact> IApplicationDbContext.IndexFacts => IndexFacts;

    internal DbSet<IndexFactState> IndexFactStates => Set<IndexFactState>();

    IQueryable<IndexFactState> IApplicationDbContext.IndexFactStates => IndexFactStates;

    Task IApplicationDbContext.CopyOldDescriptionsAsync(Guid jurisdictionId, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken) =>
        NameDescriptorCopy.CopyBeforeAChangeAsync(this, jurisdictionId, nameIds, cancellationToken);

    private readonly List<IndexFact> _factsWritten = [];

    private Task KeepIndexHistoryAsync(CancellationToken cancellationToken) =>
        // What a court order takes away or puts back is no change of the person, and no fact may tell of it (D15).
        KeepsNoValues || RecordValueCapture.IsSuppressed
            ? Task.CompletedTask
            : IndexFactCapture.ApplyAsync(this, _factsWritten, TryGetCurrentUserId(), TryGetActorAgencyId(), cancellationToken);
}
