using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.History;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// What the names on a record that is to be sealed hold in their own fields (roadmap 1.20 PR 7b-1b; 3.3 B7): the FBI number, the agency's local number, the
/// fingerprint classification and the method of operation. A name record stays in everybody's use when one of its reports is sealed, and each of these can
/// say by itself that the person was booked, so a custodian of records clears or keeps each before the scope is confirmed: with what it held before that no report
/// explains, also where it is empty now (roadmap 1.29, D16). It is a view of the order, and the audit row names nothing else (D21); the record and each name record
/// shown get rows of their own.
/// </summary>
/// <remarks>A custodian's alone, like carrying the order out: nobody else is told which names a record that will be sealed is about.</remarks>
[RequiresPermission(Permissions.RestrictedSealed)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderNameFieldsQuery(Guid Id, Guid LineId) : IRequest<CourtOrderNameFieldsDto?>;

/// <param name="Version">The order's version, sent back with a decision.</param>
/// <param name="Hidden">Fields on name records the caller may not open, counted: somebody who may has to decide them.</param>
/// <param name="HiddenUndecided">Of those, the ones nobody has decided, or that changed since.</param>
public sealed record CourtOrderNameFieldsDto(string Version, int Hidden, int HiddenUndecided, IReadOnlyList<CourtOrderNameFieldDto> Fields);

/// <param name="Field">One of <see cref="CourtOrders.NameFields"/>.</param>
/// <param name="Label">The field as the name's page calls it.</param>
/// <param name="Value">What it holds now; null where it is empty, and only what it held before is left to decide.</param>
/// <param name="Digest">Says which content was read, now and past: a decision about another is refused, and one made before the field changed no longer holds.</param>
/// <param name="Clear">
/// True when it is emptied as the order is carried out, and what it held before closed with it; false when both are kept; null while nobody has decided it, or since it changed.
/// </param>
/// <param name="Past">What else it held before, the newest first. What came from a report is not here: it is closed with that report.</param>
/// <param name="PastNotShown">
/// How many more it held that came from the record of somebody the caller may not open, by a merge since undone. The decision is about those too.
/// </param>
public sealed record CourtOrderNameFieldDto(
    Guid NameId, long NameRecordNumber, string Field, string Label, string? Value, string Digest, bool? Clear, IReadOnlyList<CourtOrderPastValueDto> Past, int PastNotShown);

/// <param name="EarliestOn">The first day it can have begun to be true, as the agency counts days; null where that is not known.</param>
/// <param name="LatestOn">The last day it can have begun; null where nothing is known.</param>
/// <param name="DateBasis">How sure that is: one of <see cref="IndexFactDateBases"/>.</param>
/// <param name="DateAsWritten">The date as an old system wrote it, where the value came with an import.</param>
/// <param name="RecordedAtUtc">When it was last recorded.</param>
public sealed record CourtOrderPastValueDto(
    string Value, DateOnly? EarliestOn, DateOnly? LatestOn, string DateBasis, string? DateAsWritten, DateTime RecordedAtUtc)
{
    internal static CourtOrderPastValueDto Of(IndexFact fact)
    {
        var date = IndexFactDate.Of(fact);
        return new(CourtOrderPastValues.Of(fact), date.EarliestOn, date.LatestOn, date.Basis, date.AsWritten, fact.RecordedAtUtc);
    }
}

/// <param name="Clear">True to empty the field when the order is carried out, false to keep it. Not given it is refused: silence is no decision to keep.</param>
public sealed record CourtOrderNameFieldInput(Guid NameId, string Field, string Digest, bool? Clear);

/// <summary>
/// Decides, for a line that seals, what the names on its record keep in their own fields (B7). Nothing changes before the order is carried out; then each
/// cleared field is emptied, and what it held is kept on the line, a custodian's alone, for a lift; what it held before is closed in the name's history the same way
/// (1.29, D16). The decisions are part of the scope: like a change to a line, they open a scope that was declared or confirmed.
/// </summary>
/// <remarks>What was decided, and of which name, is left out of the audit trail like the record itself (D21, D25).</remarks>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record DecideCourtOrderNameFieldsCommand(
    Guid Id,
    Guid? ExpectedVersion,
    Guid LineId,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<CourtOrderNameFieldInput> Fields) : IRequest;

public sealed class GetCourtOrderNameFieldsValidator : AbstractValidator<GetCourtOrderNameFieldsQuery>
{
    public GetCourtOrderNameFieldsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class DecideCourtOrderNameFieldsValidator : AbstractValidator<DecideCourtOrderNameFieldsCommand>
{
    public DecideCourtOrderNameFieldsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.Fields).NotEmpty().Must(f => f is null || f.Count <= CourtOrders.MaxLineNameFieldsPerRequest)
            .WithMessage($"Decide at most {CourtOrders.MaxLineNameFieldsPerRequest} fields at once.");
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the version the fields were read with.");
        RuleForEach(x => x.Fields).NotNull().ChildRules(f =>
        {
            f.RuleFor(x => x.NameId).NotEmpty();
            f.RuleFor(x => x.Digest).NotEmpty().Length(CourtOrders.DigestLength);
            f.RuleFor(x => x.Field).Must(field => CourtOrders.NameFields.Contains(field))
                .WithMessage($"Use one of: {string.Join(", ", CourtOrders.NameFields)}.");
            f.RuleFor(x => x.Clear).NotNull().WithMessage("Say of each field whether it is cleared or kept.");
        });
    }
}

public sealed class GetCourtOrderNameFieldsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, CourtOrderRecordTrail trail)
    : IRequestHandler<GetCourtOrderNameFieldsQuery, CourtOrderNameFieldsDto?>
{
    public async Task<CourtOrderNameFieldsDto?> Handle(GetCourtOrderNameFieldsQuery request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access).FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        if (order?.ScopeLines.FirstOrDefault(l => l.Id == request.LineId) is not { } line)
            return null;
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, line.Id, cancellationToken);
        if (!line.Seals || order.CarriedOutAtUtc is not null)
            return new CourtOrderNameFieldsDto(order.ContentVersion.ToString(), 0, 0, []);
        await CourtOrderRules.RequireMayDecideOnAsync(db, currentUser, access, order, [(line.RecordType, line.RecordId)], cancellationToken);

        var read = await CourtOrderNameFieldReading.ReadAsync(db, access, order, line, cancellationToken);
        var hidden = read.ToDecide.Where(f => !read.Numbers.ContainsKey(f.NameId) && !f.IsNobodysHere).ToList();
        var shown = read.ToDecide.Where(f => read.Numbers.ContainsKey(f.NameId)).ToList();
        if (shown.Count > 0)
            await RecordShownAsync(line, shown.Select(f => f.NameId).Distinct().ToList(), cancellationToken);
        var notTold = await NotToldAsync(shown, cancellationToken);
        return new CourtOrderNameFieldsDto(
            order.ContentVersion.ToString(), hidden.Count, hidden.Count(f => CourtOrderNameFieldReading.DecisionOn(line, f) is null),
            shown.OrderBy(f => read.Numbers[f.NameId]).ThenBy(f => CourtOrders.NameFields.ToList().IndexOf(f.Field))
                .Select(f =>
                {
                    var told = f.Past.Select(facts => facts.Where(x => !notTold.Contains(x.Id)).MaxBy(x => x.RecordedAtUtc)).OfType<IndexFact>().OrderByDescending(x => x.RecordedAtUtc).ToList();
                    return new CourtOrderNameFieldDto(
                        f.NameId, read.Numbers[f.NameId], f.Field, CourtOrders.NameFieldLabel(f.Field), f.Value, f.Digest, CourtOrderNameFieldReading.DecisionOn(line, f),
                        told.Select(CourtOrderPastValueDto.Of).ToList(), f.Past.Count - told.Count);
                })
                .ToList());
    }

    /// <summary>
    /// The past values that an update proposed for another name record gave, where the caller may not open that one: the two were merged then, and what was taken on this
    /// one's page can be the other's (1.29, D15; <c>NameHistoryReader</c> leaves the same out).
    /// </summary>
    private async Task<IReadOnlySet<Guid>> NotToldAsync(IReadOnlyList<CourtOrderNameFieldRead> fields, CancellationToken cancellationToken)
    {
        var facts = fields.SelectMany(f => f.Past).SelectMany(x => x).Where(x => x.ProposalId is not null).ToList();
        if (facts.Count == 0)
            return new HashSet<Guid>();
        var ids = facts.Select(x => x.ProposalId!.Value).Distinct().ToList();
        Dictionary<Guid, Guid> proposedFor;
        using (SystemAccess.Begin())
            proposedFor = await db.NameProposedUpdates.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NameId, cancellationToken);
        var names = proposedFor.Values.Distinct().ToList();
        var open = await db.Names.AsNoTracking().Where(n => names.Contains(n.Id)).Select(n => n.Id).ToListAsync(cancellationToken);
        var notTold = (await ScreenPseudonyms.HiddenAmongAsync(db, currentUser, open, cancellationToken)).Concat(names.Except(open)).ToHashSet();
        return facts.Where(x => !proposedFor.TryGetValue(x.ProposalId!.Value, out var of) || (of != x.SubjectId && notTold.Contains(of))).Select(x => x.Id).ToHashSet();
    }

    /// <summary>
    /// Who is on the record was shown, and a number of each: both are in the trail on rows of the record's own and of each name record, as when a line's
    /// details are read for an order (<see cref="CourtOrderRecordTrail"/>). A case names nobody by itself, so it never gets here with a name.
    /// </summary>
    private async Task RecordShownAsync(CourtOrderScopeLine line, IReadOnlyList<Guid> names, CancellationToken cancellationToken)
    {
        var opened = line.RecordType switch
        {
            CourtOrders.ArrestRecord => (Subject: AuditSubjects.Arrest, Request: nameof(GetArrestByIdQuery)),
            CourtOrders.CitationRecord => (Subject: AuditSubjects.Citation, Request: nameof(GetCitationByIdQuery)),
            CourtOrders.FieldContactRecord => (Subject: AuditSubjects.FieldContact, Request: nameof(GetFieldContactByIdQuery)),
            _ => (Subject: AuditSubjects.Incident, Request: nameof(GetIncidentByIdQuery)),
        };
        await trail.RecordOpenAsync(AuditSubject.ById(opened.Subject, line.RecordId), (opened.Request, AuditKind.View), trail.OpenScope(), cancellationToken);
        foreach (var name in names)
            await trail.RecordOpenAsync(AuditSubject.ById(AuditSubjects.Name, name), (nameof(GetNameByIdQuery), AuditKind.View), trail.OpenScope(), cancellationToken);
    }
}

public sealed class DecideCourtOrderNameFieldsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IRecordsCustodians custodians)
    : IRequestHandler<DecideCourtOrderNameFieldsCommand>
{
    public async Task Handle(DecideCourtOrderNameFieldsCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        (await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken)).RequireCustodian(access);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.EnsureBeforeCarryOut();
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, request.LineId, cancellationToken);
        if (order.ScopeLines.FirstOrDefault(l => l.Id == request.LineId) is { Seals: true } line)
        {
            await CourtOrderRules.RequireMayDecideOnAsync(db, currentUser, access, order, [(line.RecordType, line.RecordId)], cancellationToken);
            var read = await CourtOrderNameFieldReading.ReadAsync(db, access, order, line, cancellationToken);
            foreach (var given in request.Fields)
            {
                // One on a name record the caller may not open, one that is empty and one that is not there get the same answer.
                var field = read.ToDecide.FirstOrDefault(f => f.NameId == given.NameId && f.Field == given.Field && read.Numbers.ContainsKey(f.NameId))
                    ?? throw new DomainException(CourtOrders.NameFieldsCode, "A field named is not among those you can decide on this record. Read them again.");
                if (field.Digest != given.Digest)
                    throw new DomainException(CourtOrders.NameFieldsCode, "A field has changed since it was shown. Read them again before deciding.");
            }
        }
        var shown = order.ScopeVersion;
        order.DecideNameFields(request.LineId, request.Fields.Select(f => new CourtOrderNameFieldChoice(f.NameId, f.Field, f.Digest, f.Clear!.Value)).ToList());
        // What a name's own fields keep says nothing of any text: what was decided of those stands, or a record put on the order from one text, whose
        // person has a number of their own, would ask for every other text again (B8).
        await CourtOrderTextReading.CarryAnswersAsync(db, order, shown, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>One field of a name on a record that is to be sealed, as it is now.</summary>
/// <param name="Value">What it holds; null where it is empty and held something before.</param>
/// <param name="Past">What else it held before, each value with the facts that say it (<see cref="CourtOrderPastValues.ReadAsync"/>).</param>
/// <param name="IsNobodysHere">The name was taken off the record and stands only on records that are closed in another agency, so nobody of the order's own can
/// open it: a decision made before that holds, and none is waited for, or the order could never be confirmed.</param>
internal sealed record CourtOrderNameFieldRead(Guid NameId, string Field, string? Value, IReadOnlyList<IReadOnlyList<IndexFact>> Past, string Digest, bool IsNobodysHere);

/// <param name="ToDecide">Every such field that holds something, or held something that no report explains, on whichever name record, whoever may open it.</param>
/// <param name="Numbers">The name records the caller may open, with the number of each.</param>
internal sealed record CourtOrderNameFieldsRead(IReadOnlyList<CourtOrderNameFieldRead> ToDecide, IReadOnlyDictionary<Guid, long> Numbers);

/// <summary>What a lift does with what the order's lines kept of the names on its records (<see cref="CourtOrderNameFieldReading.KeptAsync"/>).</summary>
/// <param name="PutBack">Goes back on its name.</param>
/// <param name="TakenOver">Goes to a line of another order, loaded to be saved with the lift, whose record still names the person under a seal.</param>
/// <param name="Past">The past values that the lines closed, each with the line that takes it over, or none.</param>
internal sealed record CourtOrderKeptFields(
    IReadOnlyList<CourtOrderKeptNameField> PutBack, IReadOnlyList<(CourtOrder Order, Guid LineId, CourtOrderKeptNameField Field)> TakenOver,
    IReadOnlyList<(Guid FactId, (CourtOrder Order, Guid LineId, Guid NameId, string Field)? Taker)> Past)
{
    public static readonly CourtOrderKeptFields None = new([], [], []);

    /// <summary>
    /// Gives each value to the line that takes it over. The caller puts back the rest of what the lines kept (<see cref="PutBack"/>), or gives it up; what they closed of the
    /// past is opened or deleted here, by <paramref name="putsBack"/>. The caller saves, in the transaction this is done in.
    /// </summary>
    public async Task HandOnAsync(IApplicationDbContext db, bool putsBack, CancellationToken cancellationToken)
    {
        foreach (var (other, lineId, field) in TakenOver)
            other.KeepNameField(lineId, field.NameId, field.Field, field.Value);
        foreach (var (other, lineId, nameId, field) in Past.Select(p => p.Taker).OfType<(CourtOrder, Guid, Guid, string)>().Distinct())
            other.TakeOverPastValues(lineId, nameId, field);
        await CourtOrderPastValues.PassOnAsync(db, Past.Select(p => (p.FactId, p.Taker?.LineId)).ToList(), putsBack, cancellationToken);
    }
}

internal static class CourtOrderNameFieldReading
{
    public const string UndecidedMessage =
        "A name on a record that is to be sealed holds a number or a note that can tell of a booking, and no custodian of records has decided whether it is kept, "
        + "or it changed since. A custodian decides it on the line, and the scope is declared and confirmed again.";

    public const string ContradictionMessage =
        "A name is on more than one record that is to be sealed, and a field of it is kept on one line and cleared on another. "
        + "A custodian decides it the same way on each line, and the scope is declared and confirmed again.";

    /// <summary>
    /// Which content of a field a decision is about, and on which name record: one that was edited since has another. Where it held something else before, that is part of it
    /// (1.29, D16), so a value added since asks again; a decision made on the current value alone holds only where there is nothing else.
    /// </summary>
    /// <param name="past">For each value it held before, the first fact that says it. Never the value: one that is only counted could be guessed from the digest, by trying each number.</param>
    public static string DigestOf(Guid nameId, string field, string? value, params IReadOnlyCollection<Guid> past) => CourtOrderTexts.Digest(past.Count == 0
        ? $"{nameId:N}\n{field}\n{value}"
        : $"{nameId:N}\n{field} and before\n{JsonSerializer.Serialize(past.Order().Select(id => id.ToString("N")).Prepend(value))}");

    /// <summary>What the line says of the field as it is now; null while nobody has decided it, or since it changed.</summary>
    public static bool? DecisionOn(CourtOrderScopeLine line, CourtOrderNameFieldRead field) =>
        line.NameFields.FirstOrDefault(f => f.NameId == field.NameId && f.Field == field.Field && f.Digest == field.Digest)?.Clear;

    /// <summary>The fields of the names on one line's record, and which of the name records the caller may open.</summary>
    public static async Task<CourtOrderNameFieldsRead> ReadAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, CourtOrderScopeLine line, CancellationToken cancellationToken)
    {
        IReadOnlyList<CourtOrderNameFieldRead> fields;
        using (SystemAccess.Begin())
            fields = (await ReadAsync(db, order, [line], cancellationToken)).GetValueOrDefault(line.Id) ?? [];
        var ids = fields.Select(f => f.NameId).Distinct().ToList();
        var numbers = !access.CanReadNames || ids.Count == 0
            ? []
            // A deleted name too: what it holds is asked about as of any other, and nobody could decide what nobody is shown.
            : await db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.RecordNumber, cancellationToken);
        return new CourtOrderNameFieldsRead(fields, numbers);
    }

    /// <summary>
    /// Refuses a declaration, a confirmation and the carrying out while a field of a name on a record that is to be sealed is not decided as it is now
    /// (B7), or is decided one way on one line and the other way on another. One answer for everybody, whoever may open the name record, and it names nobody.
    /// </summary>
    public static async Task RequireDecidedAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken)
    {
        if (!CourtOrderCustody.SealsARecord(order) || order.CarriedOutAtUtc is not null)
            return;
        var lines = order.ScopeLines.Where(l => l.Seals).ToList();
        IReadOnlyDictionary<Guid, IReadOnlyList<CourtOrderNameFieldRead>> fields;
        using (SystemAccess.Begin())
            fields = await ReadAsync(db, order, lines, cancellationToken);
        var decided = lines.SelectMany(l => (fields.GetValueOrDefault(l.Id) ?? []).Select(f => (f.NameId, f.Field, Clear: DecisionOn(l, f), f.IsNobodysHere))).ToList();
        if (decided.Any(d => d.Clear is null && !d.IsNobodysHere))
            throw new DomainException(CourtOrders.NameFieldsCode, UndecidedMessage);
        // A person on two of the order's records has one name record: what it keeps is one decision, and nothing is emptied on a contradiction.
        if (decided.Where(d => d.Clear is not null).GroupBy(d => (d.NameId, d.Field)).Any(g => g.Select(d => d.Clear).Distinct().Count() > 1))
            throw new DomainException(CourtOrders.NameFieldsCode, ContradictionMessage);
    }

    /// <summary>
    /// What carrying the order out empties, now and past: each field decided so, as it is now. Asked with the names held against other writers, so it stays the
    /// answer until the seal is saved. Refused like <see cref="RequireDecidedAsync"/> when one changed in the meantime.
    /// </summary>
    /// <returns>The names of <see cref="NamesAsync"/>, and the fields to empty.</returns>
    public static async Task<(IReadOnlyCollection<Guid> Names, IReadOnlyList<CourtOrderNameFieldToClear> Clear)> ToClearAsync(
        IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken)
    {
        await RequireDecidedAsync(db, order, cancellationToken);
        var lines = order.ScopeLines.Where(l => l.Seals).ToList();
        var fields = await ReadAsync(db, order, lines, cancellationToken);
        return (await NamesAsync(db, order, cancellationToken),
            lines.SelectMany(l => (fields.GetValueOrDefault(l.Id) ?? []).Where(f => DecisionOn(l, f) == true)
                .Select(f => new CourtOrderNameFieldToClear(l.Id, f.NameId, f.Field))).ToList());
    }

    /// <summary>Of what <see cref="ToClearAsync"/> answered, what is left once the order took others of its records, and people out of these.</summary>
    public static async Task<IReadOnlyList<CourtOrderNameFieldToClear>> StillOnAsync(
        IApplicationDbContext db, CourtOrder order, IReadOnlyList<CourtOrderNameFieldToClear> clear, CancellationToken cancellationToken)
    {
        if (clear.Count == 0)
            return clear;
        var recordOf = order.ScopeLines.ToDictionary(l => l.Id, l => l.RecordId);
        var on = await NamesOnAsync(db, clear.Select(c => recordOf[c.LineId]).Distinct().ToList(), cancellationToken);
        return clear.Where(c => on[recordOf[c.LineId]].Contains(c.NameId)).ToList();
    }

    /// <summary>
    /// Every name the seal can change: each on a record the order seals, whose fields a custodian decided, and each that such a record gave a description,
    /// also one that is not on it any more (its person was linked to another name since). Held against other writers before <see cref="ToClearAsync"/> is asked.
    /// </summary>
    public static Task<IReadOnlyCollection<Guid>> NamesAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken) =>
        NamesAsync(db, order.ScopeLines.Where(l => l.Seals).Select(l => l.RecordId).ToList(), cancellationToken);

    /// <summary>As above, of records that are sealed whatever the order's lines say: the check after a restore seals by the journal (B6).</summary>
    public static async Task<IReadOnlyCollection<Guid>> NamesAsync(IApplicationDbContext db, List<Guid> records, CancellationToken cancellationToken)
    {
        var names = (await NamesOnAsync(db, records, cancellationToken)).Values.SelectMany(n => n).ToHashSet();
        // Each by its own index.
        names.UnionWith(await db.IndexFacts.AsNoTracking().OfDescriptions()
            .Where(f => f.SourceOwnerId != null && records.Contains(f.SourceOwnerId.Value)).Select(f => f.SubjectId).Distinct().ToListAsync(cancellationToken));
        names.UnionWith(await db.IndexFacts.AsNoTracking().OfDescriptions()
            .Where(f => f.AlsoSourceOwnerId != null && records.Contains(f.AlsoSourceOwnerId.Value)).Select(f => f.SubjectId).Distinct().ToListAsync(cancellationToken));
        names.UnionWith(await NameDescriptorReplay.DescribedByAsync(db, records, cancellationToken)); // its old list can be all that says so, where the last start could not copy it
        return names;
    }

    /// <summary>
    /// What becomes of each value the lines of <paramref name="order"/> kept, and of each past one they closed, when the order is lifted (B7, B11). It goes back on its name where the field
    /// holds nothing now. Not where a record that another order in force still seals, in any agency of the jurisdiction, names that person: a number that
    /// can tell of a booking is then that order's to keep, on a line of its own, until it is lifted in turn. Of two values of one field the later stands,
    /// whichever order is lifted first: a value the name got since, before one that was kept; and of two that were kept, the one of the order carried out
    /// later, which emptied a field that had been filled in again. A past value gives way to none: it is open again, or that order's. Asked in system mode with the
    /// names held: one answer for everybody.
    /// </summary>
    /// <param name="onlyLine">
    /// The one line whose seal comes off: a record retained and closed whose line ends (D16, PR 7b-3). The order's other lines go on holding theirs, and
    /// take over as another order's would. Null when the order is lifted whole.
    /// </param>
    public static Task<CourtOrderKeptFields> KeptAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken, Guid? onlyLine = null)
    {
        var lines = order.ScopeLines.Where(l => onlyLine is null || l.Id == onlyLine).ToList();
        return KeptAsync(db, (order.Id, order.JurisdictionId, order.CarriedOutAtUtc), lines.Select(l => l.Id).ToList(),
            lines.SelectMany(l => l.NameFields).Where(f => !string.IsNullOrEmpty(f.Kept)).Select(f => new CourtOrderKeptNameField(f.NameId, f.Field, f.Kept!)).Distinct().ToList(),
            cancellationToken, onlyLine);
    }

    /// <summary>As above, of values an order had kept, whether or not the register has the order.</summary>
    /// <param name="lines">The lines that kept them, and closed the past ones.</param>
    /// <param name="onlyNames">Only what was closed of these name records; null for all. Of <paramref name="kept"/> the caller says so itself.</param>
    public static async Task<CourtOrderKeptFields> KeptAsync(
        IApplicationDbContext db, (Guid Id, Guid JurisdictionId, DateTime? CarriedOutAtUtc) order, IReadOnlyCollection<Guid> lines, List<CourtOrderKeptNameField> kept,
        CancellationToken cancellationToken, Guid? onlyLine = null, IReadOnlySet<Guid>? onlyNames = null)
    {
        var closed = await CourtOrderPastValues.ClosedByAsync(db, lines, onlyNames, cancellationToken);
        if (kept.Count + closed.Count == 0)
            return CourtOrderKeptFields.None;
        var ids = kept.Select(k => k.NameId).Concat(closed.SelectMany(c => c.Names)).Distinct().ToList();
        var now = await db.Names.IgnoreQueryFilters(PastDeletedAndMarks).AsNoTracking().Where(n => ids.Contains(n.Id))
            .Select(n => new { n.Id, n.FbiNumber, n.LocalNumber, n.FingerprintClassification, n.ModusOperandi }).ToDictionaryAsync(n => n.Id, cancellationToken);
        string? Holds(CourtOrderKeptNameField k) => !now.TryGetValue(k.NameId, out var name) ? null : k.Field switch
        {
            CourtOrders.NameFbiNumber => name.FbiNumber,
            CourtOrders.NameLocalNumber => name.LocalNumber,
            CourtOrders.NameFingerprintClassification => name.FingerprintClassification,
            _ => name.ModusOperandi,
        };
        // A name record that is gone for good has nothing to take it; one that holds a value again keeps that one.
        kept.RemoveAll(k => !now.ContainsKey(k.NameId) || !string.IsNullOrEmpty(Holds(k)));

        if (kept.Count + closed.Count == 0)
            return CourtOrderKeptFields.None;

        // The other lines that hold a seal (B11 (1): those of the orders that seal and are in force, and the records retained and closed whose line has not
        // ended), and who is on the record of each. Of every agency of the jurisdiction: they share the name
        // records, and a number put back is read by all of them. What another agency's order takes over is on that order, for its own custodians.
        var inForce = db.CourtOrders.IgnoreQueryFilters(PastAgencies).AsNoTracking()
            .Where(o => (onlyLine != null || o.Id != order.Id) && o.JurisdictionId == order.JurisdictionId).WhereHoldsSeal();
        var stillSealed = await db.CourtOrders.IgnoreQueryFilters(PastAgencies).AsNoTracking().Where(o => o.JurisdictionId == order.JurisdictionId)
            .SealHolders().Except(order.Id, onlyLine).Select(h => new { h.OrderId, h.RecordId }).ToListAsync(cancellationToken);
        var on = stillSealed.Count == 0 ? [] : await NamesOnAsync(db, stillSealed.Select(l => l.RecordId).Distinct().ToList(), cancellationToken, PastAgencies);
        // And those that keep something of one of these names, also where the record does not name it any more.
        var concerned = stillSealed.Where(l => on.GetValueOrDefault(l.RecordId)?.Overlaps(ids) == true).Select(l => l.OrderId)
            .Concat(await inForce.Where(o => o.ScopeLines.Any(l => l.NameFields.Any(f => ids.Contains(f.NameId)))).Select(o => o.Id).ToListAsync(cancellationToken))
            .Distinct().ToList();
        // The one carried out last first: what it keeps of a field is the latest that was kept.
        var orders = concerned.Count == 0
            ? []
            : (await db.CourtOrders.IgnoreQueryFilters(PastAgencies).Where(o => concerned.Contains(o.Id)).ToListAsync(cancellationToken)).OrderByDescending(o => o.CarriedOutAtUtc).ThenBy(o => o.Id).ToList();

        var putBack = new List<CourtOrderKeptNameField>();
        var takenOver = new List<(CourtOrder Order, Guid LineId, CourtOrderKeptNameField Field)>();
        bool Keeps(CourtOrderScopeLine l, Guid nameId, string field) =>
            l.Id != onlyLine && l.NameFields.Any(f => f.NameId == nameId && f.Field == field && !string.IsNullOrEmpty(f.Kept));
        // To the order carried out last, in the place of an older value where one is kept there: so whichever is lifted next, the latest value is the one left.
        // Only a line that holds a seal takes a value: the lines of an order to destroy that removed their record keep nothing.
        (CourtOrder Order, Guid LineId)? TakerOf(Guid nameId, string field)
        {
            bool SealsRecordOfName(CourtOrder o, CourtOrderScopeLine l) =>
                l.Id != onlyLine && o.HoldsSeal(l) && on.GetValueOrDefault(l.RecordId)?.Contains(nameId) == true;
            bool Takes(CourtOrder o, CourtOrderScopeLine l) => SealsRecordOfName(o, l) || (Keeps(l, nameId, field) && o.HoldsSeal(l));
            return orders.Exists(o => o.ScopeLines.Any(l => SealsRecordOfName(o, l))) && orders.Find(o => o.ScopeLines.Any(l => Takes(o, l))) is { } taker
                ? (taker, taker.ScopeLines.Where(l => Takes(taker, l)).OrderByDescending(l => Keeps(l, nameId, field)).ThenBy(l => l.AddedAtUtc).ThenBy(l => l.Id).First().Id)
                : null;
        }
        foreach (var field in kept)
        {
            if (orders.Any(o => o.CarriedOutAtUtc > order.CarriedOutAtUtc && o.ScopeLines.Any(l => Keeps(l, field.NameId, field.Field))))
                continue;
            if (TakerOf(field.NameId, field.Field) is { } taker)
                takenOver.Add((taker.Order, taker.LineId, field));
            else
                putBack.Add(field);
        }
        // Each past value stays closed while anybody it is of is still named under a seal.
        var past = closed.Select(value => (value.FactId, value.Names
            .Select(name => TakerOf(name, value.Field) is { } taker ? (taker.Order, taker.LineId, name, value.Field) : ((CourtOrder, Guid, Guid, string)?)null)
            .FirstOrDefault(taker => taker is not null))).ToList();
        return new CourtOrderKeptFields(putBack, takenOver, past);
    }

    /// <summary>
    /// What these reads look past: a record or an entry that was deleted (it can be restored, and a name still holds its number) and the marks that close a
    /// record to some readers, since what a seal clears is one answer for everybody. The jurisdiction and the agency stay as they are.
    /// </summary>
    private static readonly string[] PastDeletedAndMarks = [QueryFilterNames.SoftDelete, QueryFilterNames.Visibility];

    /// <summary>And past the agency, for what a lift may put back on a name that every agency of the jurisdiction reads (<see cref="KeptAsync"/>).</summary>
    private static readonly string[] PastAgencies = [.. PastDeletedAndMarks, QueryFilterNames.Agency];

    /// <summary>For each line, the fields that hold something, or held it, on the names on its record. In system mode: the answer is for everybody.</summary>
    private static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<CourtOrderNameFieldRead>>> ReadAsync(
        IApplicationDbContext db, CourtOrder order, IReadOnlyCollection<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var on = await NamesOnAsync(db, lines.Select(l => l.RecordId).Distinct().ToList(), cancellationToken);
        var ids = on.Values.SelectMany(n => n).Distinct().ToList();
        var past = await CourtOrderPastValues.ReadAsync(db, ids, cancellationToken);
        var held = past.Select(p => p.Key.NameId).Distinct().ToList();
        // Deleted name records too: one still holds its number, and can be restored.
        var names = ids.Count == 0
            ? []
            : await db.Names.IgnoreQueryFilters(PastDeletedAndMarks).AsNoTracking().Where(n => ids.Contains(n.Id) && n.JurisdictionId == order.JurisdictionId)
                .Where(n => n.FbiNumber != null || n.LocalNumber != null || n.FingerprintClassification != null || n.ModusOperandi != null || held.Contains(n.Id))
                .Select(n => new { n.Id, n.FbiNumber, n.LocalNumber, n.FingerprintClassification, n.ModusOperandi })
                .ToDictionaryAsync(n => n.Id, cancellationToken);
        // A name has rows here only while every record it is on is closed (JuvenileOnlyNameRecord), and a reader opens it by one of their own agency. One on a
        // removed entry alone can have none of this agency. Its own row, of a record that is gone, opens it to a custodian where a court had sealed that record, and else to nobody.
        var holding = names.Keys.ToList();
        var closedOn = holding.Count == 0
            ? []
            : await db.JuvenileOnlyNameRecords.AsNoTracking().Where(j => holding.Contains(j.NameId)).Select(j => new { j.NameId, j.AgencyId, j.RecordType, j.RecordDeleted }).ToListAsync(cancellationToken);
        var nobodys = closedOn.GroupBy(j => j.NameId).Where(g => g.All(j => j.AgencyId != order.AgencyId || (j.RecordType == CourtOrders.NameRecord && j.RecordDeleted))).Select(g => g.Key).ToHashSet();
        var read = new Dictionary<Guid, IReadOnlyList<CourtOrderNameFieldRead>>();
        foreach (var line in lines)
            read[line.Id] = (on.GetValueOrDefault(line.RecordId) ?? []).Order().Where(names.ContainsKey).Select(id => names[id])
                .SelectMany(n => new (string Field, string? Value)[]
                {
                    (CourtOrders.NameFbiNumber, n.FbiNumber), (CourtOrders.NameLocalNumber, n.LocalNumber),
                    (CourtOrders.NameFingerprintClassification, n.FingerprintClassification), (CourtOrders.NameModusOperandi, n.ModusOperandi),
                }.Select(f => (f.Field, Value: string.IsNullOrEmpty(f.Value) ? null : f.Value,
                        Past: past[(n.Id, f.Field)].GroupBy(CourtOrderPastValues.Of, StringComparer.Ordinal).Where(g => g.Key != f.Value).ToList()))
                    .Where(f => f.Value is not null || f.Past.Count > 0)
                    .Select(f => new CourtOrderNameFieldRead(
                        n.Id, f.Field, f.Value, f.Past.Select(g => (IReadOnlyList<IndexFact>)g.ToList()).ToList(),
                        DigestOf(n.Id, f.Field, f.Value, f.Past.Select(g => g.OrderBy(x => x.RecordedAtUtc).ThenBy(x => x.Id).First().Id).ToList()),
                        nobodys.Contains(n.Id))))
                .ToList();
        return read;
    }

    /// <summary>
    /// The names on each of <paramref name="recordIds"/> (reports, arrests, citations, field contacts), by every way a record names one, and the records merged
    /// with it: as the stamper finds them when it closes a name with its records (<c>JuvenileOnlyNames</c>), and by a removed entry too, which the stamper
    /// does not count. A case names nobody by itself: its report, which the order seals with it, does. Read past deleted rows and marks, within the
    /// agency unless <paramref name="past"/> says otherwise.
    /// </summary>
    /// <param name="filingsLeftOut">Filings that are as good as gone: whom one of them is against is not on its report for that.</param>
    internal static async Task<Dictionary<Guid, HashSet<Guid>>> NamesOnAsync(
        IApplicationDbContext db, List<Guid> recordIds, CancellationToken cancellationToken, string[]? past = null, IReadOnlyCollection<Guid>? filingsLeftOut = null)
    {
        past ??= PastDeletedAndMarks;
        filingsLeftOut ??= [];
        var on = recordIds.Distinct().ToDictionary(id => id, _ => new HashSet<Guid>());
        void Add(Guid record, Guid? name)
        {
            if (name is { } id && on.TryGetValue(record, out var names))
                names.Add(id);
        }
        if (on.Count == 0)
            return on;
        foreach (var i in await db.NameInvolvements.IgnoreQueryFilters(past).AsNoTracking().Where(i => recordIds.Contains(i.OwnerId))
                     .Select(i => new { i.OwnerId, i.NameId }).Distinct().ToListAsync(cancellationToken))
            Add(i.OwnerId, i.NameId);
        foreach (var a in await db.Arrests.IgnoreQueryFilters(past).AsNoTracking().Where(a => recordIds.Contains(a.Id)).Select(a => new { a.Id, a.NameId }).ToListAsync(cancellationToken))
            Add(a.Id, a.NameId);
        foreach (var c in await db.Citations.IgnoreQueryFilters(past).AsNoTracking().Where(c => recordIds.Contains(c.Id))
                     .Select(c => new { c.Id, c.DefendantNameId }).ToListAsync(cancellationToken))
            Add(c.Id, c.DefendantNameId);
        foreach (var o in await db.Incidents.IgnoreQueryFilters(past).AsNoTracking().Where(i => recordIds.Contains(i.Id))
                     .SelectMany(i => i.Offenders, (i, o) => new { i.Id, o.NameId }).ToListAsync(cancellationToken))
            Add(o.Id, o.NameId);
        foreach (var v in await db.Incidents.IgnoreQueryFilters(past).AsNoTracking().Where(i => recordIds.Contains(i.Id))
                     .SelectMany(i => i.Victims, (i, v) => new { i.Id, v.NameId }).ToListAsync(cancellationToken))
            Add(v.Id, v.NameId);
        foreach (var p in await db.FieldContacts.IgnoreQueryFilters(past).AsNoTracking().Where(c => recordIds.Contains(c.Id))
                     .SelectMany(c => c.Persons, (c, p) => new { c.Id, p.NameId }).ToListAsync(cancellationToken))
            Add(p.Id, p.NameId);
        foreach (var p in await db.PropertyInvolvements.IgnoreQueryFilters(past).AsNoTracking().Where(p => recordIds.Contains(p.OwnerId) && p.OwnerNameId != null)
                     .Select(p => new { p.OwnerId, p.OwnerNameId }).Distinct().ToListAsync(cancellationToken))
            Add(p.OwnerId, p.OwnerNameId);
        foreach (var v in await db.VehicleInvolvements.IgnoreQueryFilters(past).AsNoTracking()
                     .Where(v => recordIds.Contains(v.OwnerId) && (v.DriverNameId != null || v.OwnerNameId != null))
                     .Select(v => new { v.OwnerId, v.DriverNameId, v.OwnerNameId }).ToListAsync(cancellationToken))
        {
            Add(v.OwnerId, v.DriverNameId);
            Add(v.OwnerId, v.OwnerNameId);
        }
        foreach (var f in await db.CaseFilings.IgnoreQueryFilters(past).AsNoTracking().Where(f => recordIds.Contains(f.IncidentId) && !filingsLeftOut.Contains(f.Id))
                     .Select(f => new { f.IncidentId, f.DefendantNameId }).Distinct().ToListAsync(cancellationToken))
            Add(f.IncidentId, f.DefendantNameId);

        var merged = await MergedWithAsync(db, on.Values.SelectMany(n => n).ToHashSet(), cancellationToken);
        foreach (var names in on.Values)
            foreach (var name in names.ToList())
                names.UnionWith(merged.GetValueOrDefault(name) ?? []);
        return on;
    }

    /// <summary>Each of <paramref name="names"/> with every name record merged with it, itself among them. A name that was never merged stands for itself.</summary>
    internal static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> PeopleAsync(IApplicationDbContext db, HashSet<Guid> names, CancellationToken cancellationToken)
    {
        var people = new Dictionary<Guid, HashSet<Guid>>(await MergedWithAsync(db, names, cancellationToken));
        foreach (var name in names)
            people.TryAdd(name, [name]);
        return people;
    }

    /// <summary>
    /// For each of <paramref name="names"/> that was merged with others, every record of that person: the one that stands and those retired into it, each of
    /// which can still be opened and holds the number it had.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> MergedWithAsync(IApplicationDbContext db, HashSet<Guid> names, CancellationToken cancellationToken)
    {
        var known = names.ToHashSet();
        var frontier = names.ToList();
        var merges = new HashSet<(Guid Retired, Guid Into)>();
        while (frontier.Count > 0)
        {
            var asked = frontier;
            var found = await db.Names.IgnoreQueryFilters(PastDeletedAndMarks).AsNoTracking()
                .Where(n => n.MergedIntoNameId != null && (asked.Contains(n.Id) || asked.Contains(n.MergedIntoNameId.Value)))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToListAsync(cancellationToken);
            merges.UnionWith(found.Select(m => (m.Id, m.Into)));
            frontier = found.SelectMany(m => new[] { m.Id, m.Into }).Where(known.Add).Distinct().ToList();
        }

        var people = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var (retired, into) in merges)
        {
            var person = people.GetValueOrDefault(into) ?? [into];
            person.UnionWith(people.GetValueOrDefault(retired) ?? [retired]);
            foreach (var id in person)
                people[id] = person;
        }
        return people;
    }
}
