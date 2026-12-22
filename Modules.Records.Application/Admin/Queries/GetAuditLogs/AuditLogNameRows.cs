using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows about a name record (a person, an organization): the name, a merge, a possible duplicate or a proposed
/// update of it, a file or a photo on it, and a search whose first result it was. To a reader who may not see every protected
/// victim's true name (<see cref="AuditLogPseudonyms.WithholdsNameRows"/>), each keeps who did what to which record and when,
/// and its text is withheld (roadmap 1.27; the owner's ruling of 22 December 2026).
/// </summary>
/// <remarks>
/// Every name's rows are shown alike, protected or not, and nothing here reads which names are protected. Withholding only the
/// protected ones' marked them: with their numbers left out, the "created" rows skipped exactly those numbers. So a rule that
/// treats one name's row differently from another's must not be added here.
/// </remarks>
internal static class AuditLogNameRows
{
    /// <summary>The text shown instead of such a row's own, the same for every name.</summary>
    public const string WithheldMessage =
        "This entry is about a name record. What it says is shown only to those who may see a protected victim's name.";

    private static readonly string[] NameTypes =
        [AuditSubjects.Name, AuditSubjects.NameMerge, AuditSubjects.NameDuplicate, AuditSubjects.NameProposedUpdate];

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

    /// <summary><paramref name="query"/> without the rows about a name: for a filter that would say what one holds.</summary>
    public static IQueryable<AuditLogReadModel> LeftOutOf(IApplicationDbContext db, IQueryable<AuditLogReadModel> query)
    {
        var about = AboutAName(db);
        return query.Where(Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.Not(about.Body), about.Parameters));
    }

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
    /// A row about a name: typed as one or as a part of one; about a file or a photo on one; saying that a name owns or is the
    /// subject of what it is about; or, for a refused change or a comparison, listing a name among its records. A search or
    /// list whose first result is another record is that record's row.
    /// </summary>
    internal static Expression<Func<AuditLogReadModel, bool>> AboutAName(
        IQueryable<Guid> files, IQueryable<Guid> photoLinks, IQueryable<Guid> photos)
    {
        var nameTypes = NameTypes;
        var others = OtherRecordTypes;
        return x => nameTypes.Contains(x.RecordType)
            || (!others.Contains(x.RecordType)
                && ((x.RecordType == AuditSubjects.Attachment && files.Contains(x.AggregateId))
                    || (x.RecordType == AuditSubjects.Mugshot && (photos.Contains(x.AggregateId) || photoLinks.Contains(x.AggregateId)))
                    || x.Payload.Contains(OwnedByAName)
                    || x.Payload.Contains(OutputOfAName)
                    || x.Subjects.Any(s => s.RecordType == AuditSubjects.Name && (s.RecordId == null || x.Category == AuditCategories.Command))));
    }
}
