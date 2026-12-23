using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Exports the field contact list to CSV (roadmap 1.17 PR 4c, D9, D22), as every list is (1.7): the list's own page query, sent page
/// by page, so the file holds the contacts the caller sees on the page and no other, one person on each row and nothing of
/// anyone else. A search is not exported: only the list.
/// <para>
/// As in every file that leaves (1.19, D26), a victim with a pseudonym in force on a linked incident is written by it, and
/// their address withheld, whoever exports; and a juvenile's row is withheld and counted.
/// </para>
/// </summary>
/// <param name="Query">The list's filters; its page number and size are ignored.</param>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportFieldContactListCommand(GetFieldContactsPageQuery Query) : IRequest<CsvExport>;

public sealed class ExportFieldContactListValidator : AbstractValidator<ExportFieldContactListCommand>
{
    public ExportFieldContactListValidator() => RuleFor(x => x.Query).NotNull();
}

public sealed class ExportFieldContactListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportFieldContactListCommand, CsvExport>
{
    private readonly ISender _sender = sender;

    public async Task<CsvExport> Handle(ExportFieldContactListCommand request, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken);
        var q = request.Query;
        var description = ExportShapes.Describe(
            ("kind", q.Kinds is { Count: > 0 } kinds ? string.Join(", ", kinds.Distinct().Select(FieldContactKinds.Label)) : null),
            ("reason", q.ReasonId), ("reason for the stop", q.StopReason), ("status", q.Status?.ToString()),
            ("awaiting review", q.AwaitingReviewOnly ? true : null), ("reporting officer", q.ReportingOfficerUserId),
            ("from", Day(q.From)), ("to", Day(q.To)), ("with stop data", q.HasStopData), ("deleted", q.DeletedOnly ? true : null))
            + "; newest first";
        // The agency's words for what a person was to the contact, as the list has them.
        var roles = (await _sender.Send(new GetFieldContactOptionsQuery(), cancellationToken)).PersonRoles.ToDictionary(r => r.Value, r => r.Label);

        return await Exporter.ExportAsync(Shape(Context, new RowFacts(Db), roles),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize, AsRecorded = true }, ct),
            description, cancellationToken);
    }

    private static DateTime? Day(DateOnly? day) => day?.ToDateTime(TimeOnly.MinValue);

    private static ExportShape<FieldContactListItemDto> Shape(
        ExportContextHolder c, RowFacts facts, IReadOnlyDictionary<FieldContactPersonRole, string> roles) => new(
        RecordOutputs.FieldContactList, AuditSubjects.FieldContact, "field-contacts",
        ["Record", "When", "Kind", "Reason", "Person", "Role", "Place", "Officer", "Status"],
        r => [r.RecordNumber.ToString(CultureInfo.InvariantCulture), r.ContactedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
              FieldContactKinds.Label(r.Kind), r.Reason, facts.PersonCell(r), r.Person is { } p ? roles.GetValueOrDefault(p.Role, p.Role.ToString()) : null,
              facts.PlaceCell(r), r.Officer, Standing(r)],
        r => new ExportedRecord(AuditSubjects.FieldContact, r.Id, r.RecordNumber),
        (r, ctx) => facts.IsJuveniles(r, ctx.AdultCriminalAge),
        facts.LoadAsync);

    /// <summary>Where the contact stands, in the list's words.</summary>
    private static string Standing(FieldContactListItemDto r) =>
        r.IsDeleted ? "Deleted"
        : r.Status == FieldContactStatus.Draft ? "Draft"
        : r.IsReviewed ? "Reviewed"
        : r.AwaitsReview ? "Awaiting review" : "Submitted";

    /// <summary>What decides each row's person and place in a file: read for the whole file before it is written, and never put in it.</summary>
    private sealed class RowFacts(IApplicationDbContext db)
    {
        private readonly LinkedRecordFacts _names = new(db);
        private readonly ExportPseudonyms _pseudonyms = new(db);
        private Dictionary<Guid, FieldContactPerson> _people = [];
        private Dictionary<Guid, Guid?> _places = [];
        private IReadOnlySet<Guid> _typedPlaces = new HashSet<Guid>();
        private HashSet<Guid> _juveniles = [];

        public async Task LoadAsync(IReadOnlyList<FieldContactListItemDto> rows, CancellationToken cancellationToken)
        {
            var ids = rows.Select(r => r.Id).ToList();
            var contacts = db.FieldContacts.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(db.Access)
                .Where(c => ids.Contains(c.Id));
            // The person a row names: the first, as FieldContactPresenter.RowsAsync takes them.
            _people = await contacts.SelectMany(c => c.Persons, (c, p) => p).Where(p => p.Sequence == 1)
                .ToDictionaryAsync(p => p.FieldContactId, cancellationToken);
            _places = await contacts.Select(c => new { c.Id, c.LocationId }).ToDictionaryAsync(c => c.Id, c => c.LocationId, cancellationToken);
            _typedPlaces = await PrintedPlace.TypedAsync(db, _places.Values, cancellationToken);
            var incidents = await contacts.SelectMany(c => c.Links, (c, l) => new { l.FieldContactId, l.RecordType, l.RecordId })
                .Where(l => l.RecordType == InvolvementOwnerTypes.Incident).ToListAsync(cancellationToken);
            await _pseudonyms.LoadAsync(incidents.Select(l => (l.FieldContactId, l.RecordId)), cancellationToken);
            await _names.LoadAsync(_people.Values.Select(p => p.NameId), [], cancellationToken);
            _juveniles = (await db.RestrictedRecords
                .Where(r => r.RecordType == RestrictableRecordTypes.FieldContact && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0
                    && ids.Contains(r.RecordId))
                .Select(r => r.RecordId).ToListAsync(cancellationToken)).ToHashSet();
        }

        /// <summary>
        /// The contact is restricted as a juvenile's, for anyone on it in a role the agency restricts for; or the person on the row
        /// was a juvenile then, whatever their role: this file names them.
        /// </summary>
        public bool IsJuveniles(FieldContactListItemDto row, int adultAge) => _juveniles.Contains(row.Id)
            || (_people.TryGetValue(row.Id, out var p) && JuvenileRule.IsJuvenile(
                [p.Snapshot?.DateOfBirth, _names.BirthOf(p.NameId)], p.EstimatedAgeHigh, [row.ContactedAt.DateTime], adultAge));

        public string? PersonCell(FieldContactListItemDto row)
        {
            if (row.Person is null)
                return null;
            // A contact changed, or hidden from the caller, since its row was read: what decides its cell is not known.
            if (!_people.TryGetValue(row.Id, out var p))
                return PseudonymSubstitution.WithheldCell;
            var printed = p.Snapshot is { } copy ? ScreenSubstitution.PrintedName(copy.FirstName, copy.MiddleName, copy.LastOrBusinessName) : null;
            return _pseudonyms.For(row.Id).NameCell(p.NameId, printed, p.Snapshot?.DateOfBirth) ?? row.Person.Name ?? "Not identified";
        }

        /// <summary>As <see cref="PersonCell"/>: a contact hidden from the caller since its row was read has its place withheld.</summary>
        public string? PlaceCell(FieldContactListItemDto row) =>
            row.Place is not { } place ? null
            : !_places.TryGetValue(row.Id, out var at) ? PseudonymSubstitution.WithheldCell
            : _pseudonyms.For(row.Id).PlaceCell(at, new PrintedPlace(place, at is { } id && _typedPlaces.Contains(id)));
    }
}
