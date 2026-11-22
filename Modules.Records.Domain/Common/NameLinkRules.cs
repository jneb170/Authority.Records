using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>Checks shared by every record whose link to the Master Name Index can be moved.</summary>
internal static class NameLinkRules
{
    public static void EnsureMove(Guid? currentNameId, Guid fromNameId, Guid toNameId, string recordDescription)
    {
        if (toNameId == Guid.Empty)
            throw new DomainException("name.link.target", "Choose the name to move the link to.");
        if (toNameId == fromNameId)
            throw new DomainException("name.link.same", $"The {recordDescription} already points at that name.");
        if (currentNameId != fromNameId)
            throw new DomainException("name.link.stale",
                $"The {recordDescription} no longer points at that name. Reload it and try again.");
    }
}
