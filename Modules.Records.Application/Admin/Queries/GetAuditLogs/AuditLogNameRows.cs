using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Commands.UnclearAttachmentOfProtectedNames;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows about a name record (a person, an organization): the name, a merge, a possible duplicate or a proposed
/// update of it, a file or a photo on it; and every search of the name index, whatever it found. To a reader who may not see
/// every protected victim's true name (<see cref="AuditLogPseudonyms.WithholdsNameRows"/>), each keeps who did what to which
/// record and when, and its text is withheld (roadmap 1.27; the owner's ruling of 22 December 2026).
/// </summary>
/// <remarks>
/// Every name's rows are shown alike, protected or not, and nothing here reads which names are protected. Withholding only the
/// protected ones' marked them: with their numbers left out, the "created" rows skipped exactly those numbers. So a rule that
/// treats one name's row differently from another's must not be added here. A row only a protected name gets is left out of
/// what such a reader is given, its text withheld or not (<see cref="WithoutThoseOnlyAProtectedNameGets"/>).
/// </remarks>
internal static class AuditLogNameRows
{
    /// <summary>The text shown instead of such a row's own, the same for every name.</summary>
    public const string WithheldMessage =
        "This entry is about a name record or a search for one. What it says is shown only to those who may see a protected victim's name.";

    private static readonly string[] NameTypes =
        [AuditSubjects.Name, AuditSubjects.NameMerge, AuditSubjects.NameDuplicate, AuditSubjects.NameProposedUpdate];

    /// <summary>
    /// The searches and lists of the name index (<c>NameRowTests</c> holds them to those there are). What was typed is a person's
    /// name, and one that leaves a protected victim out for its caller finds nothing, or a record of another type first, where it
    /// would have found any other name: so each is a row about names whatever it returned.
    /// </summary>
    internal static readonly string[] NameLookups =
    [
        nameof(SearchAllQuery), nameof(GetNamesPageQuery), nameof(SearchNamesQuery), nameof(GetNamesByJurisdictionQuery),
        nameof(FindNameMatchesQuery), nameof(GetNameDuplicateCandidatesQuery), nameof(ExportNameListCommand),
    ];

    /// <summary>What is asked only of a file that a victim's pseudonym withholds: to clear it, or to take the clearance back.</summary>
    private static readonly string[] ClearancesOfProtectedNames =
    [
        AuditEventTypeFormatter.FromType(typeof(AttachmentClearedOfProtectedNamesDomainEvent)),
        AuditEventTypeFormatter.FromType(typeof(AttachmentClearanceWithdrawnDomainEvent)),
        nameof(ClearAttachmentOfProtectedNamesCommand), nameof(UnclearAttachmentOfProtectedNamesCommand),
    ];

    /// <summary>
    /// The record types whose own screens show the people on them by their true names (the owner's rulings of 6 and 7 December
    /// 2026): a row of one that names a person is that record's, and those tied to a protected incident are withheld with it
    /// (<see cref="AuditLogPseudonyms.WithheldRowsAsync"/>).
    /// </summary>
    internal static readonly string[] OtherRecordTypes =
    [
        AuditSubjects.Incident, AuditSubjects.Arrest, AuditSubjects.Citation, AuditSubjects.FieldContact, AuditSubjects.Case,
        AuditSubjects.CaseFiling, AuditSubjects.CaseTask, AuditSubjects.CaseActivity, AuditSubjects.Involvement,
        AuditSubjects.Narrative, AuditSubjects.ProtectionOrder, AuditSubjects.Warrant, AuditSubjects.Vehicle,
        AuditSubjects.PropertyItem, AuditSubjects.Location,
    ];

    /// <summary>How a payload names a name as the owner of a file or photo, and as the subject of a print or download.</summary>
    private const string OwnedByAName = "\"OwnerType\":\"" + AuditSubjects.Name + "\"";
    private const string OutputOfAName = "\"SubjectRecordType\":\"" + AuditSubjects.Name + "\"";
    private const string OutputOfTheNameList = "\"OutputType\":\"" + RecordOutputs.NameList + "\"";

    /// <summary>A search of the search box whose first result, if any, is no name.</summary>
    private static readonly Expression<Func<AuditLogReadModel, bool>> SearchForAThing =
        x => x.EventType == nameof(SearchAllQuery) && !NameTypes.Contains(x.RecordType);

    /// <summary><paramref name="query"/> without the rows about a name: for a filter that would say what one holds.</summary>
    /// <param name="keepSearchesForThings">
    /// Keeps the search box's rows that found no name first: who searched a plate or a serial number is asked by that alone, and
    /// a row found by one says no more of a name.
    /// </param>
    public static IQueryable<AuditLogReadModel> LeftOutOf(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, bool keepSearchesForThings = false)
    {
        var about = AboutAName(db);
        return query.Where(Not(keepSearchesForThings ? Both(about, Not(SearchForAThing)) : about));
    }

    /// <summary>
    /// <paramref name="query"/> without the rows about a name that a protected one gets and another does not. A request that
    /// showed a holder a protected victim's true name is always recorded (roadmap 1.27), so a change that wrote its change rows
    /// has a second, succeeded row only then, and a reference read has a row only then; and only a file a pseudonym withholds is
    /// cleared, or refused it. A change that succeeded and changed nothing, of any name, goes with them.
    /// </summary>
    public static IQueryable<AuditLogReadModel> WithoutThoseOnlyAProtectedNameGets(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query)
    {
        var clearances = ClearancesOfProtectedNames;
        var reference = AuditCategories.Of(AuditKind.Reference);
        // The cheap conditions first: every page of the log runs this over every row its filters leave.
        return query.Where(Not(Both(
            x => clearances.Contains(x.EventType)
                || ((x.Category == AuditCategories.Command || x.Category == reference) && x.Outcome == AuditOutcomes.Succeeded),
            AboutAName(db))));
    }

    private static Expression<Func<AuditLogReadModel, bool>> Not(Expression<Func<AuditLogReadModel, bool>> rule) =>
        Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.Not(rule.Body), rule.Parameters);

    private static Expression<Func<AuditLogReadModel, bool>> Both(
        Expression<Func<AuditLogReadModel, bool>> first, Expression<Func<AuditLogReadModel, bool>> second) =>
        Expression.Lambda<Func<AuditLogReadModel, bool>>(
            Expression.AndAlso(first.Body, ReplacingExpressionVisitor.Replace(second.Parameters[0], first.Parameters[0], second.Body)),
            first.Parameters);

    /// <summary>The ids of the rows among <paramref name="rows"/> about a name, by the same rule as <see cref="LeftOutOf"/>.</summary>
    public static async Task<HashSet<Guid>> AmongAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToList();
        return [.. await db.AuditLogReadModels.AsNoTracking().Where(r => ids.Contains(r.Id)).Where(AboutAName(db))
            .Select(r => r.Id).ToListAsync(cancellationToken)];
    }

    /// <summary>The rule, with the files and photos on a name read past the filters: a removed or unlinked one's rows stay.</summary>
    public static Expression<Func<AuditLogReadModel, bool>> AboutAName(IApplicationDbContext db)
    {
        string[] filters = [QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency];
        var photos = db.MugshotLinks.IgnoreQueryFilters(filters).Where(l => l.OwnerType == MugshotOwnerTypes.Name);
        return AboutAName(
            db.Attachments.IgnoreQueryFilters(filters).Where(a => a.OwnerType == AttachmentOwnerTypes.Name).Select(a => a.Id),
            photos.Select(l => l.Id),
            photos.Select(l => l.MugshotId));
    }

    /// <summary>
    /// A row about a name: typed as one or as a part of one; a lookup of the name index, or its list exported; about a file or a
    /// photo on one; saying that a name owns or is the subject of what it is about; or, for a refused change or a comparison,
    /// listing a name among its records. A list of other records is theirs, though it was asked for by a person's name.
    /// </summary>
    internal static Expression<Func<AuditLogReadModel, bool>> AboutAName(
        IQueryable<Guid> files, IQueryable<Guid> photoLinks, IQueryable<Guid> photos)
    {
        var nameTypes = NameTypes;
        var lookups = NameLookups;
        var others = OtherRecordTypes;
        return x => nameTypes.Contains(x.RecordType)
            || lookups.Contains(x.EventType)
            || (!others.Contains(x.RecordType)
                && ((x.RecordType == AuditSubjects.Attachment && files.Contains(x.AggregateId))
                    || (x.RecordType == AuditSubjects.Mugshot && (photos.Contains(x.AggregateId) || photoLinks.Contains(x.AggregateId)))
                    || x.Payload.Contains(OwnedByAName)
                    || x.Payload.Contains(OutputOfAName)
                    || x.Payload.Contains(OutputOfTheNameList)
                    || x.Subjects.Any(s => s.RecordType == AuditSubjects.Name && (s.RecordId == null || x.Category == AuditCategories.Command))));
    }
}
