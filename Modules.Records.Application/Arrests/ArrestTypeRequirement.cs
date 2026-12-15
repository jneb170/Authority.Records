using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests;

/// <summary>
/// The agency's rule that an arrest has a type (its <see cref="PicklistTypes.ArrestType"/> picklist setting). An arrest
/// that is not yet final may lack one, and the readiness checklist says so; finalizing an open arrest or closing one needs
/// one (a closed arrest, which cannot be locked to add it, is still finalized), and so does
/// a save of a final arrest (usability item 7, "warn, don't block, on drafts").
/// </summary>
internal static class ArrestTypeRequirement
{
    /// <summary>The refusal of finalizing an arrest that has no type where the agency requires one.</summary>
    public const string FinalizeCode = "arrest.finalize.type-required";

    /// <summary>The refusal of closing an arrest that has no type where the agency requires one.</summary>
    public const string CloseCode = "arrest.close.type-required";

    /// <summary>Whether the agency requires an arrest type.</summary>
    public static Task<bool> IsRequiredAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.PicklistSettings.AsNoTracking()
            .AnyAsync(s => s.AgencyId == agencyId && s.PicklistType == PicklistTypes.ArrestType && s.IsRequired, cancellationToken);

    /// <summary>
    /// Refuses <paramref name="code"/>'s step (finalizing or closing, named by <paramref name="doing"/>) on an arrest that
    /// has no type where the agency requires one.
    /// </summary>
    public static async Task EnsureAsync(IApplicationDbContext db, Arrest arrest, string code, string doing, CancellationToken cancellationToken)
    {
        if (arrest.ArrestTypeId is null && await IsRequiredAsync(db, arrest.AgencyId, cancellationToken))
            throw new DomainException(code, $"Choose the arrest type before {doing} the arrest. Your agency requires one.");
    }
}
