using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Common.Extensions;

/// <summary>
/// Limits the calls for service to what the current user may see (roadmap 1G.0, D11), as <see cref="AgencyScopeExtensions"/>
/// does for the agency's records. Every read of a call goes through it, a report started from one included, so a call the user
/// may not see reads as one that does not exist.
/// </summary>
internal static class CallScopeExtensions
{
    /// <summary>
    /// The agency's calls the user sees: none without <c>call.read</c>, and of the rest
    /// <list type="bullet">
    /// <item>a call linked to reports only when they may read every one of them, by <c>incident.read</c>, its restrictions (or
    /// their part in it) and their read scope. A deleted report counts as it did before it was deleted: its restrictions still
    /// keep the call from who could not read it, and its deletion alone hides the call from nobody, since the call is
    /// dispatch's;</item>
    /// <item>a call whose type, as received or as closed, is not one the agency's crosswalk answers "general"
    /// (<see cref="WhereTypeIsGeneral"/>) only when they qualify for juvenile records, or were given a part in a report the call
    /// is linked to (wrote it, answer for it, investigate it, hold a task on it, or are on its access list): stricter than the
    /// spec's words, which mark an unlinked call only. A part someone gives themselves by saving the report or adding to it
    /// (<see cref="RecordAccessReason.Contributor"/>) opens no call.</item>
    /// </list>
    /// </summary>
    /// <param name="db">The context <paramref name="query"/> comes from, whose links and crosswalks decide.</param>
    public static IQueryable<CallForService> WhereVisibleTo(this IQueryable<CallForService> query, RecordAccess access, IApplicationDbContext db)
    {
        if (!access.CanReadCalls || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = query.Where(c => c.AgencyId == agencyId);
        if (SystemAccess.IsActive)
            return query;

        var links = db.CallIncidentLinks.Where(l => l.AgencyId == agencyId);
        if (!access.CanReadIncidents)
            query = query.Where(c => !links.Any(l => l.CallId == c.Id));
        else
        {
            var readable = links.WhereRestrictionsAllow(access, l => l.IncidentId)
                .WhereInReadScope(access, RestrictableRecordTypes.Incident, l => l.IncidentId)
                .Select(l => l.Id);
            query = query.Where(c => !links.Any(l => l.CallId == c.Id && !readable.Contains(l.Id)));
        }

        if (access.QualifiesForUnownedJuvenile)
            return query;
        var general = db.GeneralCallTypes(agencyId);
        if (access.Grants is not { } grants || access.UserId == Guid.Empty)
            return query.WhereTypeIsGeneral(general);
        var userId = access.UserId;
        return query.Where(c =>
            (general.Any(e => e.ConnectionOrProjectId == c.ConnectionId && e.MatchKey == c.TypeReceivedKey)
             && (c.TypeClosedKey == null || general.Any(e => e.ConnectionOrProjectId == c.ConnectionId && e.MatchKey == c.TypeClosedKey)))
            || links.Any(l => l.CallId == c.Id && grants.Any(g =>
                g.RecordId == l.IncidentId && g.UserId == userId && g.Reason != RecordAccessReason.Contributor)));
    }

    /// <summary>
    /// Whether <paramref name="access"/>, another user's, sees <paramref name="call"/>, a call no report is linked to: what
    /// <see cref="WhereVisibleTo"/> answers them for one, asked where the work itself sees every call (the interface engine, system mode).
    /// Of their part in a report there is nothing to ask, since the call has none.
    /// </summary>
    public static async Task<bool> SeesUnlinkedCallAsync(this RecordAccess access, IApplicationDbContext db, CallForService call, CancellationToken cancellationToken) =>
        access.CanReadCalls && access.AgencyId == call.AgencyId
        && (access.QualifiesForUnownedJuvenile
            || await db.CallsForService.Where(c => c.Id == call.Id && c.AgencyId == call.AgencyId).WhereTypeIsGeneral(db.GeneralCallTypes(call.AgencyId))
                .AnyAsync(cancellationToken));

    /// <summary>
    /// The calls whose types, as received and as closed, the agency's crosswalk answers "general" today. A type with any other
    /// answer, or none, is treated as about a child: the test fails closed.
    /// </summary>
    public static IQueryable<CallForService> WhereTypeIsGeneral(this IQueryable<CallForService> query, IQueryable<InterfaceCrosswalkEntry> general) =>
        query.Where(c =>
            general.Any(e => e.ConnectionOrProjectId == c.ConnectionId && e.MatchKey == c.TypeReceivedKey)
            && (c.TypeClosedKey == null || general.Any(e => e.ConnectionOrProjectId == c.ConnectionId && e.MatchKey == c.TypeClosedKey)));

    /// <summary>The agency's answers "general" in its connections' call-type crosswalks.</summary>
    public static IQueryable<InterfaceCrosswalkEntry> GeneralCallTypes(this IApplicationDbContext db, Guid agencyId) =>
        db.InterfaceCrosswalkEntries.Where(e =>
            e.AgencyId == agencyId && e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection && e.ListKey == CallForServiceMessage.TypeListKey
            && e.Disposition == InterfaceCrosswalkDisposition.MapTo && e.OurValue == CallForServiceMessage.GeneralType);
}
