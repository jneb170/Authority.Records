using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>Whom a return of evidence goes back to, as a paper about it may name them (roadmap 1.11, D17 and D24).</summary>
internal static class EvidencePrintRecipients
{
    /// <summary>
    /// A victim with a pseudonym is named by it to everyone, whatever the agency's screens show, as on every print (1.27); anyone else by name,
    /// but not to a printing person who may not see them. And whether they were a juvenile on the day, who is marked as every print marks one (1.7).
    /// </summary>
    /// <param name="recipient">Their name record, after any merge of it; null where nobody can be found.</param>
    /// <param name="name">Their name as the act or the terms keep it.</param>
    /// <param name="isHidden">The printing person may not see them.</param>
    /// <param name="areWordsHidden">Nor someone the request ever named, whom what was typed may name.</param>
    /// <param name="hasSealedItem">The request has, or had, an item from a report sealed to them (1.20): what was typed may be about it, and stays hidden whoever is named.</param>
    /// <param name="everNamed">Everyone the request ever named (<see cref="EvidencePrintRules.EverNamedAsync"/>).</param>
    /// <param name="onUtc">When it went back to them, or when it was asked that it should.</param>
    public static async Task<(EvidenceChainRelease Said, bool ToJuvenile)> SayAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid? recipient, string? name, bool isHidden, bool areWordsHidden, bool hasSealedItem,
        IReadOnlyCollection<Guid> everNamed, DateTime onUtc, PseudonymSubstitution pseudonyms, ReportPrinter printer, CancellationToken cancellationToken)
    {
        DateTime? born = recipient is { } id
            ? await db.Names.AsNoTracking().ReadToDecide(db.Access).Where(n => n.Id == id).Select(n => n.DateOfBirth).FirstOrDefaultAsync(cancellationToken)
            : null;
        var victim = recipient is null ? null : pseudonyms.VictimOf(recipient, name, born);
        if (areWordsHidden && !hasSealedItem)
        {
            // What was typed says a victim by the pseudonym. Of anyone else out of the printing person's sight, it is left out whole.
            var unseen = await EvidenceRecipients.UnseenAsync(db, user, jurisdictionId, everNamed, cancellationToken);
            areWordsHidden = recipient is null || unseen.Any(named => pseudonyms.VictimNamedBy(named) is null);
        }
        // Who only can be the victim is named by no pseudonym, so a paper tells no more of them than of anyone else out of sight.
        if (victim is null or { IsPerhaps: true } && isHidden)
            return (new EvidenceChainRelease(null, TakerWithheld: true, areWordsHidden), false);

        var toJuvenile = ExportContext.WasJuvenile([born], [AgencyTimeZone.ToAgencyTime(DateTime.SpecifyKind(onUtc, DateTimeKind.Utc), printer.Zone)], printer.AdultCriminalAge);
        return (new EvidenceChainRelease(victim?.NameCell ?? name, TakerWithheld: victim is not null || areWordsHidden, areWordsHidden, NamedByPseudonym: victim is { IsPerhaps: false }), toJuvenile);
    }
}
