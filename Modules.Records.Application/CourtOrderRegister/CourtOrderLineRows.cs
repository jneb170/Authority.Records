using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The details learned from the record of a line that takes a wrongly named person off it (roadmap 1.20 PR 8, D17), which stand on
/// somebody else's name record: an alias, a date of birth, a number, an address, a vehicle. Each can be about whoever was really arrested or about the
/// wrongly named person, so a person says which. So can what a detail said before, when another record has put it right since (roadmap 1.29). It is a view of the order, and the audit row names nothing else (D21).
/// </summary>
/// <remarks>Read by whoever reads the order: the second person confirms what was decided here with the scope (D32).</remarks>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderLineRowsQuery(Guid Id, Guid LineId) : IRequest<CourtOrderLineRowsDto?>;

/// <param name="Version">The order's version, sent back with a decision.</param>
/// <param name="GoWithThePerson">How many such details are on the wrongly named person's own name records: they are deleted with the order, and nobody decides them.</param>
/// <param name="Hidden">Details the caller may not read, counted: somebody who may has to decide them.</param>
/// <param name="HiddenUndecided">Of those, the ones nobody has decided.</param>
public sealed record CourtOrderLineRowsDto(string Version, int GoWithThePerson, int Hidden, int HiddenUndecided, IReadOnlyList<CourtOrderLineRowDto> Rows);

/// <param name="Kind">One of <see cref="CourtOrderLineRowKinds.All"/>.</param>
/// <param name="NameId">The name record the detail is on; <paramref name="NameRecordNumber"/> and <paramref name="Name"/> are that record's.</param>
/// <param name="NameRecordNumber">Null, like <paramref name="Name"/>, for a deleted name record when the caller may not see deleted names: the detail is theirs to decide all the same.</param>
/// <param name="Text">The detail in words, and what it said before that the same record gave; a date in it is year, month and day.</param>
/// <param name="IsRemoved">The detail was taken off the name record since. It is still kept there as history, so it is decided too.</param>
/// <param name="Digest">Says which content was read: a decision about another is refused, and one made before the detail changed no longer holds.</param>
/// <param name="AllowedDecisions">Keep, Delete, and Move where the line names somebody who takes the person's place and the detail is not on their name record. Delete alone where a merge has put the detail on the wrongly named person's own name record since it was decided.</param>
/// <param name="SuggestedDecision">Delete where the detail repeats, or repeated before, the wrongly named person's name, date of birth or a number of theirs. It decides nothing.</param>
/// <param name="Decision">Null while nobody has decided it, or since it changed.</param>
public sealed record CourtOrderLineRowDto(
    Guid RowId, string Kind, Guid NameId, long? NameRecordNumber, string? Name, bool IsNameDeleted, string Text, bool IsRemoved, DateTime RecordedAtUtc, string Digest,
    IReadOnlyList<string> AllowedDecisions, string? SuggestedDecision, string? Decision);

/// <summary>The kinds of detail that say which record they were learned from.</summary>
public static class CourtOrderLineRowKinds
{
    /// <summary>A height, a weight, or a color of hair, eyes or skin that the record gave, each by itself (roadmap 1.29, PR 2b-1).</summary>
    public const string Descriptor = "Descriptor";

    /// <summary>A person linked to a vehicle.</summary>
    public const string VehicleLink = "VehicleLink";

    /// <summary>What a name record said before (roadmap 1.29), where the detail has another source, or none, since: nobody is shown it with the detail.</summary>
    public const string PastValue = "PastValue";

    public static readonly IReadOnlyList<string> All = [.. NameProfileItemKinds.All, Descriptor, VehicleLink, PastValue];

    /// <summary>The table of each kind, as <see cref="CourtOrderStoreCatalog"/> names it.</summary>
    public static string TableOf(string kind) => kind switch
    {
        NameProfileItemKinds.Alias => "NameAliases",
        NameProfileItemKinds.AdditionalDateOfBirth => "NameAdditionalDatesOfBirth",
        NameProfileItemKinds.Identifier => "NameIdentifiers",
        NameProfileItemKinds.ScarMarkTattoo => "NameScarsMarksTattoos",
        NameProfileItemKinds.Address => "NameAddresses",
        NameProfileItemKinds.Email => "NameEmails",
        NameProfileItemKinds.Employer => "NameEmployers",
        NameProfileItemKinds.OrganizationContact => "NameOrganizationContacts",
        VehicleLink => "VehiclePersonLinks",
        Descriptor or PastValue => "IndexFacts",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of detail."),
    };
}

/// <summary>One detail and what was decided of it.</summary>
/// <param name="Digest">The digest the detail was shown with.</param>
/// <param name="Decision">One of <see cref="CourtOrders.RowDecisions"/>.</param>
public sealed record CourtOrderLineRowInput(
    [property: AuditRedact(AuditMask.Omit)] Guid RowId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] string Decision);

/// <summary>
/// Decides details learned from a line's record (D17): each stays on the name record it is on, goes to the one who takes the person's place, or is deleted
/// as the wrongly named person's when the order is carried out. Nothing changes before that. The decisions are part of the scope: like a change to
/// a line, they open a scope that was declared or confirmed.
/// </summary>
/// <remarks>
/// What was decided, and of which detail, is left out of the audit trail like the record itself (D21, D25). Whose a detail is was judged for the people and the
/// mistake the line named when it was read, so the version is required: the line can name others by now.
/// </remarks>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record DecideCourtOrderLineRowsCommand(
    Guid Id,
    Guid? ExpectedVersion,
    Guid LineId,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<CourtOrderLineRowInput> Rows) : IRequest;

public sealed class GetCourtOrderLineRowsValidator : AbstractValidator<GetCourtOrderLineRowsQuery>
{
    public GetCourtOrderLineRowsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class DecideCourtOrderLineRowsValidator : AbstractValidator<DecideCourtOrderLineRowsCommand>
{
    public DecideCourtOrderLineRowsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.Rows).NotEmpty().Must(r => r is null || r.Count <= CourtOrders.MaxLineRowsPerRequest)
            .WithMessage($"Decide at most {CourtOrders.MaxLineRowsPerRequest} details at once.");
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the version the details were read with.");
        RuleForEach(x => x.Rows).NotNull().ChildRules(r =>
        {
            r.RuleFor(x => x.RowId).NotEmpty();
            r.RuleFor(x => x.Digest).NotEmpty().Length(CourtOrders.DigestLength);
            r.RuleFor(x => x.Decision).Must(d => CourtOrders.RowDecisions.Contains(d))
                .WithMessage($"Use one of: {string.Join(", ", CourtOrders.RowDecisions)}.");
        });
    }
}

public sealed class GetCourtOrderLineRowsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, CourtOrderRecordTrail trail)
    : IRequestHandler<GetCourtOrderLineRowsQuery, CourtOrderLineRowsDto?>
{
    public async Task<CourtOrderLineRowsDto?> Handle(GetCourtOrderLineRowsQuery request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access).FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        if (order?.ScopeLines.FirstOrDefault(l => l.Id == request.LineId) is not { } line)
            return null;
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, line.Id, cancellationToken);

        var read = await CourtOrderLineRowReading.ReadAsync(db, currentUser, access, line, cancellationToken);
        var shown = read.Shown.Select(r => r.RowId).ToHashSet();
        var hidden = read.ToDecide.Where(r => !shown.Contains(r.RowId)).ToList();
        var person = await CourtOrderPersonDetails.ReadAsync(db, access, order, line.RecordId, read.People, cancellationToken);
        if (read.Shown.Count > 0)
            await RecordShownAsync(line, read, cancellationToken);
        return new CourtOrderLineRowsDto(
            order.ContentVersion.ToString(), read.OnTheirRecords, hidden.Count, hidden.Count(r => CourtOrderSourcedRows.DecisionOn(line, r, read.People) is null),
            read.Shown.Select(r => (Row: r, OnName: read.Words.Names[r.NameId]))
                .OrderBy(x => x.OnName.Number).ThenBy(x => CourtOrderLineRowKinds.All.ToList().IndexOf(x.Row.Kind)).ThenBy(x => x.Row.RecordedAtUtc).ThenBy(x => x.Row.Field, StringComparer.Ordinal).ThenBy(x => x.Row.RowId)
                .Select(x => new CourtOrderLineRowDto(
                    x.Row.RowId, x.Row.Kind, x.Row.NameId, x.OnName.Number, x.OnName.Name, x.OnName.IsDeleted, x.Row.Text(read.Words), x.Row.IsRemoved, x.Row.RecordedAtUtc, x.Row.Digest,
                    CourtOrderSourcedRows.Allowed(line, x.Row, read.People), x.Row.Past.Select(p => p.Value).Append(x.Row.Value).Any(person.AreIn) ? CourtOrders.DeleteRow : null,
                    CourtOrderSourcedRows.DecisionOn(line, x.Row, read.People)))
                .ToList());
    }

    /// <summary>
    /// What a restricted record put on the name index was shown, and with it a victim's true name where one is on the list: both are in the trail on rows of
    /// the record's own, as when its texts are read for an order (<see cref="CourtOrderRecordTrail"/>). So is each name record the details stand on, one of
    /// which can be held for a court order (D29), under a correlation id of its own.
    /// </summary>
    private async Task RecordShownAsync(CourtOrderScopeLine line, CourtOrderLineRowsRead read, CancellationToken cancellationToken)
    {
        // A detail is learned from a report, an arrest or a citation, never from a case.
        var opened = line.RecordType switch
        {
            CourtOrders.ArrestRecord => (Subject: AuditSubjects.Arrest, Request: nameof(GetArrestByIdQuery)),
            CourtOrders.CitationRecord => (Subject: AuditSubjects.Citation, Request: nameof(GetCitationByIdQuery)),
            _ => (Subject: AuditSubjects.Incident, Request: nameof(GetIncidentByIdQuery)),
        };
        var people = read.Shown.SelectMany(CourtOrderSourcedRows.People).Distinct().ToList();
        var scope = trail.OpenScope();
        using (AuditScope.Enter(scope))
            foreach (var person in people)
                read.Screen.Person(person);
        await trail.RecordOpenAsync(AuditSubject.ById(opened.Subject, line.RecordId), (opened.Request, AuditKind.View), scope, cancellationToken);
        foreach (var person in people)
            await trail.RecordOpenAsync(AuditSubject.ById(AuditSubjects.Name, person), (nameof(GetNameByIdQuery), AuditKind.View), trail.OpenScope(), cancellationToken);
    }
}

public sealed class DecideCourtOrderLineRowsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<DecideCourtOrderLineRowsCommand>
{
    public async Task Handle(DecideCourtOrderLineRowsCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.EnsureBeforeCarryOut();
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, request.LineId, cancellationToken);
        if (order.ScopeLines.FirstOrDefault(l => l.Id == request.LineId) is { Disposition: CourtOrders.ReIdentify } line)
        {
            await CourtOrderRules.RequireMayDecideOnAsync(db, currentUser, access, order, [(line.RecordType, line.RecordId)], cancellationToken);
            var read = await CourtOrderLineRowReading.ReadAsync(db, currentUser, access, line, cancellationToken);
            foreach (var given in request.Rows)
            {
                // One the caller may not read and one that is not there get the same answer.
                var row = read.Shown.FirstOrDefault(r => r.RowId == given.RowId)
                    ?? throw new DomainException(CourtOrders.RowsCode, "A detail named is not among those you can decide on this record. Read them again.");
                if (row.Digest != given.Digest)
                    throw new DomainException(CourtOrders.RowsCode, "A detail has changed since it was shown. Read them again before deciding.");
                if (!CourtOrderSourcedRows.Allowed(line, row, read.People).Contains(given.Decision))
                    throw new DomainException(CourtOrders.RowsCode, read.People.Contains(row.NameId)
                        ? "A detail named is on the wrongly named person's own name record now, so it goes with them. If it is somebody else's, put it on their name record first."
                        : "A detail named cannot be moved: the line names nobody who takes the person's place, it is on their name record already, it is an organization's contact, or it is "
                          + "what a record said before.");
            }
        }
        order.DecideRows(request.LineId, request.Rows.Select(r => new CourtOrderRowChoice(r.RowId, r.Digest, r.Decision)).ToList());
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>What was learned from one line's record, and what of it the caller may read.</summary>
/// <param name="People">Every name record of the wrongly named person.</param>
/// <param name="OnTheirRecords">How many details are on those: they go with the order. What their records said before goes as well, and is not counted: no page lists it.</param>
internal sealed record CourtOrderLineRowsRead(
    IReadOnlySet<Guid> People, int OnTheirRecords, IReadOnlyList<CourtOrderSourcedRow> ToDecide, IReadOnlyList<CourtOrderSourcedRow> Shown,
    CourtOrderRowWords Words, ScreenSubstitution Screen);

internal static class CourtOrderLineRowReading
{
    public static async Task<CourtOrderLineRowsRead> ReadAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrderScopeLine line, CancellationToken cancellationToken)
    {
        // A line that takes nobody off a record has nothing to decide.
        if (line is not { Disposition: CourtOrders.ReIdentify, PersonNameId: { } person })
            return new CourtOrderLineRowsRead(new HashSet<Guid>(), 0, [], [], new CourtOrderRowWords(
                new Dictionary<Guid, CourtOrderRowName>(), new Dictionary<Guid, string>(), new Dictionary<Guid, string>(), new Dictionary<Guid, string>()),
                ScreenSubstitution.Nothing);
        var people = await CourtOrderInvolvements.PersonAsync(db, access, person, cancellationToken);
        var rows = await CourtOrderSourcedRows.ReadAsync(db, access, CourtOrderSourcedRows.PeopleOn([line], _ => people), cancellationToken);
        var toDecide = CourtOrderSourcedRows.ToDecide(line, rows, people).ToList();
        var (shown, words, screen) = await CourtOrderSourcedRows.ShownAsync(db, user, access, line, toDecide, cancellationToken);
        return new CourtOrderLineRowsRead(people, rows.Except(toDecide).Count(r => r.Kind != CourtOrderLineRowKinds.PastValue), toDecide, shown, words, screen);
    }

    /// <summary>Whether <paramref name="order"/> has a detail to decide that the caller may not read: a scope with one is not theirs to confirm (D32).</summary>
    public static async Task<bool> HidesAnyAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var lines = order.ScopeLines.Where(l => l is { Disposition: CourtOrders.ReIdentify, PersonNameId: not null }).ToList();
        if (lines.Count == 0)
            return false;
        var people = await CourtOrderInvolvements.PeopleAsync(db, access, lines.Select(l => l.PersonNameId!.Value).ToList(), cancellationToken);
        var rows = await CourtOrderSourcedRows.ReadAsync(db, access, CourtOrderSourcedRows.PeopleOn(lines, id => people[id]), cancellationToken);
        foreach (var line in lines)
        {
            var toDecide = CourtOrderSourcedRows.ToDecide(line, rows, people[line.PersonNameId!.Value].ToHashSet()).ToList();
            if (toDecide.Count > 0 && (await CourtOrderSourcedRows.ShownAsync(db, user, access, line, toDecide, cancellationToken)).Rows.Count < toDecide.Count)
                return true;
        }
        return false;
    }
}
