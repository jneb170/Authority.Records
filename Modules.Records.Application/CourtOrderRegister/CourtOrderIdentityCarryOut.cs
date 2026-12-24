using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Common;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>What one line of a mistaken identity asks for, asked again as it is carried out (D17).</summary>
/// <param name="Problems">Why it cannot be carried out as it was confirmed, in words that name nobody (D25). Empty when it can.</param>
/// <param name="Details">Every detail learned from the line's record that somebody decided about, or that goes with the wrongly named person.</param>
public sealed record CourtOrderIdentityAnswers(IReadOnlyList<string> Problems, IReadOnlyList<CourtOrderIdentityDetail> Details);

/// <param name="Table">The table it is in, as <see cref="CourtOrderStoreCatalog"/> names it.</param>
/// <param name="NameId">The name record it is on.</param>
/// <param name="Decision">One of <see cref="CourtOrders.RowDecisions"/>.</param>
public sealed record CourtOrderIdentityDetail(string Table, Guid RowId, Guid NameId, string Decision);

/// <summary>
/// What the executor needs of this layer to carry out an order for a mistaken identity: the questions of <see cref="CourtOrderIdentities"/>, whose
/// answers can have changed since the scope was confirmed, and the copies a record makes of whoever is on it.
/// </summary>
public static class CourtOrderIdentityCarryOut
{
    /// <summary>For each line of a mistaken identity, how it stands now. Read whoever may see it: the answer is the same whoever carries the order out.</summary>
    public static async Task<IReadOnlyDictionary<Guid, CourtOrderIdentityAnswers>> AskAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var open = await CourtOrderIdentities.OpenAsync(db, access, order, cancellationToken);
        return order.ScopeLines.Where(l => open.Lines.ContainsKey(l.Id)).ToDictionary(l => l.Id, l =>
        {
            var line = open.Lines[l.Id];
            return new CourtOrderIdentityAnswers(
                ProblemsOf(l, line).ToList(),
                line.Rows.Where(r => r.Decision is not null)
                    .Select(r => new CourtOrderIdentityDetail(CourtOrderLineRowKinds.TableOf(r.Row.Kind), r.Row.RowId, r.Row.NameId, r.Decision!)).ToList());
        });
    }

    private static IEnumerable<string> ProblemsOf(CourtOrderScopeLine line, CourtOrderIdentityOpen open)
    {
        // An order that was confirmed before a line could say it.
        if (line.IdentityBasis is null)
            yield return "The line does not say how the person came to be named on the record. Open the scope again, and say it on the line.";
        if (!open.IsPersonOn)
            yield return "The person it takes off the record is not on it any more: the record names somebody else now. Change the line, or take it off the scope.";
        if (!open.SubstituteStands)
            yield return "Whoever takes the person's place on the record cannot: their name record was deleted, was merged into another, or is removed by this order. "
                         + "Change the line and pick another, or none.";
        if (open.Undecided > 0)
            yield return "Details learned from the record are undecided, or changed since they were decided. Say of each whether it is the wrongly named person's.";
    }

    /// <summary>The arrest's own copy of whoever it is of now.</summary>
    public static ArrestNameSnapshot CopyOf(Arrest arrest, Name name, Location? primary, Location? secondary, Guid byUserId) =>
        ArrestNameSnapshotBuilder.CreateFromName(arrest, name, primary, secondary, byUserId);

    /// <summary>The citation's own copy of whoever it is of now.</summary>
    public static CitationNameSnapshot CopyOf(Citation citation, Name name, Location? primary, Location? secondary, Guid byUserId) =>
        CitationNameSnapshotBuilder.CreateFromName(citation, name, primary, secondary, byUserId);

    /// <summary>What a report copies of somebody who is put on it now.</summary>
    public static ReportPersonSnapshot CopyOf(Name name, Location? primary, Guid byUserId) =>
        ReportPersonSnapshot.Of(name, LocationAddressText.Format(primary, PlaceWords.AsRecorded), byUserId);
}
