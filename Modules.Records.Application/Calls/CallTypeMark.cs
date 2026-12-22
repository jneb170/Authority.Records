using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Calls;

/// <summary>
/// The call-type crosswalk is also the mark that keeps a call about a child to who sees juvenile records (roadmap 1G.0, D11),
/// and an answer takes effect at once, on the calls already held too. Hiding calls takes only what any crosswalk answer takes.
/// Opening them is another matter: an answer of "general" that would show calls the type now keeps back is refused unless the
/// person sees juvenile records themselves, so nobody opens to themselves, or to others, what they may not see.
/// </summary>
internal static class CallTypeMark
{
    public const string RefusedMessage =
        "Calls of this type are held now and shown only to those who see juvenile records. Showing them to everyone who reads calls "
        + "takes someone who sees juvenile records (restricted.juvenile).";

    /// <summary>Refuses the answer when it would open held calls and the person may not see juvenile records.</summary>
    /// <param name="match">Their value as the crosswalk matches it.</param>
    /// <param name="entry">The answer as it stands, or null when the value is not on the list.</param>
    /// <param name="ours">Our code, for a <c>MapTo</c> answer.</param>
    public static async Task EnsureMayAnswerAsync(
        IApplicationDbContext db, InterfaceConnection connection, string listKey, string match, InterfaceCrosswalkEntry? entry,
        InterfaceCrosswalkDisposition disposition, string? ours, CancellationToken cancellationToken)
    {
        static bool IsGeneral(InterfaceCrosswalkDisposition disposition, string? ours) =>
            disposition == InterfaceCrosswalkDisposition.MapTo && ours == CallForServiceMessage.GeneralType;

        if (listKey != CallForServiceMessage.TypeListKey || !IsGeneral(disposition, ours)
            || (entry is not null && IsGeneral(entry.Disposition, entry.OurValue)) || db.Access.QualifiesForJuvenile)
            return;

        // Read to decide only: whether any call of the type is held, whoever may see it. Nothing of a call leaves this method.
        if (await db.CallsForService.AsNoTracking().AnyAsync(c =>
                c.AgencyId == connection.AgencyId && c.ConnectionId == connection.Id
                && (c.TypeReceivedKey == match || c.TypeClosedKey == match), cancellationToken))
            throw new UnauthorizedAccessException(RefusedMessage);
    }
}
