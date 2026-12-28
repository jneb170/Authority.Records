using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Commands.UnclearAttachmentOfProtectedNames;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Queries.FindLocationMatches;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Locations.Queries.SearchLocations;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows about a name record (a person, an organization): the name, a merge, a possible duplicate or a proposed
/// update of it, a file or a photo on it; every search of the name index or the location index, whatever it found; and every change to a
/// location, whose names and texts can say who lives there (the owner's ruling of 24 December 2026). To a reader who may not see
/// every protected victim's true name (<see cref="AuditLogPseudonyms.WithholdsNameRows"/>), each keeps who did what and when,
/// with its record's number where it has one, and its text is withheld (roadmap 1.27; the owner's ruling of 22 December 2026).
/// </summary>
/// <remarks>
/// The row of a merge, a possible duplicate, a photo or a file has no number: only its text said which name it is on, so that
/// is withheld too. A file's must be: a protected victim's files are left out of the name's page for such a reader, so an entry
/// that puts one on a name whose page lists none would say whose it is.
/// <para>
/// Every name's rows are shown alike, protected or not, and nothing here reads which names are protected. Withholding only the
/// protected ones' marked them: with their numbers left out, the "created" rows skipped exactly those numbers. So a rule that
/// treats one name's row differently from another's must not be added here. A row only a protected name gets is left out of
/// what such a reader is given, its text withheld or not (<see cref="WithoutThoseOnlyAProtectedNameGets"/>).
/// </para>
/// <para>
/// The same holds of the locations: every one's changes are withheld, whether or not a protected person is named there
/// (<c>ProtectedNameAuditLogTests</c> puts two through the same work), and a save refused because it changed a text in which a name is hidden,
/// or left no room for a hidden name, which only such a place refuses, is left out. So is one of an arrest or a citation whose copied address hides a
/// name, or of a custody record that does, and the refusal to take either off the incident of the victim it names: their other rows are listed as they are. A view of a location, or a download of a file on it, says its number and nothing it holds, and
/// keeps its text.
/// </para>
/// </remarks>
internal static class AuditLogNameRows
{
    /// <summary>The text shown instead of such a row's own, the same for every name.</summary>
    public const string WithheldMessage =
        "This entry is about a name record, a change to a location, or something on a warrant or a protection order that could lead to a name, or is a search or list that could. What it says is shown only to those who may see a protected victim's name.";

    /// <summary>
    /// A name and the parts of one. A photo is always of a person, and one taken off its last name keeps nothing that says whose
    /// it was (its link is deleted), so every photo's rows are a person's, an arrest's included.
    /// </summary>
    private static readonly string[] NameTypes =
    [
        AuditSubjects.Name, AuditSubjects.NameMerge, AuditSubjects.NameDuplicate, AuditSubjects.NameProposedUpdate, AuditSubjects.Mugshot,
    ];

    /// <summary>
    /// The searches and lists of the name index (<c>NameRowTests</c> holds them to those there are). What was typed is a person's
    /// name, and one that leaves a protected victim out for its caller finds nothing, or a record of another type first, where it
    /// would have found any other name: so each is a row about names whatever it returned. The search of the field contacts is
    /// one: it finds people as these do, and by a plate or a place it is a row like its others. So is a search of the locations
    /// (roadmap 1.12 PR 4): a place can be named for who lives there, and one named for a protected victim keeps what a holder typed as
    /// its token alone and is left out for others, so what the row says of any other place would mark it.
    /// </summary>
    internal static readonly string[] NameLookups =
    [
        nameof(SearchAllQuery), nameof(GetNamesPageQuery), nameof(SearchNamesQuery), nameof(GetNamesByJurisdictionQuery),
        nameof(FindNameMatchesQuery), nameof(GetNameDuplicateCandidatesQuery), nameof(ExportNameListCommand),
        nameof(SearchFieldContactsQuery),
        nameof(GetLocationsPageQuery), nameof(SearchLocationsQuery), nameof(ExportLocationListCommand), nameof(FindLocationMatchesQuery),
    ];

    /// <summary>
    /// The lists of reports or contacts on a vehicle's own page whose row lists what they returned. One that a holder read of a protected victim's
    /// vehicle would list the contact that hides it from this reader (the owner's ruling of 23 December 2026), so every vehicle's are withheld
    /// alike; they are about the vehicle asked for, so its number still finds them.
    /// </summary>
    internal static readonly string[] VehicleLists = [nameof(GetFieldContactsForVehicleQuery)];

    /// <summary>
    /// The lists of another index that can be asked for by a person's name record, and the look at which of a page's names have a warrant. The row says
    /// whose they are and is filed under the first record it found: the order that protects a protected victim, or an item that a report which hides
    /// them says is theirs. A page of names leaves the protected one out for who may not see them, so its row would say which is missing. One asked
    /// for by any person is withheld alike, and one asked for by none is not. (<c>NameRowTests</c> holds them to those there are.)
    /// </summary>
    internal static readonly string[] ListsByAPerson =
    [
        nameof(GetProtectionOrdersPageQuery), nameof(GetPropertyItemsPageQuery), nameof(GetVehiclesPageQuery), nameof(GetWarrantsPageQuery),
        nameof(GetActiveWarrantsForNamesQuery),
    ];

    /// <summary>How the payload of one says whose it is (<c>NameId</c>, <c>OwnerNameId</c>, <c>PersonNameId</c>, <c>SubjectNameId</c>): what was not asked for is not written.</summary>
    private const string AskedForByAPerson = nameof(GetProtectionOrdersPageQuery.NameId) + "\":\"";

    /// <summary>How it says that it was asked for by several.</summary>
    private const string AskedForByPeople = nameof(GetActiveWarrantsForNamesQuery.NameIds) + "\":[";

    /// <summary>
    /// A party of an order, or the person a warrant is for, moved to another name record: which names they are, and why, as somebody typed it.
    /// </summary>
    private static readonly string[] MovedOnAPaper =
    [
        AuditEventTypeFormatter.FromType(typeof(ProtectionOrderPartyNameMovedDomainEvent)), AuditEventTypeFormatter.FromType(typeof(WarrantSubjectMovedDomainEvent)),
    ];

    /// <summary>
    /// The records that name a person to whoever reads them, a protected victim too, and then do not say which report they came from (<see cref="WarrantPseudonyms"/>,
    /// <see cref="ProtectionOrderPseudonyms"/>). What the log would mark of one alone (that a victim on its report has a pseudonym) is withheld of all: why its lock was
    /// taken over, as somebody typed it, and which incident or arrest it goes with (<see cref="WithAnIncident"/>): what an order arose from, and the arrest that served a warrant.
    /// The rest of their rows hold neither: a change to a warrant's links says only which kind of link it was, and a refused change of either says only why.
    /// </summary>
    private static readonly string[] Papers = [AuditSubjects.Warrant, AuditSubjects.ProtectionOrder];

    /// <summary>
    /// How the payload of a warrant's or an order's row says that it goes with an incident, or with an arrest, which can be on one (<c>NameRowTests</c> holds the events of
    /// both to these).
    /// </summary>
    private const string WithAnIncident = "\"" + nameof(ProtectionOrderHistoryRecordedDomainEvent.IncidentId) + "\":\"";

    /// <inheritdoc cref="WithAnIncident"/>
    private const string WithAnArrest = "\"" + nameof(ProtectionOrderHistoryRecordedDomainEvent.ArrestId) + "\":\"";

    /// <summary>
    /// The records whose number finds the rows about them and their like, and none of another kind of record that lists them, for a reader from whom a
    /// protected victim is hidden: a report's row that lists the vehicle put on it, or the item that is one, would tie the two. The row of whoever read
    /// the orders on the person whom a protection order protects names that person by id.
    /// In the super-user's log their numbers never find a row that only lists them.
    /// </summary>
    internal static readonly string[] FoundOnlyByTheirOwnRows = [AuditSubjects.Vehicle, AuditSubjects.PropertyItem, AuditSubjects.ProtectionOrder];

    /// <summary>
    /// The requests whose row is filed under the first record they found, not one they were asked about: the lookups, and a name's or a
    /// location's creation, or a whole report's (roadmap 4.13), refused for its possible duplicates. One by a user from whom a protected victim is left out is never filed under
    /// that victim, so to a reader these rows are withheld from, they show no record and no record's number finds them.
    /// </summary>
    internal static readonly string[] FiledUnderWhatTheyFound = [.. NameLookups, nameof(CreateNameCommand), nameof(CreateLocationCommand), nameof(StartReportCommand)];

    /// <summary>How the payload of a refused request says that its file was withheld for a protected victim.</summary>
    private const string RefusedAsWithheld = "\"" + nameof(AttachmentWithheldException) + "\"";

    /// <summary>
    /// How the payload of a refused save says that it changed a text in which something is hidden from whoever sent it: a location's, or an address
    /// that an arrest or a citation copied from one, a name in the custody record of a juvenile's arrest, or what was typed on a warrant.
    /// </summary>
    private const string RefusedForAHiddenText = "\"" + PseudonymScreens.TextWithheldCode + "\"";

    /// <summary>How it says that the names sent left no room for one that is hidden from whoever sent them.</summary>
    private const string RefusedForHiddenNames = "\"" + nameof(HiddenPlaceNamesException) + "\"";

    /// <summary>How it says that the answer sent for a custody record would have taken a hidden name with it.</summary>
    private const string RefusedForAHiddenCustodyName = "\"" + nameof(HiddenCustodyNameException) + "\"";

    /// <summary>
    /// How it says that an arrest or a citation may not be taken off an incident, because something on it holds, or could hold, the name of a victim who has a pseudonym there: the
    /// row is the arrest's or the citation's, which says of no incident that it is on it.
    /// </summary>
    private const string RefusedToTakeAnArrestOff = "\"" + ArrestPseudonyms.HeldCode + "\"";

    /// <inheritdoc cref="RefusedToTakeAnArrestOff"/>
    private const string RefusedToTakeACustodyRecordOff = "\"" + JuvenileCustody.LinkHeldCode + "\"";

    /// <inheritdoc cref="RefusedToTakeAnArrestOff"/>
    private const string RefusedToTakeACitationOff = "\"" + CitationPseudonyms.HeldCode + "\"";

    /// <summary>
    /// How it says that a warrant's link or person stays as it is, because somebody on a record it goes with, or would go with, is hidden from whoever sent it. The warrant names
    /// its person, and an order whom it protects, so beside either the row would say who that is.
    /// </summary>
    private const string RefusedToChangeAWarrant = "\"" + WarrantPseudonyms.HeldCode + "\"";

    /// <summary>As <see cref="RefusedToChangeAWarrant"/>, of a protection order.</summary>
    private const string RefusedToChangeAnOrder = "\"" + ProtectionOrderPseudonyms.HeldCode + "\"";

    /// <summary>
    /// How it says that an arrest's affidavit is not printed or marked because the arrested person is a protected victim (<see cref="AffidavitDocumentBuilder"/>). A
    /// print's row is of its own category, not a command's.
    /// </summary>
    private const string RefusedToPrintAnAffidavit = "\"" + AffidavitDocumentBuilder.ProtectedAccusedCode + "\"";

    /// <summary>How it says that a kept print of an affidavit, an export, was not opened for a name or an address protected since (<see cref="GetArrestAffidavitFileHandler"/>).</summary>
    private const string RefusedToOpenAnAffidavit = "\"" + GetArrestAffidavitFileHandler.PseudonymCode + "\"";

    /// <summary>What whoever lost a lock is told, whose row names no record but the pseudonym behind which it showed a name.</summary>
    private const string TakeoverNotice = nameof(GetLockTakeoverNoticeQuery);

    /// <summary>A print, a download or an export handed over, typed as the record it is of: no change to one.</summary>
    private static readonly string OutputRecorded = AuditEventTypeFormatter.FromType(typeof(RecordOutputRecordedDomainEvent));

    /// <summary>What is asked only of a file that a victim's pseudonym withholds: to clear it, or to take the clearance back.</summary>
    private static readonly string[] ClearancesOfProtectedNames =
    [
        AuditEventTypeFormatter.FromType(typeof(AttachmentClearedOfProtectedNamesDomainEvent)),
        AuditEventTypeFormatter.FromType(typeof(AttachmentClearanceWithdrawnDomainEvent)),
        nameof(ClearAttachmentOfProtectedNamesCommand), nameof(UnclearAttachmentOfProtectedNamesCommand),
    ];

    /// <summary>
    /// The record types whose own screens show the people on them by their true names (the owner's rulings of 6 and 7 December
    /// 2026), and the location, whose changes are withheld by a rule of their own: a row of one that names a person is that record's, and those tied to a protected incident are withheld with it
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

    /// <summary>The output of an exported list of names, or of locations: it says what was typed to filter the list.</summary>
    private const string OutputOfTheNameList = "\"OutputType\":\"" + RecordOutputs.NameList + "\"";
    private const string OutputOfTheLocationList = "\"OutputType\":\"" + RecordOutputs.LocationList + "\"";

    /// <summary><paramref name="query"/> without the rows about a name: for a filter that would say what one holds.</summary>
    public static IQueryable<AuditLogReadModel> LeftOutOf(IApplicationDbContext db, IQueryable<AuditLogReadModel> query)
    {
        var about = AboutAName(db);
        return query.Where(Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.Not(about.Body), about.Parameters));
    }

    /// <summary>
    /// <paramref name="query"/> without the rows about a name, or a file on one, that a protected one gets and another does not:
    /// <list type="bullet">
    /// <item>A request that showed a holder a protected victim's true name is always recorded (roadmap 1.27), so a change that
    /// wrote its change rows has a second, succeeded row only then. A change that succeeded and changed nothing, of any name,
    /// goes with them. (So would a reference read's row be; none names a name, which <c>NameRowTests</c> holds.)</item>
    /// <item>Only a file a pseudonym withholds is refused as one (<see cref="AttachmentWithheldException"/>), is cleared, or is
    /// refused that.</item>
    /// <item>Only a location that hides a name from whoever saves it refuses the change of a text that holds one, or a list of names that would fit
    /// without it (<see cref="HiddenPlaceNamesException"/>), and only an arrest or a citation with such an address the change of that; the same save of
    /// any other goes through. So does that of a juvenile's custody record that hides nobody's name, where another refuses its change, or an answer that
    /// would take it away (<see cref="HiddenCustodyNameException"/>).</item>
    /// <item>Only an incident with a pseudonym holds an arrest or a citation on it, for what names the victim there or could (<see cref="ArrestPseudonyms"/>: any file, and a
    /// custody record's names that are withheld from the caller, whoever they are; <see cref="CitationPseudonyms"/>): one on another incident comes off.</item>
    /// <item>Only a warrant or a protection order that goes with such an incident, or that somebody would link to one, is refused a change for it
    /// (<see cref="WarrantPseudonyms"/>, <see cref="ProtectionOrderPseudonyms"/>).</item>
    /// <item>Only an arrest whose person is such a victim is refused a print of its affidavit for it, and only a kept print from before a name or an
    /// address was protected is not opened (<see cref="AffidavitDocumentBuilder"/>, <see cref="GetArrestAffidavitFileHandler"/>).</item>
    /// <item>Why a lock was taken over is asked right after a refusal that names its record, and is recorded where it showed a holder a protected
    /// name. An agency that records every read has the row of each, and all go: were only those left out, a missing one would tell.</item>
    /// </list>
    /// Every page of the log runs this over every row its filters leave, so it asks for a row's own columns and the files on
    /// names (a set PostgreSQL reads once), never for the records each row lists.
    /// </summary>
    public static IQueryable<AuditLogReadModel> WithoutThoseOnlyAProtectedNameGets(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query)
    {
        var nameTypes = NameTypes;
        var clearances = ClearancesOfProtectedNames;
        var files = FilesOnNames(db);
        return query.Where(x => !(x.Category == AuditCategories.Command && x.Outcome == AuditOutcomes.Rejected
                && (x.Payload.Contains(RefusedForAHiddenText) || x.Payload.Contains(RefusedForHiddenNames) || x.Payload.Contains(RefusedForAHiddenCustodyName)
                    || x.Payload.Contains(RefusedToTakeAnArrestOff) || x.Payload.Contains(RefusedToTakeACustodyRecordOff) || x.Payload.Contains(RefusedToTakeACitationOff)
                    || x.Payload.Contains(RefusedToChangeAWarrant) || x.Payload.Contains(RefusedToChangeAnOrder)))
            && !(x.Outcome == AuditOutcomes.Rejected && (x.Payload.Contains(RefusedToPrintAnAffidavit) || x.Payload.Contains(RefusedToOpenAnAffidavit)))
            && !(x.EventType == TakeoverNotice && x.Outcome == AuditOutcomes.Succeeded)
            && !(
            (clearances.Contains(x.EventType)
                || (x.Category == AuditCategories.Command && x.Outcome == AuditOutcomes.Succeeded)
                || (x.Outcome == AuditOutcomes.Denied && x.Payload.Contains(RefusedAsWithheld)))
            && (nameTypes.Contains(x.RecordType) || (x.RecordType == AuditSubjects.Attachment && files.Contains(x.AggregateId)))));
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

    /// <summary>The files on a name, read past the filters: a removed one's rows stay.</summary>
    private static IQueryable<Guid> FilesOnNames(IApplicationDbContext db) =>
        db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(a => a.OwnerType == AttachmentOwnerTypes.Name).Select(a => a.Id);

    /// <summary>The rule, with the files on a name.</summary>
    public static Expression<Func<AuditLogReadModel, bool>> AboutAName(IApplicationDbContext db) => AboutAName(FilesOnNames(db));

    /// <summary>
    /// A row about a name: typed as one or as a part of one, a photo of a person included; a lookup of the name or the location
    /// index, or its list exported; a change to a location, its lock's included, or one that was refused (for the locations it matches, too, so
    /// the ids of those confirmed as other places are withheld with the names); a change to an agency's hazard note on one; a vehicle's list of the contacts it is on (<see cref="VehicleLists"/>);
    /// a list of orders, property, vehicles or warrants asked for by a person's record (<see cref="ListsByAPerson"/>); a party of an order, or a warrant's person, moved to another, why the lock of either
    /// was taken over, and which incident or arrest either goes with (<see cref="Papers"/>); about a file on one; saying that a name owns or is
    /// the subject of what it is about; or, for a refused change or a comparison, listing a name among its records. A list of other records asked for by a
    /// person's typed name is theirs.
    /// </summary>
    internal static Expression<Func<AuditLogReadModel, bool>> AboutAName(IQueryable<Guid> files)
    {
        var nameTypes = NameTypes;
        var lookups = NameLookups;
        var vehicleLists = VehicleLists;
        var byAPerson = ListsByAPerson;
        var moved = MovedOnAPaper;
        var papers = Papers;
        var others = OtherRecordTypes;
        var output = OutputRecorded;
        return x => nameTypes.Contains(x.RecordType)
            || lookups.Contains(x.EventType)
            || vehicleLists.Contains(x.EventType)
            || (byAPerson.Contains(x.EventType) && (x.Payload.Contains(AskedForByAPerson) || x.Payload.Contains(AskedForByPeople)))
            || moved.Contains(x.EventType)
            || (papers.Contains(x.RecordType)
                && (x.ActionType == LockTakeoverRows.ActionType || x.Payload.Contains(WithAnIncident) || x.Payload.Contains(WithAnArrest)))
            || x.RecordType == AuditSubjects.PremiseNote
            || (x.RecordType == AuditSubjects.Location && x.EventType != output
                && (x.Category == AuditCategories.Change || x.Category == AuditCategories.Command))
            || (!others.Contains(x.RecordType)
                && ((x.RecordType == AuditSubjects.Attachment && files.Contains(x.AggregateId))
                    || x.Payload.Contains(OwnedByAName)
                    || x.Payload.Contains(OutputOfAName)
                    || x.Payload.Contains(OutputOfTheNameList)
                    || x.Payload.Contains(OutputOfTheLocationList)
                    || x.Subjects.Any(s => s.RecordType == AuditSubjects.Name && (s.RecordId == null || x.Category == AuditCategories.Command))));
    }
}
