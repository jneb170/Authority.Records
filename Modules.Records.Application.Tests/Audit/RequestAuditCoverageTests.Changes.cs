using System.Reflection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Tests.Authorization;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// A refused Change names the record it was about (roadmap 1.4, the owner's ruling on #500), as a refused view or print
/// does: refused by permission, validation, a lock, the record's state or because it was not found, its row says which
/// record was asked for. The record comes from the request alone (its <see cref="AuditedAttribute.SubjectKey"/>, or
/// <see cref="IAuditSubjectSource"/>), never from one looked up, so the row says no more than the caller sent.
/// </summary>
public sealed partial class RequestAuditCoverageTests
{
    /// <summary>
    /// The Change commands that name no record, each with why: one that makes a new record attached to no existing report,
    /// or that is about no record at all. A command that makes a new record under existing reports (an arrest or a citation
    /// on incidents, a case on its incident, a release copy of an incident) names those instead, and one that acts on
    /// existing records (<see cref="ITargetsRecords"/>) can never be here.
    /// </summary>
    internal static readonly IReadOnlyDictionary<Type, string> ChangesNamingNoRecord = new Dictionary<Type, string>
    {
        [typeof(Modules.Records.Application.Names.Commands.CreateName.CreateNameCommand)] =
            "a new name in the index; a refusal that showed possible duplicates names them (PossibleDuplicateNameException)",
        [typeof(Modules.Records.Application.Locations.Commands.CreateLocation.CreateLocationCommand)] =
            "a new location in the index",
        [typeof(Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem.CreatePropertyItemCommand)] =
            "a new item in the property index",
        [typeof(Modules.Records.Application.Vehicles.Commands.CreateVehicleCommand)] =
            "a new vehicle in the index, attached to no report (the report it was entered from is where it came from, linked " +
            "apart); its row names the candidates it showed, which naming that report first would push from the row's own record",
        [typeof(Modules.Records.Application.Warrants.Commands.CreateWarrantCommand)] =
            "a new warrant, attached to no report; its subject is a person in the index, as an arrest's is",
        [typeof(Modules.Records.Application.FieldContacts.Commands.CreateFieldContactCommand)] =
            "a new field contact, attached to no report; the people, vehicles and place it names are records in the indexes",
        [typeof(Modules.Records.Application.ProtectionOrders.Commands.CreateProtectionOrderCommand)] =
            "a new protection order, attached to no report; its parties are people in the index, protected persons among them",
        [typeof(Modules.Records.Application.CourtOrderRegister.LogCourtOrderCommand)] =
            "a new court order in the register; its subject is typed text, matched to records only later",
        [typeof(Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates.ScanNameDuplicatesCommand)] =
            "a scan of the whole name index, about no one record",
        [typeof(Modules.Records.Application.Configurations.Mine.SetMySettingsCommand)] =
            "the user's own theme, density, keyboard shortcuts, starting screen and lists, not a record",
        [typeof(Modules.Records.Application.RecentRecords.ClearMyRecentRecordsCommand)] =
            "the user's own list of recently opened records, emptied whole; it may hold records they can no longer see, which its row must not name",
        [typeof(Modules.Records.Application.WorkNotices.ClearMyNoticesCommand)] =
            "the user's own notifications, taken off their home page; they may be about records the user can no longer see, which its row must not name",
        [typeof(Modules.Records.Application.OwnToDos.AddToDoCommand)] =
            "a line on the user's own to-do list, which belongs to no record; its text is left off the row",
        [typeof(Modules.Records.Application.OwnToDos.TickToDoCommand)] =
            "a line on the user's own to-do list, which belongs to no record",
        [typeof(Modules.Records.Application.Narratives.Templates.SaveMyNarrativeTemplateCommand)] =
            "the user's own narrative template, which is a choice of theirs and not a record",
        [typeof(Modules.Records.Application.Narratives.Templates.DeleteMyNarrativeTemplateCommand)] =
            "the user's own narrative template, which is a choice of theirs and not a record",
        [typeof(Modules.Records.Application.Narratives.Templates.HideNarrativeTemplateFromMeCommand)] =
            "which narrative templates the user is offered, not a record",
        [typeof(Modules.Records.Application.Nibrs.Reports.RecheckNibrsReportsCommand)] =
            "a re-check of the accepted NIBRS reports the caller's work queue reaches, about no one record; each status it changes is its report's own change row",
        [typeof(Modules.Records.Application.Evidence.Inventories.OpenEvidenceInventoryCommand)] =
            "a new count of a storage location, which is the agency's set-up and not a record; the count's own change row names the location",
        [typeof(Modules.Records.Application.Interfaces.Systems.ReceiveInterfaceMessageCommand)] =
            "a new message of an outside system; its answer names it (IAuditSubjects), and a refused one stored nothing",
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public void Changes_name_their_record(Type request)
    {
        var problem = ChangeProblem(request, ChangesNamingNoRecord);
        Assert.True(problem is null, problem);
    }

    [Fact]
    public void The_change_rule_refuses_a_change_that_names_no_record()
    {
        Dictionary<Type, string> none = [];
        Assert.Null(ChangeProblem(typeof(SampleChangeByKeyCommand), none));
        Assert.Null(ChangeProblem(typeof(SampleChangeBySourceCommand), none));
        Assert.Contains("names no record", ChangeProblem(typeof(SampleChangeNamingNothingCommand), none));
        Assert.Null(ChangeProblem(typeof(SampleChangeNamingNothingCommand), Listed<SampleChangeNamingNothingCommand>()));
        Assert.Contains("acts on existing records", ChangeProblem(typeof(SampleChangeTargetingCommand), Listed<SampleChangeTargetingCommand>()));
        Assert.Contains("names its record now", ChangeProblem(typeof(SampleChangeByKeyCommand), Listed<SampleChangeByKeyCommand>()));

        static Dictionary<Type, string> Listed<T>() => new() { [typeof(T)] = "why" };
    }

    [Fact]
    public void The_list_of_changes_naming_no_record_holds_only_requests_audited_as_changes()
    {
        var changes = CommandAuthorizationCoverageTests.RequestTypes()
            .Where(t => t.GetCustomAttribute<AuditedAttribute>(inherit: false)?.Kind == AuditKind.Change)
            .ToHashSet();
        var stale = ChangesNamingNoRecord.Keys.Where(t => !changes.Contains(t)).Select(t => t.Name).ToList();
        Assert.True(stale.Count == 0, $"Not requests audited as a Change: {string.Join(", ", stale)}. Take them off ChangesNamingNoRecord.");
        Assert.All(ChangesNamingNoRecord.Values, why => Assert.False(string.IsNullOrWhiteSpace(why)));
    }

    /// <summary>Why a <see cref="AuditKind.Change"/> request breaks the rule, or null when it does not (or is another kind).</summary>
    internal static string? ChangeProblem(Type request, IReadOnlyDictionary<Type, string> namingNoRecord)
    {
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind != AuditKind.Change)
            return null;

        var names = audited.SubjectKey is not null || typeof(IAuditSubjectSource).IsAssignableFrom(request);
        if (namingNoRecord.ContainsKey(request))
        {
            if (names)
                return $"{request.Name} names its record now: take it off ChangesNamingNoRecord.";
            if (typeof(ITargetsRecords).IsAssignableFrom(request))
                return $"{request.Name} acts on existing records (ITargetsRecords), so a refused one must name them: give it " +
                       "Subject and SubjectKey, or IAuditSubjectSource, and take it off ChangesNamingNoRecord.";
            return null;
        }

        return names
            ? null
            : $"{request.Name} is a Change that names no record, so a refused one would not say which record was asked for " +
              "(#500). Give it Subject and SubjectKey, or implement IAuditSubjectSource with what the request carries (never a " +
              "record looked up); a command that makes a new record names the reports it is to be attached to. One about no " +
              "record goes on ChangesNamingNoRecord, with why.";
    }
}

[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id))]
public sealed record SampleChangeByKeyCommand(Guid Id) : MediatR.IRequest;

[Audited(AuditKind.Change)]
public sealed record SampleChangeBySourceCommand(Guid Id) : MediatR.IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Incident, Id)];
}

[Audited(AuditKind.Change)]
public sealed record SampleChangeNamingNothingCommand : MediatR.IRequest;

[Audited(AuditKind.Change)]
public sealed record SampleChangeTargetingCommand(Guid Id) : MediatR.IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(Id)];
}
