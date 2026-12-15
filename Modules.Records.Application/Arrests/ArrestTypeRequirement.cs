using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests;

/// <summary>
/// The agency's rule that an arrest has a type (its <see cref="PicklistTypes.ArrestType"/> picklist setting). An arrest
/// that is not yet final may lack one, and the readiness checklist says so; finalizing needs one, and so does a save of
/// a final arrest (usability item 7, "warn, don't block, on drafts").
/// </summary>
internal static class ArrestTypeRequirement
{
    /// <summary>The refusal of finalizing an arrest that has no type where the agency requires one.</summary>
    public const string FinalizeCode = "arrest.finalize.type-required";

    public const string FinalizeMessage = "Choose the arrest type before finalizing the arrest. Your agency requires one.";

    /// <summary>Whether the agency requires an arrest type.</summary>
    public static Task<bool> IsRequiredAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.PicklistSettings.AsNoTracking()
            .AnyAsync(s => s.AgencyId == agencyId && s.PicklistType == PicklistTypes.ArrestType && s.IsRequired, cancellationToken);
}
