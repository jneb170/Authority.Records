using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Calls;

/// <summary>
/// The call-type crosswalk is also the mark that keeps a call about a child to who sees juvenile records (roadmap 1G.0, D11),
/// and an answer takes effect at once, on the calls already held too. Hiding calls takes only what any crosswalk answer takes.
/// Opening them is another matter: an answer of "general" that would show calls the type now keeps back is refused unless the
/// person sees juvenile records themselves, so nobody opens to themselves, or to others, what they may not see. The same holds
/// for a mapping that reads the types from another field: the calls sent again would take a type someone chose; and for one that
/// changes what a call is known by: the calls sent again would be new calls, without the reports that hide the ones held.
/// </summary>
internal static class CallTypeMark
{
    public const string RefusedMessage =
        "Calls of this type are held now and shown only to those who see juvenile records. Showing them to everyone who reads calls "
        + "takes someone who sees juvenile records (restricted.juvenile).";

    public const string MappingRefusedMessage =
        "This mapping makes the call's type, which decides who sees it, from another field, and this connection holds calls shown only to "
        + "those who see juvenile records. Putting it live takes someone who sees juvenile records (restricted.juvenile).";

    public const string KeyRefusedMessage =
        "This mapping makes the call's number or dispatch's own id another way, so a call sent again would come as a new call, without its "
        + "report. This connection holds calls with a report you may not see. Putting it live takes someone who may see every one of them.";

    /// <summary>
    /// Refuses to put a mapping live that makes either type another way than the one live now, while the connection holds calls
    /// the types keep back, unless the person sees juvenile records; and one that changes what a call is known by, while the
    /// connection holds a call with a report that the person may not see.
    /// </summary>
    /// <param name="before">The lines live now; empty when no mapping is.</param>
    public static async Task EnsureMayPutLiveAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceMessageType type, IReadOnlyList<InterfaceMappingLine> before,
        IReadOnlyList<InterfaceMappingLine> after, CancellationToken cancellationToken)
    {
        static InterfaceMappingChange? Made(IReadOnlyList<InterfaceMappingLine> lines, string field) => lines.FirstOrDefault(l => l.To == field)?.Change;

        bool Same(string field) => Equals(Made(before, field), Made(after, field));

        if (type.Key != CallForServiceMessage.Key)
            return;

        // Read to decide only, whoever may see each call. Nothing of a call leaves this method.
        var held = db.CallsForService.AsNoTracking().Where(c => c.AgencyId == connection.AgencyId && c.ConnectionId == connection.Id);
        if (!db.Access.QualifiesForUnownedJuvenile
            && !(Same(CallForServiceMessage.TypeReceivedCode) && Same(CallForServiceMessage.TypeClosedCode)))
        {
            var general = held.WhereTypeIsGeneral(db.GeneralCallTypes(connection.AgencyId)).Select(c => c.Id);
            if (await held.AnyAsync(c => !general.Contains(c.Id), cancellationToken))
                throw new UnauthorizedAccessException(MappingRefusedMessage);
        }

        // A call sent again is found by the same identifier; or by the same number, when the identifier stops being read, or begins
        // to be and the call has none yet (MatchAcrossKeys).
        var (idBefore, idAfter) = (Made(before, CallForServiceMessage.CallId), Made(after, CallForServiceMessage.CallId));
        var sameNumber = Same(CallForServiceMessage.CallNumber);
        if (idAfter is null ? sameNumber : Equals(idBefore, idAfter))
            return;
        var lost = held.Where(c => db.CallIncidentLinks.Any(l => l.CallId == c.Id));
        if (sameNumber && idBefore is null)
            lost = lost.Where(c => c.SourceCallId != null);
        var visible = held.WhereVisibleTo(db.Access, db).Select(c => c.Id);
        if (await lost.AnyAsync(c => !visible.Contains(c.Id), cancellationToken))
            throw new UnauthorizedAccessException(KeyRefusedMessage);
    }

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
            || (entry is not null && IsGeneral(entry.Disposition, entry.OurValue)) || db.Access.QualifiesForUnownedJuvenile)
            return;

        // Read to decide only: whether any call of the type is held, whoever may see it. Nothing of a call leaves this method.
        if (await db.CallsForService.AsNoTracking().AnyAsync(c =>
                c.AgencyId == connection.AgencyId && c.ConnectionId == connection.Id
                && (c.TypeReceivedKey == match || c.TypeClosedKey == match), cancellationToken))
            throw new UnauthorizedAccessException(RefusedMessage);
    }
}
