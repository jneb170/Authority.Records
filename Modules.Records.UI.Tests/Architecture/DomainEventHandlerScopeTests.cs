using MediatR;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Cases.DomainEventHandlers;
using Modules.Records.Application.Citations.DomainEventHandlers;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.FieldContacts.DomainEventHandlers;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Involvements.DomainEventHandlers;
using Modules.Records.Application.Locations.DomainEventHandlers;
using Modules.Records.Application.Mugshots.DomainEventHandlers;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Application.Narratives.DomainEventHandlers;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Organization.DomainEventHandlers;
using Modules.Records.Application.PropertyItems.DomainEventHandlers;
using Modules.Records.Application.Vehicles.DomainEventHandlers;
using Modules.Records.Application.WorkNotices;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// A save delivers its events to their handlers at once, in the scope of whoever saved (in a request, the queries
/// are limited to that user's agency), and then marks the events its handlers finished: the outbox processor, which
/// runs with no user and so sees every agency of the jurisdiction, does not deliver those again
/// (<c>AppDbContext.MarkDeliveredAsync</c>). Until 2026-11-29 the processor delivered every event a second time, and
/// a handler that skipped part of its work in a user's scope was put right by that delivery without anybody knowing.
/// <para>
/// So every handler of a domain event is named here, with which of two things holds for it:
/// </para>
/// <list type="bullet">
/// <item><b>independent of the scope</b>: it does the same work in a user's scope as in the processor's. Every read
/// it makes of an agency-owned record (incidents, arrests, citations, cases and their activity, tasks, filings and
/// assessments, involvements, the non-identifiable property items and vehicles, NIBRS report rows) switches the agency
/// filter off (<c>IgnoreQueryFilters([..., QueryFilterNames.Agency])</c>), and it uses nothing else of the signed-in
/// user;</item>
/// <item><b>asks for delivery</b>: where the scope hides part of an event's work it calls
/// <see cref="DomainEventDelivery.LeaveToOutbox"/>, and a test shows the processor's delivery doing that part.</item>
/// </list>
/// <para>
/// A new handler fails this test until it is added to one list. Read what it reads before choosing; one you are not
/// sure of asks for delivery. (The jurisdiction is not this test's concern: an event delivered in another
/// jurisdiction's scope than its outbox row names is never marked, whatever its handlers do.)
/// </para>
/// </summary>
public sealed class DomainEventHandlerScopeTests
{
    private static readonly Dictionary<Type, string> IndependentOfTheScope = new()
    {
        [typeof(IncidentProjectionHandler)] =
            "IncidentReadModelSync: the incident past the soft-delete and agency filters; its links, which have no agency filter.",
        [typeof(ArrestProjectionHandler)] =
            "ArrestReadModelSync: the arrest past the soft-delete and agency filters; photos and photo links have no agency filter.",
        [typeof(CitationProjectionHandler)] =
            "CitationReadModelSync: the citation past the soft-delete and agency filters.",
        [typeof(NameProjectionHandler)] =
            "NameReadModelSync: names are shared by the jurisdiction's agencies (no agency filter); so are photos and photo links.",
        [typeof(LocationProjectionHandler)] =
            "LocationReadModelSync: locations are shared by the jurisdiction's agencies (no agency filter).",
        [typeof(NarrativeProjectionHandler)] =
            "NarrativeReadModelSync and NarrativeLinkReadModelSync: narratives and their links have no agency filter.",
        [typeof(IncidentArrestLinkProjectionHandler)] =
            "IncidentArrestLinkReadModelSync: links have no agency filter, and the incident's numbers are read past it; then IncidentReadModelSync.",
        [typeof(IncidentCitationLinkProjectionHandler)] =
            "IncidentCitationLinkReadModelSync: as for arrest links; then IncidentReadModelSync.",
        [typeof(MugshotProjectionHandler)] =
            "MugshotReadModelSync: photos have no agency filter.",
        [typeof(MugshotLinkProjectionHandler)] =
            "MugshotLinkReadModelSync: photo links have no agency filter; then the owner's NameReadModelSync or ArrestReadModelSync.",
        [typeof(NameLinkProjectionHandler)] =
            "ArrestReadModelSync, CitationReadModelSync and InvolvementReadModelSync, each past the agency filter.",
        [typeof(NameMatchKeyProjectionHandler)] =
            "NameMatchKeyReadModelSync: the name (no agency filter) and the jurisdiction's identifier types, read by jurisdiction.",
        [typeof(InvolvementProjectionHandler)] =
            "InvolvementReadModelSync: the involvement past the soft-delete and agency filters.",
        [typeof(FieldContactProjectionHandler)] =
            "FieldContactReadModelSync: the contact past the soft-delete and agency filters; its row by id.",
        [typeof(InterfaceRecordDueHandler)] =
            "The arrest's agency's live connections and rules, and the send states, all read past the agency filter, by the arrest's own agency; the jurisdiction's stays on.",
        [typeof(PropertyItemProjectionHandler)] =
            "PropertyItemReadModelSync: the item and its row with every filter off, by id.",
        [typeof(VehicleProjectionHandler)] =
            "VehicleReadModelSync: the vehicle and its row with every filter off, by id.",
        [typeof(CaseProjectionHandler)] =
            "CaseReadModelSync: the case, its incident, activity, tasks, assessments, filings and the arrests they cover, each past the agency filter; the agency's time zone by the case's agency.",
        [typeof(LockOverriddenProjectionHandler)] =
            "The six record syncs above (incident, arrest, citation, name, location, narrative).",
        [typeof(RecordOwningUnitProjectionHandler)] =
            "IncidentReadModelSync, ArrestReadModelSync and CitationReadModelSync, as above.",
        [typeof(Modules.Records.Application.Reports.Facts.ReportFactsProjectionHandler)] =
            "ReportFactBuilder: the incident, arrest, citation or case past the soft-delete and agency filters, in system mode, "
            + "with its links, charges, snapshots, location and case activity likewise, and its agency's settings read by "
            + "agency; the fact rows past the agency filter. The fan-outs read the record, charge or location past the agency "
            + "filter (a relabelled street direction or type: the jurisdiction's locations using it) and only add queue rows.",
        [typeof(Modules.Records.Application.Geofile.DomainEventHandlers.AreaAssignmentProjectionHandler)] =
            "The location past the soft-delete filter (no agency filter) and whether any agency has a version in use, past the agency filter; "
            + "it only adds a queue row, which names the jurisdiction and no agency.",
        [typeof(Modules.Records.Application.Organization.OrganizationScopeChangedHandler)] =
            "Reads nothing: it drops the event's own agency's cached structure (by the agency the event names), whoever saved it.",
        [typeof(WorkNoticeHandler)] =
            "The report, arrest, field contact, case, task and officers of record past the agency filter; a supplement's link has none; "
            + "the notices it writes and settles past it too, each in its record's own agency.",
    };

    private static readonly Dictionary<Type, string> AsksForDelivery = new()
    {
        [typeof(NibrsReportTracker)] =
            "It works one agency at a time through that agency's own filters, so it leaves an event that names a record it "
            + "cannot place in the request's agency. NibrsReportStatusFlowTests: "
            + "A_merge_that_moves_the_person_of_another_agencys_arrest_is_tracked_for_that_agency_by_the_outbox, "
            + "An_event_that_names_another_agencys_arrest_beside_this_agencys_incident_is_tracked_for_that_agency_by_the_outbox.",
    };

    [Fact]
    public void Every_handler_of_a_domain_event_says_how_it_copes_with_the_saving_users_scope()
    {
        var handlers = new[]
            {
                typeof(Modules.Records.Application.DependencyInjection).Assembly,
                typeof(AppDbContext).Assembly,
                typeof(Program).Assembly,
            }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && HandlesADomainEvent(type))
            .ToHashSet();
        var listed = IndependentOfTheScope.Keys.Concat(AsksForDelivery.Keys).ToHashSet();

        Assert.True(
            handlers.IsSubsetOf(listed),
            "Not listed in DomainEventHandlerScopeTests: "
            + string.Join(", ", handlers.Except(listed).Select(type => type.Name))
            + ". A save marks the events its handlers finished, and the outbox does not deliver those again: say whether "
            + "the handler does the same work in a signed-in user's agency scope as with none, or have it call "
            + "DomainEventDelivery.LeaveToOutbox() where it cannot.");
        Assert.True(
            listed.IsSubsetOf(handlers),
            "Listed in DomainEventHandlerScopeTests but no longer a handler of a domain event: "
            + string.Join(", ", listed.Except(handlers).Select(type => type.Name)));
        Assert.Empty(IndependentOfTheScope.Keys.Intersect(AsksForDelivery.Keys));
        Assert.All(IndependentOfTheScope.Values.Concat(AsksForDelivery.Values), reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact]
    public void A_handler_of_a_wider_notification_type_counts_as_a_handler_of_domain_events()
    {
        // MediatR hands a domain event to a handler of a type the event can be cast to as well: such a handler must
        // be listed like any other.
        Assert.True(HandlesADomainEvent(typeof(HandlesEveryNotification)));
        Assert.True(HandlesADomainEvent(typeof(HandlesEveryDomainEvent)));
        Assert.False(HandlesADomainEvent(typeof(HandlesAnotherNotification)));
    }

    private static bool HandlesADomainEvent(Type type) =>
        type.GetInterfaces().Any(i =>
            i.IsGenericType
            && i.GetGenericTypeDefinition() == typeof(INotificationHandler<>)
            && (typeof(IDomainEvent).IsAssignableFrom(i.GetGenericArguments()[0])
                // A wider type (INotification itself): every domain event is one of those too.
                || i.GetGenericArguments()[0].IsAssignableFrom(typeof(IDomainEvent))));

    private sealed record AnotherNotification : INotification;

    private sealed class HandlesEveryNotification : INotificationHandler<INotification>
    {
        public Task Handle(INotification notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class HandlesEveryDomainEvent : INotificationHandler<IDomainEvent>
    {
        public Task Handle(IDomainEvent notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class HandlesAnotherNotification : INotificationHandler<AnotherNotification>
    {
        public Task Handle(AnotherNotification notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
